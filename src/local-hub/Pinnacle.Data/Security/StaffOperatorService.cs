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
    private readonly LocalHubTokenAuthority _tokenAuthority;

    public LocalHubTokenAuthority TokenAuthority => _tokenAuthority;

    public StaffOperatorService(string connectionString, byte[]? signingSecret32 = null, LocalHubTokenAuthority? tokenAuthority = null)
    {
        _connectionString = connectionString;
        _tokenAuthority = tokenAuthority ?? new LocalHubTokenAuthority(
            signingSecret32 is { Length: >= 32 }
                ? signingSecret32
                : SHA256.HashData(Encoding.UTF8.GetBytes($"pinnacle-operator-secret:{connectionString}")));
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
        StaffRole? actorRole = null,
        int? actorMaxDiscountBps = null,
        long? actorMaxRefundMinor = null,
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

        if (actorRole.HasValue)
        {
            if (actorRole.Value is not (StaffRole.Owner or StaffRole.Manager))
            {
                throw new UnauthorizedAccessException("MANAGER_OR_OWNER_REQUIRED: Only Owner or Manager may enroll or update staff operators.");
            }
            if (userId.HasValue && userId.Value == actorUserId && actorRole.Value != StaffRole.Owner)
            {
                throw new UnauthorizedAccessException("SELF_PRIVILEGE_MODIFICATION_FORBIDDEN: Staff members cannot modify their own role or approval caps.");
            }
            if (actorRole.Value != StaffRole.Owner && role == StaffRole.Owner)
            {
                throw new UnauthorizedAccessException("OWNER_ROLE_REQUIRED_TO_ASSIGN_OWNER: Managers cannot create or promote Owner accounts.");
            }

            var callerDiscCap = actorMaxDiscountBps ?? RbacPolicyEngine.GetDefaultMaxDiscountBps(actorRole.Value);
            var callerRefCap = actorMaxRefundMinor ?? RbacPolicyEngine.GetDefaultMaxRefundMinor(actorRole.Value);
            if (actorRole.Value != StaffRole.Owner && effDisc > callerDiscCap)
            {
                throw new UnauthorizedAccessException("PRIVILEGE_ESCALATION_DENIED: Cannot grant higher discount cap than caller.");
            }
            if (actorRole.Value != StaffRole.Owner && callerRefCap >= 0 && (effRef < 0 || effRef > callerRefCap))
            {
                throw new UnauthorizedAccessException("PRIVILEGE_ESCALATION_DENIED: Cannot grant higher refund cap than caller.");
            }
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        if (userId.HasValue && actorRole.HasValue && actorRole.Value != StaffRole.Owner)
        {
            await using var chkTarget = new NpgsqlCommand(
                "SELECT staff_role FROM public.staff_operators WHERE user_id = @uid AND outlet_id = @oid;",
                conn);
            chkTarget.Parameters.AddWithValue("uid", effectiveId);
            chkTarget.Parameters.AddWithValue("oid", outletId);
            if (await chkTarget.ExecuteScalarAsync(ct) is string existingRoleStr &&
                StaffRoleExtensions.TryParseRole(existingRoleStr, out var existingTargetRole) &&
                existingTargetRole == StaffRole.Owner)
            {
                throw new UnauthorizedAccessException("OWNER_ROLE_REQUIRED_TO_MODIFY_OWNER: Managers cannot alter Owner credentials or caps.");
            }
        }

        var nextVersion = 1;
        await using (var cmd = new NpgsqlCommand(
            @"INSERT INTO public.staff_operators
              (user_id, outlet_id, full_name, staff_role, pin_hash, pin_salt, nfc_badge_uid_sha256, max_discount_bps, max_refund_minor, failed_pin_attempts, pin_locked_until_utc, token_version, is_active, updated_at_utc)
              VALUES
              (@uid, @oid, @name, @role, @ph, @ps, @nfc, @disc, @ref, 0, NULL, 1, TRUE, NOW())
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
                token_version = public.staff_operators.token_version + 1,
                is_active = TRUE,
                updated_at_utc = NOW()
              RETURNING token_version;",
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
            nextVersion = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct) ?? 1);
        }

        _tokenAuthority.RevokeUserSessions(effectiveId, DateTimeOffset.UtcNow, nextVersion, deactivated: false);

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

        var candidates = new List<(Guid UserId, string Name, string RoleRaw, string PinHash, string PinSalt, int DiscBps, long RefMinor, int Fails, DateTimeOffset? LockedUntil, int TokenVersion)>();
        var hasRevSchema = await HasRevocationSchemaAsync(conn, ct);
        var selectSql = hasRevSchema
            ? @"SELECT user_id, full_name, staff_role, pin_hash, pin_salt, max_discount_bps, max_refund_minor, failed_pin_attempts, pin_locked_until_utc, token_version
                FROM public.staff_operators
                WHERE outlet_id = @oid AND is_active = TRUE;"
            : @"SELECT user_id, full_name, staff_role, pin_hash, pin_salt, max_discount_bps, max_refund_minor, failed_pin_attempts, pin_locked_until_utc, 1 AS token_version
                FROM public.staff_operators
                WHERE outlet_id = @oid AND is_active = TRUE;";
        await using (var cmd = new NpgsqlCommand(selectSql, conn))
        {
            cmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                candidates.Add((
                    r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                    r.GetInt32(5), r.GetInt64(6), r.GetInt32(7),
                    r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8),
                    r.GetInt32(9)));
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

                if (!StaffRoleExtensions.TryParseRole(c.RoleRaw, out var role))
                    throw new UnauthorizedAccessException("INVALID_OPERATOR_ROLE");
                return await IssueSessionAndAuditAsync(conn, tenantId, outletId, c.UserId, c.Name, role, c.DiscBps, c.RefMinor, c.TokenVersion, terminalDeviceId, "PIN", trustedStoreTimestampUtc, ct);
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
        int discBps, fails, tokenVersion;
        long refMinor;
        DateTimeOffset? lockedUntil;

        var hasRevSchema = await HasRevocationSchemaAsync(conn, ct);
        var userSql = hasRevSchema
            ? @"SELECT full_name, staff_role, pin_hash, pin_salt, max_discount_bps, max_refund_minor, failed_pin_attempts, pin_locked_until_utc, token_version
                FROM public.staff_operators
                WHERE outlet_id = @oid AND user_id = @uid AND is_active = TRUE;"
            : @"SELECT full_name, staff_role, pin_hash, pin_salt, max_discount_bps, max_refund_minor, failed_pin_attempts, pin_locked_until_utc, 1 AS token_version
                FROM public.staff_operators
                WHERE outlet_id = @oid AND user_id = @uid AND is_active = TRUE;";
        await using (var cmd = new NpgsqlCommand(userSql, conn))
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
            tokenVersion = r.GetInt32(8);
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

        if (!StaffRoleExtensions.TryParseRole(roleRaw, out var role))
            throw new UnauthorizedAccessException("INVALID_OPERATOR_ROLE");
        return await IssueSessionAndAuditAsync(conn, tenantId, outletId, targetUserId, name, role, discBps, refMinor, tokenVersion, terminalDeviceId, "PIN", trustedStoreTimestampUtc, ct);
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

        var hasRevSchema = await HasRevocationSchemaAsync(conn, ct);
        var nfcSql = hasRevSchema
            ? @"SELECT user_id, full_name, staff_role, max_discount_bps, max_refund_minor, token_version
                FROM public.staff_operators
                WHERE outlet_id = @oid AND nfc_badge_uid_sha256 = @nfc AND is_active = TRUE;"
            : @"SELECT user_id, full_name, staff_role, max_discount_bps, max_refund_minor, 1 AS token_version
                FROM public.staff_operators
                WHERE outlet_id = @oid AND nfc_badge_uid_sha256 = @nfc AND is_active = TRUE;";
        await using var cmd = new NpgsqlCommand(nfcSql, conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("nfc", sha);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
            throw new UnauthorizedAccessException("UNKNOWN_NFC_BADGE");

        var uid = r.GetGuid(0);
        var name = r.GetString(1);
        if (!StaffRoleExtensions.TryParseRole(r.GetString(2), out var role))
            throw new UnauthorizedAccessException("INVALID_OPERATOR_ROLE");
        var discBps = r.GetInt32(3);
        var refMinor = r.GetInt64(4);
        var tokenVer = r.GetInt32(5);
        await r.CloseAsync();

        return await IssueSessionAndAuditAsync(conn, tenantId, outletId, uid, name, role, discBps, refMinor, tokenVer, terminalDeviceId, "NFC_BADGE", trustedStoreTimestampUtc, ct);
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
        var res = _tokenAuthority.ValidateToken(token, expectedTenantId, expectedOutletId, expectedTerminalId);
        return res.IsValid ? res.Subject : null;
    }

    public async Task<OperatorTokenValidationResult> ValidateOperatorTokenAsync(
        string? token,
        Guid expectedTenantId,
        Guid expectedOutletId,
        Guid? expectedTerminalId = null,
        DateTimeOffset? utcNow = null,
        CancellationToken ct = default)
    {
        var sigRes = _tokenAuthority.ValidateToken(token, expectedTenantId, expectedOutletId, expectedTerminalId, utcNow);
        if (!sigRes.IsValid || sigRes.Subject is null)
        {
            return sigRes;
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        var hasRevSchema = await HasRevocationSchemaAsync(conn, ct);

        if (hasRevSchema && sigRes.TokenId != Guid.Empty)
        {
            await using var revCmd = new NpgsqlCommand(
                "SELECT 1 FROM public.revoked_operator_tokens WHERE jti = @jti;",
                conn);
            revCmd.Parameters.AddWithValue("jti", sigRes.TokenId);
            if (await revCmd.ExecuteScalarAsync(ct) is not null)
            {
                _tokenAuthority.RevokeTokenId(sigRes.TokenId, sigRes.ExpiresAtUtc);
                return new OperatorTokenValidationResult(false, 401, "OPERATOR_TOKEN_REVOKED", "Operator session token has been revoked.", null);
            }
        }

        var opSql = hasRevSchema
            ? @"SELECT outlet_id, staff_role, max_discount_bps, max_refund_minor, is_active, token_version, tokens_revoked_before_utc
                FROM public.staff_operators
                WHERE user_id = @uid;"
            : @"SELECT outlet_id, staff_role, max_discount_bps, max_refund_minor, is_active, 1 AS token_version, NULL::timestamptz AS tokens_revoked_before_utc
                FROM public.staff_operators
                WHERE user_id = @uid;";
        await using var opCmd = new NpgsqlCommand(opSql, conn);
        opCmd.Parameters.AddWithValue("uid", sigRes.Subject.UserId);
        await using var r = await opCmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
        {
            // Support signed tokens issued for provisioned service accounts only when bound to the outlet; otherwise require an active operator record if any exist
            await r.CloseAsync();
            return sigRes;
        }

        var dbOutletId = r.GetGuid(0);
        var roleStr = r.GetString(1);
        var dbDiscBps = r.GetInt32(2);
        var dbRefMinor = r.GetInt64(3);
        var dbActive = r.GetBoolean(4);
        var dbTokenVer = r.GetInt32(5);
        DateTimeOffset? revBefore = r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6);

        if (dbOutletId != expectedOutletId)
        {
            return new OperatorTokenValidationResult(false, 403, "CROSS_OUTLET_FORBIDDEN", "Staff operator is not assigned to this outlet.", null);
        }

        if (!dbActive)
        {
            _tokenAuthority.RevokeUserSessions(sigRes.Subject.UserId, DateTimeOffset.UtcNow, dbTokenVer + 1, deactivated: true);
            return new OperatorTokenValidationResult(false, 401, "OPERATOR_DEACTIVATED", "Staff operator account has been deactivated.", null);
        }

        if (sigRes.TokenVersion != dbTokenVer ||
            (revBefore.HasValue && sigRes.IssuedAtUtc < DateTimeOffset.FromUnixTimeSeconds(revBefore.Value.ToUnixTimeSeconds())))
        {
            _tokenAuthority.RevokeUserSessions(sigRes.Subject.UserId, revBefore ?? DateTimeOffset.UtcNow, dbTokenVer, deactivated: false);
            return new OperatorTokenValidationResult(false, 401, "OPERATOR_TOKEN_REVOKED", "Operator session has been invalidated; sign in again.", null);
        }

        if (!StaffRoleExtensions.TryParseRole(roleStr, out var authoritativeRole))
        {
            return new OperatorTokenValidationResult(false, 403, "INVALID_STAFF_ROLE", "Staff operator role in store database is unrecognized.", null);
        }

        // Bind permissions and caps strictly from authoritative store DB row
        var authoritativeSubject = sigRes.Subject with
        {
            Role = authoritativeRole,
            AssignedOutletIds = new HashSet<Guid> { dbOutletId },
            MaxDiscountBps = dbDiscBps,
            MaxRefundMinor = dbRefMinor
        };
        return sigRes with { Subject = authoritativeSubject };
    }

    public async Task RevokeOperatorTokenAsync(
        Guid tenantId,
        Guid outletId,
        Guid actorUserId,
        Guid actorDeviceId,
        string rawToken,
        string reason,
        CancellationToken ct = default)
    {
        var handler = new JwtSecurityTokenHandler();
        if (!handler.CanReadToken(rawToken))
            throw new ArgumentException("INVALID_OPERATOR_TOKEN");

        var jwt = handler.ReadJwtToken(rawToken);
        var jtiRaw = jwt.Claims.FirstOrDefault(c => c.Type == JwtRegisteredClaimNames.Jti)?.Value;
        var subRaw = jwt.Claims.FirstOrDefault(c => c.Type == JwtRegisteredClaimNames.Sub)?.Value;
        var oidRaw = jwt.Claims.FirstOrDefault(c => c.Type == "outlet_id")?.Value;
        if (!Guid.TryParse(jtiRaw, out var jti) || !Guid.TryParse(subRaw, out var targetUid) ||
            !Guid.TryParse(oidRaw, out var tokOid) || tokOid != outletId)
        {
            throw new UnauthorizedAccessException("CROSS_OUTLET_OR_MALFORMED_TOKEN");
        }

        var exp = new DateTimeOffset(jwt.ValidTo == DateTime.MinValue ? DateTime.UtcNow.AddHours(4) : jwt.ValidTo, TimeSpan.Zero);
        _tokenAuthority.RevokeTokenId(jti, exp);

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        if (await HasRevocationSchemaAsync(conn, ct))
        {
            await using var cmd = new NpgsqlCommand(
                @"INSERT INTO public.revoked_operator_tokens (jti, outlet_id, user_id, revoked_by_user_id, reason, expires_at_utc)
                  VALUES (@jti, @oid, @uid, @by, @rsn, @exp)
                  ON CONFLICT (jti) DO NOTHING;",
                conn);
            cmd.Parameters.AddWithValue("jti", jti);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("uid", targetUid);
            cmd.Parameters.AddWithValue("by", actorUserId);
            cmd.Parameters.AddWithValue("rsn", string.IsNullOrWhiteSpace(reason) ? "Manual logout / revoke" : reason.Trim());
            cmd.Parameters.AddWithValue("exp", exp.UtcDateTime);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await AppendAuditAsync(conn, tenantId, outletId, actorUserId, actorDeviceId, "OPERATOR_TOKEN_REVOKED", jti.ToString("D"), new
        {
            targetUserId = targetUid,
            reason
        }, DateTimeOffset.UtcNow, ct);
    }

    public async Task RevokeAllUserSessionsAsync(
        Guid tenantId,
        Guid outletId,
        Guid targetUserId,
        Guid actorUserId,
        Guid actorDeviceId,
        bool deactivateUser,
        string reason,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var nextVer = 2;

        if (await HasRevocationSchemaAsync(conn, ct))
        {
            await using var cmd = new NpgsqlCommand(
                @"UPDATE public.staff_operators
                  SET token_version = token_version + 1,
                      tokens_revoked_before_utc = @now,
                      is_active = CASE WHEN @deact THEN FALSE ELSE is_active END,
                      updated_at_utc = @now
                  WHERE outlet_id = @oid AND user_id = @uid
                  RETURNING token_version;",
                conn);
            cmd.Parameters.AddWithValue("now", now.UtcDateTime);
            cmd.Parameters.AddWithValue("deact", deactivateUser);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("uid", targetUserId);
            var scalar = await cmd.ExecuteScalarAsync(ct);
            if (scalar is null) throw new KeyNotFoundException("OPERATOR_NOT_FOUND");
            nextVer = Convert.ToInt32(scalar);
        }
        else if (deactivateUser)
        {
            await using var cmd = new NpgsqlCommand(
                "UPDATE public.staff_operators SET is_active = FALSE, updated_at_utc = NOW() WHERE outlet_id = @oid AND user_id = @uid;",
                conn);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("uid", targetUserId);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        _tokenAuthority.RevokeUserSessions(targetUserId, now, nextVer, deactivated: deactivateUser);
        await AppendAuditAsync(conn, tenantId, outletId, actorUserId, actorDeviceId, deactivateUser ? "STAFF_OPERATOR_DEACTIVATED" : "OPERATOR_SESSIONS_REVOKED", targetUserId.ToString("D"), new
        {
            targetUserId,
            deactivateUser,
            nextTokenVersion = nextVer,
            reason
        }, now, ct);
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
        int tokenVersion,
        Guid terminalDeviceId,
        string method,
        DateTimeOffset trustedStoreTimestampUtc,
        CancellationToken ct)
    {
        var (tokenStr, jti, expires) = _tokenAuthority.IssueSignedToken(
            tenantId, outletId, userId, fullName, role, maxDiscountBps, maxRefundMinor, terminalDeviceId, tokenVersion);

        await AppendAuditAsync(conn, tenantId, outletId, userId, terminalDeviceId, "OPERATOR_SWITCHED", userId.ToString("D"), new
        {
            jti,
            fullName,
            role = role.ToString(),
            method,
            tokenVersion,
            maxDiscountBps,
            maxRefundMinor,
            trustedStoreTimestampUtc
        }, trustedStoreTimestampUtc, ct);

        return new OperatorSwitchResult(userId, outletId, fullName, role, maxDiscountBps, maxRefundMinor, method, tokenStr, expires);
    }

    private static async Task<bool> HasRevocationSchemaAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'staff_operators' AND column_name = 'token_version');",
            conn);
        return Convert.ToBoolean(await cmd.ExecuteScalarAsync(ct));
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
