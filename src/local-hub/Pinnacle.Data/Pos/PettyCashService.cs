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
using System.Text.Json;
using Npgsql;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.Hal.Contracts;

namespace Pinnacle.Data.Pos;

public static class PettyCashCategories
{
    public static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "ICE",
        "COOKING_GAS",
        "VEGETABLES_DAIRY",
        "STAFF_TEA_MEAL",
        "PACKAGING_EMERGENCY",
        "REPAIRS_MISC"
    };
}

public sealed record IssuePettyCashVoucherRequest(
    Guid IdempotencyKey,
    Guid TenantId,
    Guid OutletId,
    Guid ShiftId,
    string ExpenseCategory,
    long AmountMinor,
    string Reason,
    Guid? ReceiptMediaId,
    AuthorizationSubject Actor,
    Guid ActorDeviceId,
    DateTimeOffset TrustedStoreTimestampUtc,
    Guid? ApprovingManagerUserId = null);

public sealed record PettyCashVoucherRecord(
    Guid VoucherId,
    Guid ShiftId,
    string VoucherNumber,
    string ExpenseCategory,
    long AmountMinor,
    string Reason,
    Guid? ReceiptMediaId,
    string ApprovalStatus,
    Guid CreatedByUserId,
    Guid? ApprovedByUserId,
    DateTimeOffset OccurredAtUtc,
    bool ReplayedFromIdempotency);

/// <summary>
/// Manages gap-free immutable Petty Cash / Drawer Payout vouchers with configurable manager approval thresholds.
/// </summary>
public sealed class PettyCashService
{
    private readonly string _connectionString;
    private readonly ICashDrawer? _drawerController;

    public PettyCashService(string connectionString, ICashDrawer? drawerController = null)
    {
        _connectionString = connectionString;
        _drawerController = drawerController;
    }

    public async Task ConfigureThresholdAsync(Guid outletId, long managerApprovalThresholdMinor, CancellationToken ct = default)
    {
        if (managerApprovalThresholdMinor < 0)
            throw new ArgumentOutOfRangeException(nameof(managerApprovalThresholdMinor));

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO public.outlet_shift_policies (outlet_id, petty_cash_manager_threshold_minor)
              VALUES (@oid, @thr)
              ON CONFLICT (outlet_id) DO UPDATE SET
                petty_cash_manager_threshold_minor = EXCLUDED.petty_cash_manager_threshold_minor,
                updated_at_utc = NOW();",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("thr", managerApprovalThresholdMinor);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<PettyCashVoucherRecord> IssueVoucherAsync(IssuePettyCashVoucherRequest req, CancellationToken ct = default)
    {
        if (req.AmountMinor <= 0)
            throw new ArgumentOutOfRangeException(nameof(req.AmountMinor), "Petty cash payout amount must be positive.");
        if (string.IsNullOrWhiteSpace(req.Reason))
            throw new ArgumentException("PETTY_CASH_REASON_REQUIRED: Reason must be supplied.", nameof(req));
        var category = (req.ExpenseCategory ?? string.Empty).Trim().ToUpperInvariant();
        if (!PettyCashCategories.Allowed.Contains(category))
            throw new ArgumentException($"INVALID_PETTY_CASH_CATEGORY: '{category}' is not an allowed expense category.", nameof(req));

        var basePerm = RbacPolicyEngine.Evaluate(req.Actor, req.OutletId, Permissions.ShiftOpenClose, req.TrustedStoreTimestampUtc);
        if (!basePerm.Allowed)
            throw new UnauthorizedAccessException($"{basePerm.DenialCode}: {basePerm.Message}");

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var dup = new NpgsqlCommand(
            @"SELECT voucher_id, shift_id, voucher_number, expense_category, amount_minor, reason, receipt_media_id,
                     approval_status, created_by_user_id, approved_by_user_id, occurred_at_utc
              FROM public.petty_cash_vouchers
              WHERE idempotency_key = @ik;",
            conn, tx))
        {
            dup.Parameters.AddWithValue("ik", req.IdempotencyKey);
            await using var dr = await dup.ExecuteReaderAsync(ct);
            if (await dr.ReadAsync(ct))
            {
                var existing = new PettyCashVoucherRecord(
                    dr.GetGuid(0), dr.GetGuid(1), dr.GetString(2), dr.GetString(3), dr.GetInt64(4),
                    dr.GetString(5), dr.IsDBNull(6) ? null : dr.GetGuid(6), dr.GetString(7),
                    dr.GetGuid(8), dr.IsDBNull(9) ? null : dr.GetGuid(9),
                    dr.GetFieldValue<DateTimeOffset>(10), ReplayedFromIdempotency: true);
                await dr.CloseAsync();
                await tx.CommitAsync(ct);
                return existing;
            }
        }

        // Verify shift is OPEN
        await using (var chkShift = new NpgsqlCommand(
            "SELECT status FROM public.register_shifts WHERE outlet_id = @oid AND shift_id = @sid FOR UPDATE;",
            conn, tx))
        {
            chkShift.Parameters.AddWithValue("oid", req.OutletId);
            chkShift.Parameters.AddWithValue("sid", req.ShiftId);
            var st = await chkShift.ExecuteScalarAsync(ct) as string;
            if (!string.Equals(st, "OPEN", StringComparison.Ordinal))
                throw new InvalidOperationException("PETTY_CASH_REQUIRES_OPEN_SHIFT: Shift must be OPEN to record drawer payout.");
        }

        var thresholdMinor = 50_000L;
        await using (var thrCmd = new NpgsqlCommand(
            "SELECT petty_cash_manager_threshold_minor FROM public.outlet_shift_policies WHERE outlet_id = @oid;",
            conn, tx))
        {
            thrCmd.Parameters.AddWithValue("oid", req.OutletId);
            if (await thrCmd.ExecuteScalarAsync(ct) is long configured)
                thresholdMinor = configured;
        }

        var approvalStatus = "AUTO_APPROVED";
        Guid? approvedBy = req.Actor.UserId;
        string? overrideTokenId = null;

        if (req.AmountMinor > thresholdMinor)
        {
            if (req.Actor.Role is StaffRole.Owner or StaffRole.Manager)
            {
                approvalStatus = "MANAGER_APPROVED";
            }
            else
            {
                // Cashier payout exceeding threshold requires valid 60s single-use override approval
                var ovDecision = RbacPolicyEngine.Evaluate(
                    req.Actor,
                    req.OutletId,
                    Permissions.CashDrawerNoSale,
                    req.TrustedStoreTimestampUtc);
                if (!ovDecision.Allowed)
                {
                    throw new UnauthorizedAccessException(
                        $"PETTY_CASH_MANAGER_APPROVAL_REQUIRED: Payout {req.AmountMinor} exceeds outlet threshold {thresholdMinor}. {ovDecision.DenialCode}: {ovDecision.Message}");
                }

                approvalStatus = "MANAGER_APPROVED";
                approvedBy = req.ApprovingManagerUserId;
                overrideTokenId = req.Actor.OverrideTicket?.TokenId;
            }
        }

        await using (var initSeq = new NpgsqlCommand(
            "INSERT INTO public.petty_cash_sequences (outlet_id, series_prefix, last_sequence_no) VALUES (@oid, 'PCV', 0) ON CONFLICT DO NOTHING;",
            conn, tx))
        {
            initSeq.Parameters.AddWithValue("oid", req.OutletId);
            await initSeq.ExecuteNonQueryAsync(ct);
        }

        long seqNo;
        await using (var incSeq = new NpgsqlCommand(
            "UPDATE public.petty_cash_sequences SET last_sequence_no = last_sequence_no + 1 WHERE outlet_id = @oid RETURNING last_sequence_no;",
            conn, tx))
        {
            incSeq.Parameters.AddWithValue("oid", req.OutletId);
            seqNo = (long)(await incSeq.ExecuteScalarAsync(ct))!;
        }

        var voucherId = UuidV7.NewGuid();
        var voucherNumber = $"PCV-{seqNo:D6}";

        await using (var ins = new NpgsqlCommand(
            @"INSERT INTO public.petty_cash_vouchers
              (voucher_id, outlet_id, shift_id, voucher_number, expense_category, amount_minor, reason, receipt_media_id,
               created_by_user_id, created_by_device_id, approval_status, approved_by_user_id, override_approval_id, idempotency_key, occurred_at_utc)
              VALUES
              (@vid, @oid, @sid, @vnum, @cat, @amt, @rsn, @med,
               @uid, @did, @ast, @abid, @ov, @ik, @occ);",
            conn, tx))
        {
            ins.Parameters.AddWithValue("vid", voucherId);
            ins.Parameters.AddWithValue("oid", req.OutletId);
            ins.Parameters.AddWithValue("sid", req.ShiftId);
            ins.Parameters.AddWithValue("vnum", voucherNumber);
            ins.Parameters.AddWithValue("cat", category);
            ins.Parameters.AddWithValue("amt", req.AmountMinor);
            ins.Parameters.AddWithValue("rsn", req.Reason.Trim());
            ins.Parameters.AddWithValue("med", (object?)req.ReceiptMediaId ?? DBNull.Value);
            ins.Parameters.AddWithValue("uid", req.Actor.UserId);
            ins.Parameters.AddWithValue("did", req.ActorDeviceId);
            ins.Parameters.AddWithValue("ast", approvalStatus);
            ins.Parameters.AddWithValue("abid", (object?)approvedBy ?? DBNull.Value);
            ins.Parameters.AddWithValue("ov", (object?)overrideTokenId ?? DBNull.Value);
            ins.Parameters.AddWithValue("ik", req.IdempotencyKey);
            ins.Parameters.AddWithValue("occ", req.TrustedStoreTimestampUtc.UtcDateTime);
            await ins.ExecuteNonQueryAsync(ct);
        }

        await using (var aud = new NpgsqlCommand(
            @"INSERT INTO public.audit_events
              (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json, occurred_at_utc)
              VALUES (@eid, @tid, @oid, @uid, @did, 'PETTY_CASH_PAYOUT', 'PettyCashVoucher', @rid, @det::jsonb, @occ);",
            conn, tx))
        {
            aud.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            aud.Parameters.AddWithValue("tid", req.TenantId);
            aud.Parameters.AddWithValue("oid", req.OutletId);
            aud.Parameters.AddWithValue("uid", req.Actor.UserId);
            aud.Parameters.AddWithValue("did", req.ActorDeviceId);
            aud.Parameters.AddWithValue("rid", voucherNumber);
            aud.Parameters.AddWithValue("det", JsonSerializer.Serialize(new
            {
                voucherId,
                req.ShiftId,
                category,
                req.AmountMinor,
                reason = req.Reason.Trim(),
                req.ReceiptMediaId,
                approvalStatus,
                approvedBy,
                overrideTokenId,
                trustedStoreTimestampUtc = req.TrustedStoreTimestampUtc
            }));
            aud.Parameters.AddWithValue("occ", req.TrustedStoreTimestampUtc.UtcDateTime);
            await aud.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);

        if (_drawerController is not null)
        {
            await _drawerController.KickOpenAsync($"PETTY_CASH:{voucherNumber}", overrideTokenId, ct);
        }

        return new PettyCashVoucherRecord(
            voucherId, req.ShiftId, voucherNumber, category, req.AmountMinor,
            req.Reason.Trim(), req.ReceiptMediaId, approvalStatus,
            req.Actor.UserId, approvedBy, req.TrustedStoreTimestampUtc, ReplayedFromIdempotency: false);
    }

    public async Task<IReadOnlyList<PettyCashVoucherRecord>> ListVouchersAsync(
        Guid outletId,
        Guid? shiftId = null,
        CancellationToken ct = default)
    {
        var list = new List<PettyCashVoucherRecord>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"SELECT voucher_id, shift_id, voucher_number, expense_category, amount_minor, reason, receipt_media_id,
                     approval_status, created_by_user_id, approved_by_user_id, occurred_at_utc
              FROM public.petty_cash_vouchers
              WHERE outlet_id = @oid AND (@sid IS NULL OR shift_id = @sid)
              ORDER BY occurred_at_utc DESC;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.Add(new NpgsqlParameter("sid", NpgsqlTypes.NpgsqlDbType.Uuid)
        {
            Value = (object?)shiftId ?? DBNull.Value
        });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new PettyCashVoucherRecord(
                r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetInt64(4),
                r.GetString(5), r.IsDBNull(6) ? null : r.GetGuid(6), r.GetString(7),
                r.GetGuid(8), r.IsDBNull(9) ? null : r.GetGuid(9),
                r.GetFieldValue<DateTimeOffset>(10), ReplayedFromIdempotency: false));
        }
        return list;
    }
}
