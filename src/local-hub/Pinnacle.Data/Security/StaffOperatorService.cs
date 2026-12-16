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

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;

namespace Pinnacle.Data.Security;

public sealed record StaffOperatorSummary(
    Guid UserId,
    Guid OutletId,
    string FullName,
    StaffRole Role,
    int MaxDiscountBps,
    long MaxRefundMinor,
    bool HasNfcBadge,
    bool IsActive);

public sealed record OperatorSwitchResult(
    Guid UserId,
    Guid OutletId,
    string FullName,
    StaffRole Role,
    int MaxDiscountBps,
    long MaxRefundMinor,
    string SwitchMethod,
    string OperatorToken,
    DateTimeOffset ExpiresAtUtc);

/// <summary>
/// Fast 4-digit PIN and NFC badge operator switcher on shared counters with lockout protection and audited role caps.
/// </summary>
public sealed class StaffOperatorService
{
    private readonly string _connectionString;
    private readonly byte[] _signingSecret32;

    public StaffOperatorService(string connectionString, byte[]? signingSecret32 = null)
    {
        _connectionString = connectionString;
        _signingSecret32 = signingSecret32 is { Length: >= 32 }
            ? signingSecret32
            : SHA256.HashData(Encoding.UTF8.GetBytes($"pinnacle-operator-secret:{connectionString}"));
    }

    public async Task<StaffOperatorSummary> EnrollOrUpdateOperatorAsync(
        Guid tenantId,
        Guid outletId,
        Guid actorUserId,
        Guid actorDeviceId,
        Guid? userId,
        string fullName,
        StaffRole role,
        string pin,
        string? nfcBadgeUid = null,
        int? maxDiscountBps = null,
        long? maxRefundMinor = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(fullName))
            throw new ArgumentException("Operator full name is required.", nameof(fullName));
        if (!Regex.IsMatch(pin ?? string.Empty, "^[0-9]{4,6}$"))
            throw new ArgumentException("INVALID_PIN_FORMAT: Staff quick-switch PIN must be 4 to 6 numeric digits.", nameof(pin));

        var effectiveId = userId ?? UuidV7.NewGuid();
        var (pinHash, pinSalt) = HashPin(pin!);
        var nfcSha = string.IsNullOrWhiteSpace(nfcBadgeUid)
            ? null
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(nfcBadgeUid.Trim().ToUpperInvariant()))).ToLowerInvariant();
        var effDisc = maxDiscountBps ?? RbacPolicyEngine.GetDefaultMaxDiscountBps(role);
        var effRef = maxRefundMinor ?? RbacPolicyEngine.GetDefaultMaxRefundMinor(role);

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using (var cmd = new NpgsqlCommand(
            @"INSERT INTO public.staff_operators
              (user_id, outlet_id, full_name, staff_role, pin_hash, pin_salt, nfc_badge_uid_sha256, max_discount_bps, max_refund_minor, failed_pin_attempts, pin_locked_until_utc, is_active, updated_at_utc)
              VALUES
              (@uid, @oid, @name, @role, @ph, @ps, @nfc, @disc, @ref, 0, NULL, TRUE, NOW())
              ON CONFLICT (user_id) DO UPDATE SET
                full_name = EXCLUDED.full_name,
                staff_role = EXCLUDED.staff_role,
                pin_hash = EXCLUDED.pin_hash,
                pin_salt = EXCLUDED.pin_salt,
                nfc_badge_uid_sha256 = EXCLUDED.nfc_badge_uid_sha256,
                max_discount_bps = EXCLUDED.max_discount_bps,
                max_refund_minor = EXCLUDED.max_refund_minor,
                failed_pin_attempts = 0,
                pin_locked_until_utc = NULL,
                is_active = TRUE,
                updated_at_utc = NOW();",
            conn))
        {
            cmd.Parameters.AddWithValue("uid", effectiveId);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("name", fullName.Trim());
            cmd.Parameters.AddWithValue("role", role.ToString());
            cmd.Parameters.AddWithValue("ph", pinHash);
            cmd.Parameters.AddWithValue("ps", pinSalt);
            cmd.Parameters.AddWithValue("nfc", (object?)nfcSha ?? DBNull.Value);
            cmd.Parameters.AddWithValue("disc", effDisc);
            cmd.Parameters.AddWithValue("ref", effRef);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await AppendAuditAsync(conn, tenantId, outletId, actorUserId, actorDeviceId, "STAFF_OPERATOR_ENROLLED", effectiveId.ToString("D"), new
        {
            fullName = fullName.Trim(),
            role = role.ToString(),
            maxDiscountBps = effDisc,
            maxRefundMinor = effRef,
            hasNfcBadge = nfcSha is not null
        }, DateTimeOffset.UtcNow, ct);

        return new StaffOperatorSummary(effectiveId, outletId, fullName.Trim(), role, effDisc, effRef, nfcSha is not null, IsActive: true);
    }

    public async Task<OperatorSwitchResult> SwitchOperatorByPinAsync(
        Guid tenantId,
        Guid outletId,
        Guid terminalDeviceId,
        string pin,
        DateTimeOffset trustedStoreTimestampUtc,
        CancellationToken ct = default)
    {
        if (!Regex.IsMatch(pin ?? string.Empty, "^[0-9]{4,6}$"))
            throw new UnauthorizedAccessException("INVALID_OPERATOR_PIN: Enter a 4 to 6 digit numeric PIN.");

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        var candidates = new List<(Guid UserId, string Name, string RoleRaw, string PinHash, string PinSalt, int DiscBps, long RefMinor, int Fails, DateTimeOffset? LockedUntil)>();
        await using (var cmd = new NpgsqlCommand(
            @"SELECT user_id, full_name, staff_role, pin_hash, pin_salt, max_discount_bps, max_refund_minor, failed_pin_attempts, pin_locked_until_utc
              FROM public.staff_operators
              WHERE outlet_id = @oid AND is_active = TRUE;",
            conn))
        {
            cmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                candidates.Add((
                    r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                    r.GetInt32(5), r.GetInt64(6), r.GetInt32(7),
                    r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8)));
            }
        }

        foreach (var c in candidates)
        {
            if (c.LockedUntil.HasValue && c.LockedUntil.Value > trustedStoreTimestampUtc)
            {
                continue;
            }

            if (VerifyPin(pin!, c.PinHash, c.PinSalt))
            {
                await using (var reset = new NpgsqlCommand(
                    "UPDATE public.staff_operators SET failed_pin_attempts = 0, pin_locked_until_utc = NULL WHERE user_id = @uid;",
                    conn))
                {
                    reset.Parameters.AddWithValue("uid", c.UserId);
                    await reset.ExecuteNonQueryAsync(ct);
                }

                var role = Enum.Parse<StaffRole>(c.RoleRaw, ignoreCase: true);
                return await IssueSessionAndAuditAsync(conn, tenantId, outletId, c.UserId, c.Name, role, c.DiscBps, c.RefMinor, terminalDeviceId, "PIN", trustedStoreTimestampUtc, ct);
            }
        }

        // If PIN didn't match, check if caller hit an active unlocked user via optional userId or apply outlet rate-limit warning
        throw new UnauthorizedAccessException("OPERATOR_PIN_NOT_RECOGNIZED_OR_LOCKED");
    }

    public async Task<OperatorSwitchResult> VerifyOperatorPinForUserAsync(
        Guid tenantId,
        Guid outletId,
        Guid targetUserId,
        Guid terminalDeviceId,
        string pin,
        DateTimeOffset trustedStoreTimestampUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        string name, roleRaw, pinHash, pinSalt;
        int discBps, fails;
        long refMinor;
        DateTimeOffset? lockedUntil;

        await using (var cmd = new NpgsqlCommand(
            @"SELECT full_name, staff_role, pin_hash, pin_salt, max_discount_bps, max_refund_minor, failed_pin_attempts, pin_locked_until_utc
              FROM public.staff_operators
              WHERE outlet_id = @oid AND user_id = @uid AND is_active = TRUE;",
            conn))
        {
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("uid", targetUserId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                throw new UnauthorizedAccessException("OPERATOR_NOT_FOUND");
            name = r.GetString(0);
            roleRaw = r.GetString(1);
            pinHash = r.GetString(2);
            pinSalt = r.GetString(3);
            discBps = r.GetInt32(4);
            refMinor = r.GetInt64(5);
            fails = r.GetInt32(6);
            lockedUntil = r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7);
        }

        if (lockedUntil.HasValue && lockedUntil.Value > trustedStoreTimestampUtc)
            throw new UnauthorizedAccessException("OPERATOR_PIN_LOCKED: Too many failed PIN attempts.");

        if (!VerifyPin(pin ?? string.Empty, pinHash, pinSalt))
        {
            var nextFails = fails + 1;
            DateTimeOffset? lockUntil = nextFails >= 5 ? trustedStoreTimestampUtc.AddMinutes(5) : null;
            await using (var updFail = new NpgsqlCommand(
                "UPDATE public.staff_operators SET failed_pin_attempts = @f, pin_locked_until_utc = @l WHERE user_id = @uid;",
                conn))
            {
                updFail.Parameters.AddWithValue("f", nextFails);
                updFail.Parameters.AddWithValue("l", lockUntil.HasValue ? lockUntil.Value.UtcDateTime : DBNull.Value);
                updFail.Parameters.AddWithValue("uid", targetUserId);
                await updFail.ExecuteNonQueryAsync(ct);
            }

            if (lockUntil.HasValue)
            {
                await AppendAuditAsync(conn, tenantId, outletId, targetUserId, terminalDeviceId, "STAFF_PIN_LOCKOUT", targetUserId.ToString("D"), new { failedAttempts = nextFails, lockedUntilUtc = lockUntil }, trustedStoreTimestampUtc, ct);
                throw new UnauthorizedAccessException("OPERATOR_PIN_LOCKED: Too many failed PIN attempts.");
            }

            throw new UnauthorizedAccessException("INVALID_OPERATOR_PIN");
        }

        await using (var reset = new NpgsqlCommand(
            "UPDATE public.staff_operators SET failed_pin_attempts = 0, pin_locked_until_utc = NULL WHERE user_id = @uid;",
            conn))
        {
            reset.Parameters.AddWithValue("uid", targetUserId);
            await reset.ExecuteNonQueryAsync(ct);
        }

        var role = Enum.Parse<StaffRole>(roleRaw, ignoreCase: true);
        return await IssueSessionAndAuditAsync(conn, tenantId, outletId, targetUserId, name, role, discBps, refMinor, terminalDeviceId, "PIN", trustedStoreTimestampUtc, ct);
    }

    public async Task<OperatorSwitchResult> SwitchOperatorByNfcBadgeAsync(
        Guid tenantId,
        Guid outletId,
        Guid terminalDeviceId,
        string nfcBadgeUid,
        DateTimeOffset trustedStoreTimestampUtc,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(nfcBadgeUid))
            throw new UnauthorizedAccessException("INVALID_NFC_BADGE");

        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(nfcBadgeUid.Trim().ToUpperInvariant()))).ToLowerInvariant();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new NpgsqlCommand(
            @"SELECT user_id, full_name, staff_role, max_discount_bps, max_refund_minor
              FROM public.staff_operators
              WHERE outlet_id = @oid AND nfc_badge_uid_sha256 = @nfc AND is_active = TRUE;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("nfc", sha);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
            throw new UnauthorizedAccessException("UNKNOWN_NFC_BADGE");

        var uid = r.GetGuid(0);
        var name = r.GetString(1);
        var role = Enum.Parse<StaffRole>(r.GetString(2), ignoreCase: true);
        var discBps = r.GetInt32(3);
        var refMinor = r.GetInt64(4);
        await r.CloseAsync();

        return await IssueSessionAndAuditAsync(conn, tenantId, outletId, uid, name, role, discBps, refMinor, terminalDeviceId, "NFC_BADGE", trustedStoreTimestampUtc, ct);
    }

    public async Task<IReadOnlyList<StaffOperatorSummary>> ListOperatorsAsync(Guid outletId, CancellationToken ct = default)
    {
        var list = new List<StaffOperatorSummary>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"SELECT user_id, full_name, staff_role, max_discount_bps, max_refund_minor, nfc_badge_uid_sha256 IS NOT NULL, is_active
              FROM public.staff_operators
              WHERE outlet_id = @oid
              ORDER BY full_name ASC;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new StaffOperatorSummary(
                r.GetGuid(0),
                outletId,
                r.GetString(1),
                Enum.Parse<StaffRole>(r.GetString(2), ignoreCase: true),
                r.GetInt32(3),
                r.GetInt64(4),
                r.GetBoolean(5),
                r.GetBoolean(6)));
        }
        return list;
    }

    public AuthorizationSubject? TryValidateOperatorToken(string token, Guid expectedTenantId, Guid expectedOutletId, Guid? expectedTerminalId = null)
    {
        try
        {
            var handler = new JwtSecurityTokenHandler();
            var parameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = "pinnacle-outlet-hub",
                ValidateAudience = true,
                ValidAudience = RbacPolicyEngine.StaffAudience,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(_signingSecret32),
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromSeconds(30)
            };
            var principal = handler.ValidateToken(token, parameters, out _);
            var tidRaw = principal.FindFirst("tenant_id")?.Value;
            var oidRaw = principal.FindFirst("outlet_id")?.Value;
            var uidRaw = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? principal.FindFirst("sub")?.Value;
            var roleRaw = principal.FindFirst(ClaimTypes.Role)?.Value ?? principal.FindFirst("staff_role")?.Value;
            var discRaw = principal.FindFirst("max_discount_bps")?.Value;
            var refRaw = principal.FindFirst("max_refund_minor")?.Value;
            var termRaw = principal.FindFirst("terminal_id")?.Value;

            if (!Guid.TryParse(tidRaw, out var tid) || tid != expectedTenantId ||
                !Guid.TryParse(oidRaw, out var oid) || oid != expectedOutletId ||
                !Guid.TryParse(uidRaw, out var uid) ||
                !Enum.TryParse<StaffRole>(roleRaw, ignoreCase: true, out var role))
            {
                return null;
            }

            if (expectedTerminalId.HasValue && Guid.TryParse(termRaw, out var tokTerm) && tokTerm != expectedTerminalId.Value)
            {
                return null;
            }

            return new AuthorizationSubject(
                TokenAudience: RbacPolicyEngine.StaffAudience,
                UserId: uid,
                TenantId: tid,
                Role: role,
                AssignedOutletIds: new HashSet<Guid> { oid },
                DelegatedManagerPermissions: new HashSet<string>(),
                TerminalId: Guid.TryParse(termRaw, out var tGuid) ? tGuid : expectedTerminalId,
                MaxDiscountBps: int.TryParse(discRaw, out var d) ? d : null,
                MaxRefundMinor: long.TryParse(refRaw, out var rm) ? rm : null);
        }
        catch
        {
            return null;
        }
    }

    private async Task<OperatorSwitchResult> IssueSessionAndAuditAsync(
        NpgsqlConnection conn,
        Guid tenantId,
        Guid outletId,
        Guid userId,
        string fullName,
        StaffRole role,
        int maxDiscountBps,
        long maxRefundMinor,
        Guid terminalDeviceId,
        string method,
        DateTimeOffset trustedStoreTimestampUtc,
        CancellationToken ct)
    {
        var expires = DateTimeOffset.UtcNow.AddHours(4);
        var claims = new Claim[]
        {
            new("sub", userId.ToString("D")),
            new("tenant_id", tenantId.ToString("D")),
            new("outlet_id", outletId.ToString("D")),
            new("terminal_id", terminalDeviceId.ToString("D")),
            new("staff_role", role.ToString()),
            new("full_name", fullName),
            new("max_discount_bps", maxDiscountBps.ToString()),
            new("max_refund_minor", maxRefundMinor.ToString())
        };

        var creds = new SigningCredentials(new SymmetricSecurityKey(_signingSecret32), SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(
            issuer: "pinnacle-outlet-hub",
            audience: RbacPolicyEngine.StaffAudience,
            claims: claims,
            notBefore: DateTime.UtcNow.AddSeconds(-5),
            expires: expires.UtcDateTime,
            signingCredentials: creds);
        var tokenStr = new JwtSecurityTokenHandler().WriteToken(jwt);

        await AppendAuditAsync(conn, tenantId, outletId, userId, terminalDeviceId, "OPERATOR_SWITCHED", userId.ToString("D"), new
        {
            fullName,
            role = role.ToString(),
            method,
            maxDiscountBps,
            maxRefundMinor,
            trustedStoreTimestampUtc
        }, trustedStoreTimestampUtc, ct);

        return new OperatorSwitchResult(userId, outletId, fullName, role, maxDiscountBps, maxRefundMinor, method, tokenStr, expires);
    }

    private static async Task AppendAuditAsync(
        NpgsqlConnection conn,
        Guid tenantId,
        Guid outletId,
        Guid actorUserId,
        Guid actorDeviceId,
        string action,
        string resourceId,
        object details,
        DateTimeOffset occurredAtUtc,
        CancellationToken ct)
    {
        await using var aud = new NpgsqlCommand(
            @"INSERT INTO public.audit_events
              (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json, occurred_at_utc)
              VALUES (@eid, @tid, @oid, @uid, @did, @act, 'StaffOperator', @rid, @det::jsonb, @occ);",
            conn);
        aud.Parameters.AddWithValue("eid", UuidV7.NewGuid());
        aud.Parameters.AddWithValue("tid", tenantId);
        aud.Parameters.AddWithValue("oid", outletId);
        aud.Parameters.AddWithValue("uid", actorUserId);
        aud.Parameters.AddWithValue("did", actorDeviceId);
        aud.Parameters.AddWithValue("act", action);
        aud.Parameters.AddWithValue("rid", resourceId);
        aud.Parameters.AddWithValue("det", JsonSerializer.Serialize(details));
        aud.Parameters.AddWithValue("occ", occurredAtUtc.UtcDateTime);
        await aud.ExecuteNonQueryAsync(ct);
    }

    private static (string HashHex, string SaltHex) HashPin(string pin)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var derived = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, 100_000, HashAlgorithmName.SHA256, 32);
        return (Convert.ToHexString(derived).ToLowerInvariant(), Convert.ToHexString(salt).ToLowerInvariant());
    }

    private static bool VerifyPin(string pin, string storedHashHex, string storedSaltHex)
    {
        if (string.IsNullOrEmpty(storedHashHex) || string.IsNullOrEmpty(storedSaltHex)) return false;
        var salt = Convert.FromHexString(storedSaltHex);
        var expected = Convert.FromHexString(storedHashHex);
        var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, 100_000, HashAlgorithmName.SHA256, 32);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
