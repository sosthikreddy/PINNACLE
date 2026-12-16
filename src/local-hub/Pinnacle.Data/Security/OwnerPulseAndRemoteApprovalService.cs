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
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;

namespace Pinnacle.Data.Security;

public sealed record OwnerLivePulseDashboard(
    Guid OutletId,
    long GrossSalesMinor,
    long NetSalesMinor,
    long MaxShiftVarianceAbsMinor,
    int PostKotVoidAndRefundEvents,
    int OpenDishMarginAlerts,
    int PendingRemoteApprovals,
    DateTimeOffset GeneratedAtUtc);

public sealed record RemoteApprovalRequestItem(
    Guid ApprovalId,
    Guid TenantId,
    Guid OutletId,
    string RequestType,
    string PermissionCode,
    Guid RequestedByUserId,
    string RequestedByName,
    long RequestedAmountMinor,
    int RequestedDiscountBps,
    string Reason,
    string Status,
    string? SignedOverrideToken,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset CreatedAtUtc);

public sealed record RemoteApprovalResolution(
    Guid ApprovalId,
    string Status,
    OverrideApprovalTicket? IssuedTicket,
    string? SignedOverrideToken);

/// <summary>
/// Phase 2 #12: Owner live mobile pulse metrics and one-tap cryptographic remote override approvals.
/// </summary>
public sealed class OwnerPulseAndRemoteApprovalService
{
    private readonly string _connectionString;
    private readonly byte[] _hmacSecret32;

    public OwnerPulseAndRemoteApprovalService(string connectionString, byte[]? hmacSecret32 = null)
    {
        _connectionString = connectionString;
        _hmacSecret32 = hmacSecret32 is { Length: >= 32 }
            ? hmacSecret32
            : SHA256.HashData(Encoding.UTF8.GetBytes($"pinnacle-remote-approval:{connectionString}"));
    }

    public async Task<OwnerLivePulseDashboard> GetLivePulseAsync(Guid outletId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        long gross = 0, cnRefunds = 0, maxVar = 0;
        int riskEvents = 0, marginAlerts = 0, pendingApprovals = 0;

        await using (var inv = new NpgsqlCommand(
            "SELECT COALESCE(SUM(grand_total_minor), 0)::bigint FROM public.invoices WHERE outlet_id = @oid;", conn))
        {
            inv.Parameters.AddWithValue("oid", outletId);
            gross = (long)(await inv.ExecuteScalarAsync(ct) ?? 0L);
        }

        await using (var cn = new NpgsqlCommand(
            "SELECT COALESCE(SUM(refund_total_minor), 0)::bigint FROM public.credit_notes WHERE outlet_id = @oid;", conn))
        {
            cn.Parameters.AddWithValue("oid", outletId);
            cnRefunds = (long)(await cn.ExecuteScalarAsync(ct) ?? 0L);
        }

        await using (var shf = new NpgsqlCommand(
            "SELECT COALESCE(MAX(ABS(variance_minor)), 0)::bigint FROM public.register_shifts WHERE outlet_id = @oid AND variance_minor IS NOT NULL;", conn))
        {
            shf.Parameters.AddWithValue("oid", outletId);
            maxVar = (long)(await shf.ExecuteScalarAsync(ct) ?? 0L);
        }

        await using (var aud = new NpgsqlCommand(
            "SELECT COUNT(*)::int FROM public.audit_events WHERE outlet_id = @oid AND action IN ('CREDIT_NOTE_ISSUED', 'POST_KOT_VOID', 'PETTY_CASH_PAYOUT');", conn))
        {
            aud.Parameters.AddWithValue("oid", outletId);
            riskEvents = Convert.ToInt32(await aud.ExecuteScalarAsync(ct) ?? 0);
        }

        await using (var ma = new NpgsqlCommand(
            "SELECT COUNT(*)::int FROM public.dish_margin_alerts WHERE outlet_id = @oid AND acknowledged = FALSE;", conn))
        {
            ma.Parameters.AddWithValue("oid", outletId);
            marginAlerts = Convert.ToInt32(await ma.ExecuteScalarAsync(ct) ?? 0);
        }

        await using (var pa = new NpgsqlCommand(
            "SELECT COUNT(*)::int FROM public.remote_approval_requests WHERE outlet_id = @oid AND status = 'PENDING';", conn))
        {
            pa.Parameters.AddWithValue("oid", outletId);
            pendingApprovals = Convert.ToInt32(await pa.ExecuteScalarAsync(ct) ?? 0);
        }

        return new OwnerLivePulseDashboard(outletId, gross, gross - cnRefunds, maxVar, riskEvents, marginAlerts, pendingApprovals, DateTimeOffset.UtcNow);
    }

    public async Task<RemoteApprovalRequestItem> CreateRequestAsync(
        Guid tenantId,
        Guid outletId,
        string requestType,
        string permissionCode,
        Guid requestedByUserId,
        string requestedByName,
        Guid? orderId,
        Guid? invoiceId,
        long amountMinor,
        int discountBps,
        string reason,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Reason is required for remote override approval.", nameof(reason));
        var approvalId = UuidV7.NewGuid();
        var exp = nowUtc.AddMinutes(5);

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using (var ins = new NpgsqlCommand(
            @"INSERT INTO public.remote_approval_requests
              (approval_id, tenant_id, outlet_id, request_type, permission_code, requested_by_user_id, requested_by_name,
               order_id, invoice_id, requested_amount_minor, requested_discount_bps, reason, status, expires_at_utc, created_at_utc)
              VALUES (@aid, @tid, @oid, @rt, @pc, @uid, @unm, @ord, @iid, @amt, @disc, @rsn, 'PENDING', @exp, @now);",
            conn))
        {
            ins.Parameters.AddWithValue("aid", approvalId);
            ins.Parameters.AddWithValue("tid", tenantId);
            ins.Parameters.AddWithValue("oid", outletId);
            ins.Parameters.AddWithValue("rt", requestType.Trim().ToUpperInvariant());
            ins.Parameters.AddWithValue("pc", permissionCode);
            ins.Parameters.AddWithValue("uid", requestedByUserId);
            ins.Parameters.AddWithValue("unm", requestedByName.Trim());
            ins.Parameters.AddWithValue("ord", (object?)orderId ?? DBNull.Value);
            ins.Parameters.AddWithValue("iid", (object?)invoiceId ?? DBNull.Value);
            ins.Parameters.AddWithValue("amt", amountMinor);
            ins.Parameters.AddWithValue("disc", discountBps);
            ins.Parameters.AddWithValue("rsn", reason.Trim());
            ins.Parameters.AddWithValue("exp", exp.UtcDateTime);
            ins.Parameters.AddWithValue("now", nowUtc.UtcDateTime);
            await ins.ExecuteNonQueryAsync(ct);
        }

        return new RemoteApprovalRequestItem(approvalId, tenantId, outletId, requestType.Trim().ToUpperInvariant(), permissionCode,
            requestedByUserId, requestedByName.Trim(), amountMinor, discountBps, reason.Trim(), "PENDING", null, exp, nowUtc);
    }

    public async Task<RemoteApprovalResolution> ResolveRequestAsync(
        Guid outletId,
        Guid approvalId,
        AuthorizationSubject approver,
        bool approve,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        var dec = RbacPolicyEngine.Evaluate(approver, outletId, Permissions.ApprovalIssueOverride, nowUtc);
        if (!dec.Allowed) throw new UnauthorizedAccessException($"{dec.DenialCode}: {dec.Message}");

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        Guid tenantId;
        string permissionCode, status;
        await using (var q = new NpgsqlCommand(
            "SELECT tenant_id, permission_code, status FROM public.remote_approval_requests WHERE outlet_id = @oid AND approval_id = @aid FOR UPDATE;",
            conn, tx))
        {
            q.Parameters.AddWithValue("oid", outletId);
            q.Parameters.AddWithValue("aid", approvalId);
            await using var r = await q.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("REMOTE_APPROVAL_NOT_FOUND");
            tenantId = r.GetGuid(0);
            permissionCode = r.GetString(1);
            status = r.GetString(2);
        }

        if (status != "PENDING")
            throw new InvalidOperationException($"REMOTE_APPROVAL_ALREADY_RESOLVED: Status is '{status}'.");

        var nextStatus = approve ? "APPROVED" : "REJECTED";
        OverrideApprovalTicket? ticket = null;
        string? signedToken = null;

        if (approve)
        {
            var tokenId = $"RMOV-{approvalId:N}"[..20];
            var sigBytes = HMACSHA256.HashData(_hmacSecret32, Encoding.UTF8.GetBytes($"{tokenId}|{tenantId:D}|{outletId:D}|{permissionCode}|{nowUtc.ToUnixTimeSeconds()}"));
            signedToken = $"{tokenId}.{Convert.ToHexString(sigBytes)[..24]}";
            ticket = new OverrideApprovalTicket(tokenId, tenantId, outletId, permissionCode, nowUtc, nowUtc.AddSeconds(60), IsConsumed: false);
        }

        await using (var upd = new NpgsqlCommand(
            @"UPDATE public.remote_approval_requests
              SET status = @st, approved_by_user_id = @uid, signed_override_token = @tok, resolved_at_utc = @now
              WHERE approval_id = @aid;",
            conn, tx))
        {
            upd.Parameters.AddWithValue("st", nextStatus);
            upd.Parameters.AddWithValue("uid", approver.UserId);
            upd.Parameters.AddWithValue("tok", (object?)signedToken ?? DBNull.Value);
            upd.Parameters.AddWithValue("now", nowUtc.UtcDateTime);
            upd.Parameters.AddWithValue("aid", approvalId);
            await upd.ExecuteNonQueryAsync(ct);
        }

        await using (var aud = new NpgsqlCommand(
            @"INSERT INTO public.audit_events
              (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json, occurred_at_utc)
              VALUES (@eid, @tid, @oid, @uid, @did, @act, 'RemoteApproval', @rid, @det::jsonb, @now);",
            conn, tx))
        {
            aud.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            aud.Parameters.AddWithValue("tid", tenantId);
            aud.Parameters.AddWithValue("oid", outletId);
            aud.Parameters.AddWithValue("uid", approver.UserId);
            aud.Parameters.AddWithValue("did", approver.TerminalId ?? outletId);
            aud.Parameters.AddWithValue("act", approve ? "REMOTE_APPROVAL_GRANTED" : "REMOTE_APPROVAL_REJECTED");
            aud.Parameters.AddWithValue("rid", approvalId.ToString("D"));
            aud.Parameters.AddWithValue("det", JsonSerializer.Serialize(new { permissionCode, approverRole = approver.Role?.ToString(), signedToken, resolvedAtUtc = nowUtc }));
            aud.Parameters.AddWithValue("now", nowUtc.UtcDateTime);
            await aud.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new RemoteApprovalResolution(approvalId, nextStatus, ticket, signedToken);
    }

    public async Task<IReadOnlyList<RemoteApprovalRequestItem>> ListRequestsAsync(Guid outletId, CancellationToken ct = default)
    {
        var list = new List<RemoteApprovalRequestItem>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"SELECT approval_id, tenant_id, outlet_id, request_type, permission_code, requested_by_user_id, requested_by_name,
                     requested_amount_minor, requested_discount_bps, reason, status, signed_override_token, expires_at_utc, created_at_utc
              FROM public.remote_approval_requests
              WHERE outlet_id = @oid
              ORDER BY created_at_utc DESC LIMIT 50;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new RemoteApprovalRequestItem(
                r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3), r.GetString(4), r.GetGuid(5), r.GetString(6),
                r.GetInt64(7), r.GetInt32(8), r.GetString(9), r.GetString(10), r.IsDBNull(11) ? null : r.GetString(11),
                r.GetFieldValue<DateTimeOffset>(12), r.GetFieldValue<DateTimeOffset>(13)));
        }
        return list;
    }
}
