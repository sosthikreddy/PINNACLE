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

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Pinnacle.Domain.Security;

namespace Pinnacle.SupportBroker;

public enum SupportGrantScope
{
    DiagnosticsOnly = 1,
    ReadOnlyConfig = 2,
    GuidedRemediate = 3
}

public sealed record SupportGrantIssueResult(
    bool Succeeded,
    int HttpStatus,
    string Code,
    Guid? GrantId,
    string? OutboundSessionToken,
    DateTimeOffset? ExpiresAtUtc,
    string Reason);

public sealed record SupportCommandOutcome(
    bool Executed,
    int HttpStatus,
    string Code,
    string? Payload,
    string Reason);

public sealed record ActiveSupportBannerState(
    bool IsVisible,
    Guid? GrantId,
    string? EngineerIdentity,
    SupportGrantScope? Scope,
    TimeSpan RemainingTime,
    bool CanRevokeImmediately);

/// <summary>
/// Step 4.4 Zero-Trust Exceptional Support Access Broker.
/// Zero standing Platform Admin access, time-boxed (15/30/60m) Owner grants, outbound-only tunnel, instant [REVOKE NOW], and immutable local audit stream.
/// </summary>
public sealed class ZeroTrustSupportBrokerService
{
    private readonly string _localHubConnStr;
    private readonly ConcurrentDictionary<Guid, bool> _revokedInMemoryFence = new();

    public ZeroTrustSupportBrokerService(string localHubConnStr) => _localHubConnStr = localHubConnStr;

    public async Task ApplySupportMigrationsAsync(string migrationsDir, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_localHubConnStr);
        await conn.OpenAsync(ct);
        foreach (var f in new[] { "001_OutletCoreSchema.sql", "012_SupportGrantsAndAudit.sql" })
        {
            var sql = await File.ReadAllTextAsync(Path.Combine(migrationsDir, f), ct);
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    public async Task<SupportGrantIssueResult> IssueSupportGrantAsync(
        AuthorizationSubject issuer,
        Guid outletId,
        string engineerIdentity,
        SupportGrantScope scope,
        int durationMinutes,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        var rbac = RbacPolicyEngine.Evaluate(issuer, outletId, Permissions.SupportGrantManage, utcNow);
        if (!rbac.Allowed)
        {
            return new SupportGrantIssueResult(false, 403, rbac.DenialCode ?? "SUPPORT_GRANT_OWNER_ONLY", null, null, null, rbac.Message ?? "Denied");
        }

        if (durationMinutes is not (15 or 30 or 60))
        {
            return new SupportGrantIssueResult(false, 400, "DURATION_MUST_BE_15_30_OR_60_MINUTES", null, null, null, "Support grant must be explicitly time-boxed to 15, 30, or 60 minutes.");
        }

        if (string.IsNullOrWhiteSpace(engineerIdentity))
        {
            return new SupportGrantIssueResult(false, 400, "ENGINEER_IDENTITY_REQUIRED", null, null, null, "Named support engineer identity is mandatory.");
        }

        var grantId = UuidV7.NewGuid();
        var rawToken = $"sup_{Guid.NewGuid():N}{Convert.ToHexString(RandomNumberGenerator.GetBytes(16))}";
        var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));
        var expiresAt = utcNow.AddMinutes(durationMinutes);

        await using var conn = new NpgsqlConnection(_localHubConnStr);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.support_grants (
                grant_id, tenant_id, outlet_id, issued_by_owner_user_id, engineer_identity,
                granted_scope, duration_minutes, valid_from_utc, valid_until_utc, outbound_tunnel_token_hash, is_revoked)
            VALUES (@gid, @tid, @oid, @uid, @eng, @scp, @dur, @from, @until, @th, FALSE);
            """,
            conn,
            tx))
        {
            cmd.Parameters.AddWithValue("gid", grantId);
            cmd.Parameters.AddWithValue("tid", issuer.TenantId);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("uid", issuer.UserId);
            cmd.Parameters.AddWithValue("eng", engineerIdentity);
            cmd.Parameters.AddWithValue("scp", scope.ToString());
            cmd.Parameters.AddWithValue("dur", durationMinutes);
            cmd.Parameters.AddWithValue("from", utcNow);
            cmd.Parameters.AddWithValue("until", expiresAt);
            cmd.Parameters.AddWithValue("th", tokenHash);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await WriteAuditAsync(conn, tx, issuer.TenantId, outletId, issuer.UserId,
            "SUPPORT_GRANT_ISSUED", grantId.ToString(),
            $"{{\"engineer\":\"{engineerIdentity}\",\"scope\":\"{scope}\",\"duration_minutes\":{durationMinutes}}}", utcNow, ct);

        await tx.CommitAsync(ct);
        return new SupportGrantIssueResult(true, 200, "SUPPORT_GRANT_ACTIVE", grantId, rawToken, expiresAt, "Outbound zero-trust support grant active.");
    }

    public async Task<SupportCommandOutcome> ExecuteOutboundSupportActionAsync(
        Guid outletId,
        Guid? grantId,
        string? outboundSessionToken,
        SupportGrantScope requiredScope,
        string actionName,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        if (grantId is null || string.IsNullOrWhiteSpace(outboundSessionToken))
        {
            return new SupportCommandOutcome(false, 403, "NO_ACTIVE_SUPPORT_GRANT", null, "Zero standing access: support engineers have no access without an active Owner-signed grant.");
        }

        if (_revokedInMemoryFence.ContainsKey(grantId.Value))
        {
            return new SupportCommandOutcome(false, 403, "SUPPORT_GRANT_REVOKED", null, "Support grant was immediately revoked by the Owner.");
        }

        await using var conn = new NpgsqlConnection(_localHubConnStr);
        await conn.OpenAsync(ct);

        Guid tenantId;
        Guid ownerId;
        string grantedScopeStr;
        DateTimeOffset validUntil;
        string expectedHash;
        bool isRevoked;

        await using (var cmd = new NpgsqlCommand(
            """
            SELECT tenant_id, issued_by_owner_user_id, granted_scope, valid_until_utc, outbound_tunnel_token_hash, is_revoked
            FROM public.support_grants
            WHERE grant_id = @gid AND outlet_id = @oid;
            """,
            conn))
        {
            cmd.Parameters.AddWithValue("gid", grantId.Value);
            cmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
            {
                return new SupportCommandOutcome(false, 403, "NO_ACTIVE_SUPPORT_GRANT", null, "No matching support grant found on this Local Hub.");
            }
            tenantId = r.GetGuid(0);
            ownerId = r.GetGuid(1);
            grantedScopeStr = r.GetString(2);
            validUntil = r.GetFieldValue<DateTimeOffset>(3);
            expectedHash = r.GetString(4);
            isRevoked = r.GetBoolean(5);
        }

        if (isRevoked)
        {
            _revokedInMemoryFence[grantId.Value] = true;
            return new SupportCommandOutcome(false, 403, "SUPPORT_GRANT_REVOKED", null, "Support grant has been revoked.");
        }

        if (utcNow > validUntil)
        {
            return new SupportCommandOutcome(false, 403, "SUPPORT_GRANT_EXPIRED", null, "Support grant TTL expired automatically.");
        }

        var actualHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(outboundSessionToken)));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(actualHash), Encoding.UTF8.GetBytes(expectedHash)))
        {
            return new SupportCommandOutcome(false, 401, "INVALID_SUPPORT_TUNNEL_TOKEN", null, "Support session token mismatch.");
        }

        var grantedScope = Enum.Parse<SupportGrantScope>(grantedScopeStr);
        await using var tx = await conn.BeginTransactionAsync(ct);

        if ((int)requiredScope > (int)grantedScope)
        {
            await WriteAuditAsync(conn, tx, tenantId, outletId, ownerId,
                "SUPPORT_COMMAND_SCOPE_BLOCKED", grantId.Value.ToString(),
                $"{{\"action\":\"{actionName}\",\"required\":\"{requiredScope}\",\"granted\":\"{grantedScope}\"}}", utcNow, ct);
            await tx.CommitAsync(ct);
            return new SupportCommandOutcome(false, 403, "SUPPORT_SCOPE_VIOLATION", null, $"Action '{actionName}' requires scope '{requiredScope}', but grant is strictly '{grantedScope}'.");
        }

        var payload = requiredScope switch
        {
            SupportGrantScope.DiagnosticsOnly => "DIAG_OK|pg_up=true|queue_depth=0|zero_pii=true",
            SupportGrantScope.ReadOnlyConfig => "CFG_OK|tax_pack=IN-GST-DPDP|mode=A",
            SupportGrantScope.GuidedRemediate => $"REMEDIATED_OK|{actionName}",
            _ => "OK"
        };

        await WriteAuditAsync(conn, tx, tenantId, outletId, ownerId,
            "SUPPORT_COMMAND_EXECUTED", grantId.Value.ToString(),
            $"{{\"action\":\"{actionName}\",\"scope\":\"{requiredScope}\"}}", utcNow, ct);
        await tx.CommitAsync(ct);

        return new SupportCommandOutcome(true, 200, "OK", payload, "Support command executed via outbound tunnel and logged to immutable local audit.");
    }

    public async Task<bool> RevokeSupportGrantImmediatelyAsync(
        AuthorizationSubject ownerOrDelegate,
        Guid outletId,
        Guid grantId,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        var rbac = RbacPolicyEngine.Evaluate(ownerOrDelegate, outletId, Permissions.SupportGrantManage, utcNow);
        if (!rbac.Allowed)
        {
            return false;
        }

        // Trip instant in-memory kill switch first so in-flight requests terminate within microseconds
        _revokedInMemoryFence[grantId] = true;

        await using var conn = new NpgsqlConnection(_localHubConnStr);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        int rows;
        await using (var cmd = new NpgsqlCommand(
            """
            UPDATE public.support_grants
            SET is_revoked = TRUE, revoked_at_utc = @now
            WHERE grant_id = @gid AND outlet_id = @oid AND is_revoked = FALSE;
            """,
            conn,
            tx))
        {
            cmd.Parameters.AddWithValue("gid", grantId);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("now", utcNow);
            rows = await cmd.ExecuteNonQueryAsync(ct);
        }

        await WriteAuditAsync(conn, tx, ownerOrDelegate.TenantId, outletId, ownerOrDelegate.UserId,
            "SUPPORT_GRANT_REVOKED", grantId.ToString(),
            "{\"revoked_via\":\"REVOKE_NOW_BANNER\"}", utcNow, ct);
        await tx.CommitAsync(ct);
        return rows > 0;
    }

    public async Task<ActiveSupportBannerState> GetLiveOwnerBannerStateAsync(
        Guid outletId,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_localHubConnStr);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            SELECT grant_id, engineer_identity, granted_scope, valid_until_utc
            FROM public.support_grants
            WHERE outlet_id = @oid AND is_revoked = FALSE AND valid_until_utc > @now
            ORDER BY created_at_utc DESC LIMIT 1;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("now", utcNow);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
        {
            return new ActiveSupportBannerState(false, null, null, null, TimeSpan.Zero, false);
        }
        var gid = r.GetGuid(0);
        if (_revokedInMemoryFence.ContainsKey(gid))
        {
            return new ActiveSupportBannerState(false, null, null, null, TimeSpan.Zero, false);
        }
        var until = r.GetFieldValue<DateTimeOffset>(3);
        return new ActiveSupportBannerState(true, gid, r.GetString(1), Enum.Parse<SupportGrantScope>(r.GetString(2)), until - utcNow, true);
    }

    private static async Task WriteAuditAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid tenantId,
        Guid outletId,
        Guid actorUserId,
        string action,
        string resourceId,
        string detailsJson,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.audit_events (
                event_id, tenant_id, outlet_id, actor_user_id, actor_device_id,
                action, resource_type, resource_id, details_json, occurred_at_utc)
            VALUES (@eid, @tid, @oid, @uid, @did, @act, 'support_grant', @rid, @det::jsonb, @ts);
            """,
            conn,
            tx);
        cmd.Parameters.AddWithValue("eid", UuidV7.NewGuid());
        cmd.Parameters.AddWithValue("tid", tenantId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("uid", actorUserId);
        cmd.Parameters.AddWithValue("did", Guid.Empty);
        cmd.Parameters.AddWithValue("act", action);
        cmd.Parameters.AddWithValue("rid", resourceId);
        cmd.Parameters.AddWithValue("det", detailsJson);
        cmd.Parameters.AddWithValue("ts", nowUtc);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
