/*
 * Copyright (c) 2026 PINNACLE Software Technologies Pvt. Ltd. All Rights Reserved.
 * Proprietary and Confidential. This software, including its native executables, source code, database schemas,
 * Protobuf protocols, hardware driver abstractions, UI/UX designs, icons, documentation, and cryptographic
 * licensing mechanisms ("PINNACLE Platform"), is protected under applicable national copyright laws (including the
 * Indian Copyright Act, 1957, the U.S. Copyright Act / DMCA, and international treaties under the Berne
 * Convention and WIPO).
 *
 * Strict Prohibitions: Except as explicitly authorized in a signed commercial license agreement with PINNACLE,
 * no party may copy, reproduce, distribute, sublicense, rent, lease, decompile, disassemble, reverse-engineer,
 * bypass licensing/TPM/Ed25519 protections, scrape protocols, or create derivative works from any part of the
 * PINNACLE Platform. Unauthorized use, piracy, or infringement will be prosecuted to the fullest extent of civil and
 * criminal law.
 */

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace Pinnacle.Security.Webhooks;

public sealed record WebhookValidationOutcome(
    bool Valid,
    int HttpStatusCode,
    string ErrorCode,
    string Message,
    string PayloadSha256Hex)
{
    public static WebhookValidationOutcome Accept(string sha256) =>
        new(true, 200, "OK", "Webhook verified cleanly.", sha256);

    public static WebhookValidationOutcome Reject(int httpStatusCode, string errorCode, string message) =>
        new(false, httpStatusCode, errorCode, message, string.Empty);
}

/// <summary>
/// Validates HMAC-SHA256 and Ed25519 webhooks under a strict &lt; 5 minute timestamp replay window.
/// </summary>
public static class WebhookSignatureValidator
{
    public static readonly TimeSpan MaxReplayWindow = TimeSpan.FromMinutes(5);

    public static string ComputeHmacSha256SignatureHeader(byte[] secret, long unixTimestampSeconds, byte[] rawBody)
    {
        var sigBytes = ComputeHmacDigest(secret, unixTimestampSeconds, rawBody);
        return $"t={unixTimestampSeconds.ToString(CultureInfo.InvariantCulture)},v1={Convert.ToHexString(sigBytes).ToLowerInvariant()}";
    }

    public static string SignEd25519WebhookPayload(byte[] ed25519PrivateKey32, long unixTimestampSeconds, byte[] rawBody)
    {
        var message = BuildTimestampedMessage(unixTimestampSeconds, rawBody);
        var priv = new Ed25519PrivateKeyParameters(ed25519PrivateKey32, 0);
        var signer = new Ed25519Signer();
        signer.Init(true, priv);
        signer.BlockUpdate(message, 0, message.Length);
        return Convert.ToBase64String(signer.GenerateSignature());
    }

    public static WebhookValidationOutcome VerifyHmacSha256(
        byte[] sharedSecret,
        string? signatureHeader,
        byte[] rawBody,
        DateTimeOffset utcNow,
        TimeSpan? maxReplayWindow = null)
    {
        if (sharedSecret.Length < 16)
        {
            return WebhookValidationOutcome.Reject(401, "WEBHOOK_SECRET_UNCONFIGURED", "Webhook shared secret missing.");
        }

        if (!TryParseTimestampAndV1Hex(signatureHeader, out var tsUnix, out var v1Bytes))
        {
            return WebhookValidationOutcome.Reject(401, "WEBHOOK_SIGNATURE_MALFORMED", "Missing or malformed HMAC signature header.");
        }

        var effectiveWindow = maxReplayWindow ?? MaxReplayWindow;
        var age = (utcNow - DateTimeOffset.FromUnixTimeSeconds(tsUnix)).Duration();
        if (age >= effectiveWindow)
        {
            return WebhookValidationOutcome.Reject(401, "WEBHOOK_TIMESTAMP_EXPIRED", $"Webhook timestamp falls outside {(int)effectiveWindow.TotalSeconds}-second anti-replay window.");
        }

        var expected = ComputeHmacDigest(sharedSecret, tsUnix, rawBody);
        if (!CryptographicOperations.FixedTimeEquals(expected, v1Bytes))
        {
            return WebhookValidationOutcome.Reject(401, "WEBHOOK_SIGNATURE_INVALID", "HMAC-SHA256 webhook signature verification failed.");
        }

        return WebhookValidationOutcome.Accept(Convert.ToHexString(SHA256.HashData(rawBody)));
    }

    public static WebhookValidationOutcome VerifyEd25519(
        byte[] ed25519PublicKey32,
        long timestampUnixSeconds,
        string? signatureBase64,
        byte[] rawBody,
        DateTimeOffset utcNow,
        TimeSpan? maxReplayWindow = null)
    {
        if (ed25519PublicKey32.Length != 32 || string.IsNullOrWhiteSpace(signatureBase64))
        {
            return WebhookValidationOutcome.Reject(401, "WEBHOOK_SIGNATURE_MALFORMED", "Missing Ed25519 signature or public key.");
        }

        var effectiveWindow = maxReplayWindow ?? MaxReplayWindow;
        var age = (utcNow - DateTimeOffset.FromUnixTimeSeconds(timestampUnixSeconds)).Duration();
        if (age >= effectiveWindow)
        {
            return WebhookValidationOutcome.Reject(401, "WEBHOOK_TIMESTAMP_EXPIRED", $"Webhook timestamp falls outside {(int)effectiveWindow.TotalSeconds}-second anti-replay window.");
        }

        byte[] sigBytes;
        try
        {
            sigBytes = Convert.FromBase64String(signatureBase64);
        }
        catch (FormatException)
        {
            return WebhookValidationOutcome.Reject(401, "WEBHOOK_SIGNATURE_MALFORMED", "Malformed Base64 Ed25519 signature.");
        }

        var msg = BuildTimestampedMessage(timestampUnixSeconds, rawBody);
        var pub = new Ed25519PublicKeyParameters(ed25519PublicKey32, 0);
        var verifier = new Ed25519Signer();
        verifier.Init(false, pub);
        verifier.BlockUpdate(msg, 0, msg.Length);

        if (!verifier.VerifySignature(sigBytes))
        {
            return WebhookValidationOutcome.Reject(401, "WEBHOOK_SIGNATURE_INVALID", "Ed25519 webhook signature verification failed.");
        }

        return WebhookValidationOutcome.Accept(Convert.ToHexString(SHA256.HashData(rawBody)));
    }

    private static byte[] ComputeHmacDigest(byte[] secret, long tsUnix, byte[] rawBody)
    {
        var msg = BuildTimestampedMessage(tsUnix, rawBody);
        using var hmac = new HMACSHA256(secret);
        return hmac.ComputeHash(msg);
    }

    private static byte[] BuildTimestampedMessage(long tsUnix, byte[] rawBody)
    {
        var prefix = Encoding.UTF8.GetBytes($"{tsUnix.ToString(CultureInfo.InvariantCulture)}.");
        var msg = new byte[prefix.Length + rawBody.Length];
        Buffer.BlockCopy(prefix, 0, msg, 0, prefix.Length);
        Buffer.BlockCopy(rawBody, 0, msg, prefix.Length, rawBody.Length);
        return msg;
    }

    private static bool TryParseTimestampAndV1Hex(string? header, out long timestampUnix, out byte[] signatureBytes)
    {
        timestampUnix = 0;
        signatureBytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(header)) return false;

        string? tVal = null;
        string? v1Val = null;
        foreach (var part in header.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var idx = part.IndexOf('=');
            if (idx <= 0) continue;
            var k = part[..idx];
            var v = part[(idx + 1)..];
            if (k == "t") tVal = v;
            else if (k == "v1") v1Val = v;
        }

        if (!long.TryParse(tVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out timestampUnix) || string.IsNullOrWhiteSpace(v1Val))
        {
            return false;
        }

        try
        {
            signatureBytes = Convert.FromHexString(v1Val);
            return signatureBytes.Length == 32;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
