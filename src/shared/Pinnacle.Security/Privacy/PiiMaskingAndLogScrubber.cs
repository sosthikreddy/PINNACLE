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

using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Pinnacle.Security.Privacy;

/// <summary>
/// API-level deterministic PII masking, salted SHA-256 phone indexing, AES-256-GCM encryption &amp; log scrubber.
/// </summary>
public static class PiiMasker
{
    public static string NormalizePhoneE164(string phone)
    {
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        if (digits.Length < 7 || digits.Length > 15)
        {
            throw new ArgumentException("Phone number must contain between 7 and 15 digits.", nameof(phone));
        }
        return "+" + digits;
    }

    public static string MaskPhone(string phone)
    {
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        if (digits.Length <= 4) return "****";
        return new string('*', digits.Length - 4) + digits[^4..];
    }

    public static string MaskName(string fullName)
    {
        var parts = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return "***";
        return string.Join(" ", parts.Select(p => p.Length <= 1 ? "*" : p[0] + new string('*', Math.Min(5, p.Length - 1))));
    }

    public static string? MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return null;
        var atIdx = email.IndexOf('@');
        if (atIdx <= 0) return "***";
        var domain = email[(atIdx + 1)..];
        return $"{email[0]}***@{domain}";
    }

    public static string ComputeSaltedPhoneHashSha256(byte[] outletPepper32, string normalizedPhone)
    {
        using var hmac = new HMACSHA256(outletPepper32);
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(normalizedPhone))).ToLowerInvariant();
    }
}

public static class AesGcmPiiVault
{
    private const int NonceLen = 12;
    private const int TagLen = 16;

    public static byte[] Encrypt(byte[] key32, string plaintext, string aadContext)
    {
        if (key32.Length != 32) throw new ArgumentException("PII vault key must be 32 bytes.", nameof(key32));
        var pt = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(NonceLen);
        var ct = new byte[pt.Length];
        var tag = new byte[TagLen];
        using var gcm = new AesGcm(key32, TagLen);
        gcm.Encrypt(nonce, pt, ct, tag, Encoding.UTF8.GetBytes(aadContext));

        var result = new byte[NonceLen + TagLen + ct.Length];
        Buffer.BlockCopy(nonce, 0, result, 0, NonceLen);
        Buffer.BlockCopy(tag, 0, result, NonceLen, TagLen);
        Buffer.BlockCopy(ct, 0, result, NonceLen + TagLen, ct.Length);
        return result;
    }

    public static string Decrypt(byte[] key32, byte[] sealedBlob, string aadContext)
    {
        if (key32.Length != 32) throw new ArgumentException("PII vault key must be 32 bytes.", nameof(key32));
        if (sealedBlob.Length < NonceLen + TagLen) throw new CryptographicException("Malformed sealed PII blob.");
        var nonce = sealedBlob.AsSpan(0, NonceLen);
        var tag = sealedBlob.AsSpan(NonceLen, TagLen);
        var ct = sealedBlob.AsSpan(NonceLen + TagLen);
        var pt = new byte[ct.Length];
        using var gcm = new AesGcm(key32, TagLen);
        gcm.Decrypt(nonce, ct, tag, pt, Encoding.UTF8.GetBytes(aadContext));
        return Encoding.UTF8.GetString(pt);
    }
}

/// <summary>
/// Sanitizes operational/diagnostic log messages to guarantee zero unmasked phones, emails, OTPs, or JWTs leak into logs.
/// </summary>
public static class SensitiveLogScrubber
{
    private static readonly Regex EmailRegex = new(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.Compiled);
    private static readonly Regex PhoneRegex = new(@"(?<!\w)(?:\+?\d[\d\-\s]{6,14}\d)(?!\w)", RegexOptions.Compiled);
    private static readonly Regex OtpRegex = new(@"(?i)(otp|code|pin)[""':=\s]{1,4}\d{4,8}\b", RegexOptions.Compiled);
    private static readonly Regex JwtRegex = new(@"\beyJ[A-Za-z0-9_\-]+\.[A-Za-z0-9_\-]+\.[A-Za-z0-9_\-]+\b", RegexOptions.Compiled);

    public static string Scrub(string rawMessage, params string[] explicitSecretsOrNames)
    {
        if (string.IsNullOrEmpty(rawMessage)) return string.Empty;

        var scrubbed = EmailRegex.Replace(rawMessage, "[REDACTED_EMAIL]");
        scrubbed = PhoneRegex.Replace(scrubbed, "[REDACTED_PHONE]");
        scrubbed = OtpRegex.Replace(scrubbed, "$1=[REDACTED_CODE]");
        scrubbed = JwtRegex.Replace(scrubbed, "[REDACTED_JWT]");

        foreach (var secret in explicitSecretsOrNames)
        {
            if (!string.IsNullOrWhiteSpace(secret))
            {
                scrubbed = scrubbed.Replace(secret, "[REDACTED_PII]", StringComparison.OrdinalIgnoreCase);
            }
        }

        return scrubbed;
    }
}
