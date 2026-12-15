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

using System.Data;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Pinnacle.Domain.Security;
using Pinnacle.Security.Privacy;

namespace Pinnacle.Data.Customers;

public sealed class CustomerAuthException : Exception
{
    public int HttpStatusCode { get; }
    public string ErrorCode { get; }

    public CustomerAuthException(int httpStatusCode, string errorCode, string message) : base(message)
    {
        HttpStatusCode = httpStatusCode;
        ErrorCode = errorCode;
    }
}

public interface ICustomerOtpDispatcher
{
    Task DispatchOtpAsync(string phoneE164, string otpCode, CancellationToken ct = default);
}

public sealed record CustomerJwtIssueResult(string JwtToken, string Audience, DateTimeOffset ExpiresAtUtc, Guid CustomerId);

/// <summary>
/// Step 2.3 Completely isolated Customer Auth Service (aud="pinnacle-customer", separate identity table,
/// offline counter verification default, and opt-in SMS/WhatsApp OTP with strict 3/phone/15m &amp; 10/IP/15m rate limits).
/// </summary>
public sealed class CustomerAuthService : IDisposable
{
    public const string CustomerJwtIssuer = "pinnacle-customer-auth";
    public const string CustomerAudience = RbacPolicyEngine.CustomerAudience; // "pinnacle-customer"

    private readonly string _connectionString;
    private readonly byte[] _outletPepper32;
    private readonly ECDsa _signingKey;

    public CustomerAuthService(string connectionString, byte[] outletPepper32)
    {
        _connectionString = connectionString;
        _outletPepper32 = outletPepper32;
        _signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    }

    public TokenValidationParameters ValidationParameters => new()
    {
        ValidateIssuer = true,
        ValidIssuer = CustomerJwtIssuer,
        ValidateAudience = true,
        ValidAudience = CustomerAudience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new ECDsaSecurityKey(_signingKey),
        ValidateLifetime = true
    };

    public async Task<string> CreateOfflineCounterCodeAsync(
        Guid outletId,
        Guid customerId,
        string phone,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        var phoneHash = PiiMasker.ComputeSaltedPhoneHashSha256(_outletPepper32, PiiMasker.NormalizePhoneE164(phone));
        var code = GenerateSixDigitCode();
        await StoreChallengeAsync(outletId, customerId, phoneHash, code, "OFFLINE_COUNTER_CODE", utcNow, ct);
        return code;
    }

    public async Task RequestOptInOtpAsync(
        Guid outletId,
        string phone,
        string clientIp,
        bool ownerMessagingOptInEnabled,
        ICustomerOtpDispatcher dispatcher,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        if (!ownerMessagingOptInEnabled)
        {
            throw new CustomerAuthException(403, "MESSAGING_OPT_IN_REQUIRED", "Owner messaging opt-in disabled; use offline counter code.");
        }

        var normalized = PiiMasker.NormalizePhoneE164(phone);
        var phoneHash = PiiMasker.ComputeSaltedPhoneHashSha256(_outletPepper32, normalized);

        await EnforceRateLimitAsync($"phone:{outletId:N}:{phoneHash}", maxPer15m: 3, utcNow, ct);
        await EnforceRateLimitAsync($"ip:{outletId:N}:{clientIp}", maxPer15m: 10, utcNow, ct);

        var code = GenerateSixDigitCode();
        await StoreChallengeAsync(outletId, customerId: null, phoneHash, code, "OPT_IN_SMS_WHATSAPP", utcNow, ct);
        await dispatcher.DispatchOtpAsync(normalized, code, ct);
    }

    public async Task<CustomerJwtIssueResult> VerifyCodeAndIssueCustomerJwtAsync(
        Guid outletId,
        Guid customerId,
        string phone,
        string submittedCode,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        var phoneHash = PiiMasker.ComputeSaltedPhoneHashSha256(_outletPepper32, PiiMasker.NormalizePhoneE164(phone));

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        Guid challengeId;
        string saltHex, expectedHash;
        int attempts;
        DateTimeOffset expiresAt;
        bool consumed;

        await using (var sel = new NpgsqlCommand(
            @"SELECT challenge_id, otp_salt_hex, otp_hash_sha256, attempts, expires_at_utc, consumed
              FROM public.customer_otp_challenges
              WHERE outlet_id = @oid AND phone_hash_sha256 = @ph
              ORDER BY created_at_utc DESC LIMIT 1;",
            conn, tx))
        {
            sel.Parameters.AddWithValue("oid", outletId);
            sel.Parameters.AddWithValue("ph", phoneHash);
            await using var r = await sel.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
            {
                throw new CustomerAuthException(401, "OTP_CHALLENGE_NOT_FOUND", "No active verification challenge.");
            }
            challengeId = r.GetGuid(0);
            saltHex = r.GetString(1);
            expectedHash = r.GetString(2);
            attempts = r.GetInt32(3);
            expiresAt = r.GetFieldValue<DateTimeOffset>(4);
            consumed = r.GetBoolean(5);
        }

        if (consumed || utcNow > expiresAt || attempts >= 3)
        {
            throw new CustomerAuthException(401, "OTP_EXPIRED_OR_LOCKED", "Verification code expired, consumed, or locked after 3 failed attempts.");
        }

        var candidateHash = HashOtp(saltHex, submittedCode);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(candidateHash), Encoding.ASCII.GetBytes(expectedHash)))
        {
            await using var inc = new NpgsqlCommand("UPDATE public.customer_otp_challenges SET attempts = attempts + 1 WHERE challenge_id = @cid;", conn, tx);
            inc.Parameters.AddWithValue("cid", challengeId);
            await inc.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            throw new CustomerAuthException(401, "OTP_INVALID_CODE", "Incorrect verification code.");
        }

        await using (var mark = new NpgsqlCommand("UPDATE public.customer_otp_challenges SET consumed = TRUE WHERE challenge_id = @cid;", conn, tx))
        {
            mark.Parameters.AddWithValue("cid", challengeId);
            await mark.ExecuteNonQueryAsync(ct);
        }

        await using (var upsertId = new NpgsqlCommand(
            @"INSERT INTO public.customer_identities (customer_identity_id, outlet_id, customer_id, phone_hash_sha256, last_login_utc)
              VALUES (@id, @oid, @cid, @ph, @now)
              ON CONFLICT (customer_id) DO UPDATE SET last_login_utc = EXCLUDED.last_login_utc;",
            conn, tx))
        {
            upsertId.Parameters.AddWithValue("id", UuidV7.NewGuid());
            upsertId.Parameters.AddWithValue("oid", outletId);
            upsertId.Parameters.AddWithValue("cid", customerId);
            upsertId.Parameters.AddWithValue("ph", phoneHash);
            upsertId.Parameters.AddWithValue("now", utcNow);
            await upsertId.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);

        var exp = utcNow.AddHours(2);
        var creds = new SigningCredentials(new ECDsaSecurityKey(_signingKey), SecurityAlgorithms.EcdsaSha256);
        var token = new JwtSecurityToken(
            issuer: CustomerJwtIssuer,
            audience: CustomerAudience,
            claims: new[]
            {
                new Claim("sub", customerId.ToString("D")),
                new Claim("outlet_id", outletId.ToString("D")),
                new Claim(ClaimTypes.Role, "Customer")
            },
            notBefore: utcNow.UtcDateTime,
            expires: exp.UtcDateTime,
            signingCredentials: creds);

        var jwt = new JwtSecurityTokenHandler().WriteToken(token);
        return new CustomerJwtIssueResult(jwt, CustomerAudience, exp, customerId);
    }

    private async Task StoreChallengeAsync(Guid outletId, Guid? customerId, string phoneHash, string code, string flowType, DateTimeOffset utcNow, CancellationToken ct)
    {
        var saltHex = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var hashHex = HashOtp(saltHex, code);

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO public.customer_otp_challenges
              (challenge_id, outlet_id, customer_id, phone_hash_sha256, otp_salt_hex, otp_hash_sha256, flow_type, expires_at_utc, created_at_utc)
              VALUES (@id, @oid, @cid, @ph, @salt, @hash, @flow, @exp, @now);",
            conn);
        cmd.Parameters.AddWithValue("id", UuidV7.NewGuid());
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("cid", (object?)customerId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("ph", phoneHash);
        cmd.Parameters.AddWithValue("salt", saltHex);
        cmd.Parameters.AddWithValue("hash", hashHex);
        cmd.Parameters.AddWithValue("flow", flowType);
        cmd.Parameters.AddWithValue("exp", utcNow.AddMinutes(5));
        cmd.Parameters.AddWithValue("now", utcNow);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task EnforceRateLimitAsync(string bucketKey, int maxPer15m, DateTimeOffset utcNow, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        DateTimeOffset? winStart = null;
        int count = 0;
        await using (var sel = new NpgsqlCommand(
            "SELECT window_start_utc, request_count FROM public.customer_otp_rate_limits WHERE bucket_key = @bk FOR UPDATE;",
            conn, tx))
        {
            sel.Parameters.AddWithValue("bk", bucketKey);
            await using var r = await sel.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                winStart = r.GetFieldValue<DateTimeOffset>(0);
                count = r.GetInt32(1);
            }
        }

        if (winStart is null || (utcNow - winStart.Value) >= TimeSpan.FromMinutes(15))
        {
            await using var reset = new NpgsqlCommand(
                @"INSERT INTO public.customer_otp_rate_limits (bucket_key, window_start_utc, request_count)
                  VALUES (@bk, @ws, 1)
                  ON CONFLICT (bucket_key) DO UPDATE SET window_start_utc = EXCLUDED.window_start_utc, request_count = 1;",
                conn, tx);
            reset.Parameters.AddWithValue("bk", bucketKey);
            reset.Parameters.AddWithValue("ws", utcNow);
            await reset.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            return;
        }

        if (count >= maxPer15m)
        {
            throw new CustomerAuthException(429, "OTP_RATE_LIMIT_EXCEEDED", $"Exceeded max {maxPer15m} OTP requests per 15 minutes.");
        }

        await using (var inc = new NpgsqlCommand(
            "UPDATE public.customer_otp_rate_limits SET request_count = request_count + 1 WHERE bucket_key = @bk;",
            conn, tx))
        {
            inc.Parameters.AddWithValue("bk", bucketKey);
            await inc.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    private static string HashOtp(string saltHex, string otpCode) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{saltHex}:{otpCode}"))).ToLowerInvariant();

    private static string GenerateSixDigitCode() =>
        RandomNumberGenerator.GetInt32(100000, 1000000).ToString("D6");

    public void Dispose() => _signingKey.Dispose();
}
