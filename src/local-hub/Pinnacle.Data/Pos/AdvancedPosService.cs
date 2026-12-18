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
using Pinnacle.Data.Ledger;
using Pinnacle.Domain.Pos;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;

namespace Pinnacle.Data.Pos;

public sealed record SplitTenderAllocation(string TenderMode, long AmountMinor, string GatewayRef, string? MaskedLast4, Guid? KhataAccountId = null);

public sealed record CreditNoteIssueRequest(
    Guid IdempotencyKey,
    Guid TenantId,
    Guid OutletId,
    Guid OriginalInvoiceId,
    Guid ShiftId,
    AuthorizationSubject Actor,
    string Reason,
    long RefundAmountMinor,
    string RefundTenderMode,
    string GatewayReference,
    bool IssueReplacementInvoice = false,
    IReadOnlyList<TaxCalculationLineInput>? ReplacementLines = null,
    IReadOnlyList<SplitTenderAllocation>? ReplacementSettlement = null);

public sealed record IssuedCreditNoteResult(
    Guid CreditNoteId,
    string CreditNoteNumber,
    long RefundAmountMinor,
    Guid? ReplacementInvoiceId,
    bool ReplayedFromIdempotency);

public sealed record AccountingConservationSummary(
    long TotalPaymentsMinor,
    long TotalKhataDebitsMinor,
    long TotalRefundsMinor,
    long TotalInvoicedMinor,
    long NetInvoicedTotalMinor,
    long DiscrepancyMinor,
    bool IsBalanced);

/// <summary>
/// Step 2.1 Advanced Hospitality service: Floor Plan heatmaps, transfers/merges, course hold/fire,
/// split bills, pickup queues, and audited Credit Notes + Replacement Invoices.
/// </summary>
public sealed class AdvancedPosService
{
    private readonly string _connectionString;
    private readonly InvoiceLedgerService _invoiceLedger;

    public AdvancedPosService(string connectionString, InvoiceLedgerService invoiceLedger)
    {
        _connectionString = connectionString;
        _invoiceLedger = invoiceLedger;
    }

    public async Task ApplyPhase2Step1MigrationsAsync(string migrationsDir, CancellationToken ct = default)
    {
        var files = new[]
        {
            "001_OutletCoreSchema.sql",
            "002_MenuAndOrdersSchema.sql",
            "003_AdvancedPosAndCreditNotes.sql"
        };
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        foreach (var f in files)
        {
            var sql = await File.ReadAllTextAsync(Path.Combine(migrationsDir, f), ct);
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    public async Task SaveFloorPlanLayoutAsync(Guid outletId, IReadOnlyList<TableLayoutNode> nodes, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        foreach (var n in nodes)
        {
            await using var cmd = new NpgsqlCommand(
                @"INSERT INTO public.dining_tables
                  (table_id, outlet_id, table_code, floor_zone, seat_capacity, canvas_x, canvas_y, width_px, height_px, shape, target_turn_minutes)
                  VALUES (@tid, @oid, @code, @zone, @cap, @x, @y, @w, @h, @shape, @turn)
                  ON CONFLICT (table_id) DO UPDATE SET
                    floor_zone = EXCLUDED.floor_zone,
                    seat_capacity = EXCLUDED.seat_capacity,
                    canvas_x = EXCLUDED.canvas_x,
                    canvas_y = EXCLUDED.canvas_y,
                    width_px = EXCLUDED.width_px,
                    height_px = EXCLUDED.height_px,
                    shape = EXCLUDED.shape,
                    target_turn_minutes = EXCLUDED.target_turn_minutes;",
                conn, tx);
            cmd.Parameters.AddWithValue("tid", n.TableId);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("code", n.TableCode);
            cmd.Parameters.AddWithValue("zone", n.FloorZone);
            cmd.Parameters.AddWithValue("cap", n.SeatCapacity);
            cmd.Parameters.AddWithValue("x", n.CanvasX);
            cmd.Parameters.AddWithValue("y", n.CanvasY);
            cmd.Parameters.AddWithValue("w", n.WidthPx);
            cmd.Parameters.AddWithValue("h", n.HeightPx);
            cmd.Parameters.AddWithValue("shape", n.Shape);
            cmd.Parameters.AddWithValue("turn", n.TargetTurnMinutes);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<TableHeatmapStatus>> GetLiveFloorHeatmapAsync(Guid outletId, DateTimeOffset utcNow, CancellationToken ct = default)
    {
        var list = new List<TableHeatmapStatus>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT table_id, table_code, status, occupied_since_utc, target_turn_minutes FROM public.dining_tables WHERE outlet_id = @oid ORDER BY table_code;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            DateTimeOffset? occSince = r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3);
            list.Add(TableDwellHeatmapCalculator.Evaluate(r.GetGuid(0), r.GetString(1), r.GetString(2), occSince, r.GetInt32(4), utcNow));
        }
        return list;
    }

    public async Task TransferTableAsync(Guid outletId, Guid orderId, Guid fromTableId, Guid toTableId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var updOrder = new NpgsqlCommand(
            "UPDATE public.pos_orders SET table_id = @to WHERE order_id = @oid AND outlet_id = @out AND status = 'OPEN';",
            conn, tx))
        {
            updOrder.Parameters.AddWithValue("to", toTableId);
            updOrder.Parameters.AddWithValue("oid", orderId);
            updOrder.Parameters.AddWithValue("out", outletId);
            if (await updOrder.ExecuteNonQueryAsync(ct) != 1)
                throw new InvalidOperationException("Order not open for table transfer.");
        }

        await using (var vacate = new NpgsqlCommand(
            "UPDATE public.dining_tables SET status = 'VACANT', occupied_since_utc = NULL WHERE table_id = @from AND outlet_id = @out;",
            conn, tx))
        {
            vacate.Parameters.AddWithValue("from", fromTableId);
            vacate.Parameters.AddWithValue("out", outletId);
            await vacate.ExecuteNonQueryAsync(ct);
        }

        await using (var occupy = new NpgsqlCommand(
            "UPDATE public.dining_tables SET status = 'OCCUPIED', occupied_since_utc = COALESCE(occupied_since_utc, NOW()) WHERE table_id = @to AND outlet_id = @out;",
            conn, tx))
        {
            occupy.Parameters.AddWithValue("to", toTableId);
            occupy.Parameters.AddWithValue("out", outletId);
            await occupy.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task MergeOrdersAsync(
        AuthorizationSubject actor,
        Guid outletId,
        Guid primaryOrderId,
        Guid secondaryOrderId,
        CancellationToken ct = default)
    {
        var decision = RbacPolicyEngine.Evaluate(actor, outletId, Permissions.OrderTableMerge, DateTimeOffset.UtcNow);
        if (!decision.Allowed)
        {
            throw new UnauthorizedAccessException($"{decision.DenialCode}: {decision.Message}");
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var moveLines = new NpgsqlCommand(
            "UPDATE public.pos_order_lines SET order_id = @pri WHERE order_id = @sec;",
            conn, tx))
        {
            moveLines.Parameters.AddWithValue("pri", primaryOrderId);
            moveLines.Parameters.AddWithValue("sec", secondaryOrderId);
            await moveLines.ExecuteNonQueryAsync(ct);
        }

        long secSub, secTax, secGrand;
        Guid? secTable = null;
        await using (var readSec = new NpgsqlCommand(
            "SELECT subtotal_minor, tax_total_minor, grand_total_minor, table_id FROM public.pos_orders WHERE order_id = @sec AND outlet_id = @out AND status = 'OPEN';",
            conn, tx))
        {
            readSec.Parameters.AddWithValue("sec", secondaryOrderId);
            readSec.Parameters.AddWithValue("out", outletId);
            await using var r = await readSec.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("Secondary order must be OPEN to merge.");
            secSub = r.GetInt64(0);
            secTax = r.GetInt64(1);
            secGrand = r.GetInt64(2);
            secTable = r.IsDBNull(3) ? null : r.GetGuid(3);
        }

        await using (var addTotals = new NpgsqlCommand(
            @"UPDATE public.pos_orders
              SET subtotal_minor = subtotal_minor + @s, tax_total_minor = tax_total_minor + @t, grand_total_minor = grand_total_minor + @g
              WHERE order_id = @pri;",
            conn, tx))
        {
            addTotals.Parameters.AddWithValue("s", secSub);
            addTotals.Parameters.AddWithValue("t", secTax);
            addTotals.Parameters.AddWithValue("g", secGrand);
            addTotals.Parameters.AddWithValue("pri", primaryOrderId);
            await addTotals.ExecuteNonQueryAsync(ct);
        }

        await using (var closeSec = new NpgsqlCommand(
            @"UPDATE public.pos_orders
              SET status = 'MERGED', subtotal_minor = 0, tax_total_minor = 0, grand_total_minor = 0, merged_into_order_id = @pri
              WHERE order_id = @sec;",
            conn, tx))
        {
            closeSec.Parameters.AddWithValue("pri", primaryOrderId);
            closeSec.Parameters.AddWithValue("sec", secondaryOrderId);
            await closeSec.ExecuteNonQueryAsync(ct);
        }

        if (secTable.HasValue)
        {
            await using var freeTable = new NpgsqlCommand(
                "UPDATE public.dining_tables SET status = 'VACANT', occupied_since_utc = NULL WHERE table_id = @tid;",
                conn, tx);
            freeTable.Parameters.AddWithValue("tid", secTable.Value);
            await freeTable.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task SetCourseHoldStatusAsync(Guid orderId, int courseNumber, bool hold, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "UPDATE public.pos_order_lines SET course_hold_status = @st WHERE order_id = @oid AND course_number = @cn;",
            conn);
        cmd.Parameters.AddWithValue("st", hold ? "HELD" : "ACTIVE");
        cmd.Parameters.AddWithValue("oid", orderId);
        cmd.Parameters.AddWithValue("cn", courseNumber);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task UpsertPickupDisplayAsync(Guid outletId, Guid orderId, string orderNumber, string status, Guid? heroMediaId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO public.pickup_display_queue (order_id, outlet_id, order_number, status, hero_media_id, updated_at_utc)
              VALUES (@oid, @out, @num, @st, @mid, NOW())
              ON CONFLICT (order_id) DO UPDATE SET status = EXCLUDED.status, hero_media_id = EXCLUDED.hero_media_id, updated_at_utc = NOW();",
            conn);
        cmd.Parameters.AddWithValue("oid", orderId);
        cmd.Parameters.AddWithValue("out", outletId);
        cmd.Parameters.AddWithValue("num", orderNumber);
        cmd.Parameters.AddWithValue("st", status);
        cmd.Parameters.AddWithValue("mid", (object?)heroMediaId ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IssuedInvoiceRecord> SettleOrderWithSplitsAndKhataAsync(
        Guid idempotencyKey,
        Guid tenantId,
        Guid outletId,
        Guid orderId,
        Guid shiftId,
        Guid actorUserId,
        Guid actorDeviceId,
        string seriesPrefix,
        string jurisdictionPackId,
        string currencyCode,
        IReadOnlyList<TaxCalculationLineInput> taxLines,
        IReadOnlyList<SplitTenderAllocation> allocations,
        CancellationToken ct = default)
    {
        if (taxLines is null || taxLines.Count == 0)
            throw new ArgumentException("At least one tax line is required.", nameof(taxLines));
        if (allocations is null || allocations.Count == 0 || allocations.Any(a => a.AmountMinor <= 0 || string.IsNullOrWhiteSpace(a.TenderMode)))
            throw new InvalidOperationException("Split allocation must contain positive amounts and valid tender modes.");

        const int maxRetries = 20;
        for (var attempt = 0; attempt < maxRetries; attempt++)
        {
            try
            {
                await using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync(ct);
                await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

                var invoice = await SettleOrderWithSplitsAndKhataWithinTxAsync(
                    conn, tx, idempotencyKey, tenantId, outletId, orderId, shiftId, actorUserId, actorDeviceId,
                    seriesPrefix, jurisdictionPackId, currencyCode, taxLines, allocations, ct);
                await tx.CommitAsync(ct);
                return invoice;
            }
            catch (PostgresException ex) when (ex.SqlState is "40001" or "40P01" && attempt < maxRetries - 1)
            {
                await Task.Delay(RandomNumberGenerator.GetInt32(4, 28), ct);
            }
        }

        throw new InvalidOperationException("SPLIT_SETTLEMENT_RETRY_EXHAUSTED");
    }

    private async Task<IssuedInvoiceRecord> SettleOrderWithSplitsAndKhataWithinTxAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid idempotencyKey,
        Guid tenantId,
        Guid outletId,
        Guid orderId,
        Guid shiftId,
        Guid actorUserId,
        Guid actorDeviceId,
        string seriesPrefix,
        string jurisdictionPackId,
        string currencyCode,
        IReadOnlyList<TaxCalculationLineInput> taxLines,
        IReadOnlyList<SplitTenderAllocation> allocations,
        CancellationToken ct)
    {
        await using (var checkCmd = new NpgsqlCommand("SELECT response_json FROM public.idempotency_ledger WHERE idempotency_key = @k;", conn, tx))
        {
            checkCmd.Parameters.AddWithValue("k", idempotencyKey);
            if (await checkCmd.ExecuteScalarAsync(ct) is string cached)
            {
                return JsonSerializer.Deserialize<IssuedInvoiceRecord>(cached)!;
            }
        }

        var expectedGrandTotal = taxLines.Sum(l => JurisdictionTaxEngine.ComputeLine(l).LineGrossTotalMinor);
        var totalAllocated = allocations.Sum(a => a.AmountMinor);
        if (totalAllocated != expectedGrandTotal)
        {
            throw new InvalidOperationException($"SETTLEMENT_CONSERVATION_ERROR: Allocated {totalAllocated} != GrandTotal {expectedGrandTotal}.");
        }

        var invoice = await _invoiceLedger.IssueClosedInvoiceWithinTxAsync(
            conn, tx,
            new IssueInvoiceRequest(tenantId, outletId, orderId, shiftId, actorUserId, actorDeviceId, seriesPrefix, jurisdictionPackId, currencyCode, taxLines),
            ct);

        if (totalAllocated != invoice.GrandTotalMinor)
        {
            throw new InvalidOperationException($"SETTLEMENT_CONSERVATION_ERROR: Allocated {totalAllocated} != GrandTotal {invoice.GrandTotalMinor}.");
        }

        foreach (var a in allocations)
        {
            if (a.AmountMinor <= 0) throw new InvalidOperationException("Split allocation must be positive.");
            if (string.Equals(a.TenderMode, "KHATA", StringComparison.OrdinalIgnoreCase))
            {
                var khataId = a.KhataAccountId ?? throw new InvalidOperationException("Khata split requires KhataAccountId.");
                await using var kCmd = new NpgsqlCommand(
                    @"INSERT INTO public.khata_invoice_debits (debit_id, outlet_id, invoice_id, khata_account_id, amount_minor)
                      VALUES (@did, @out, @iid, @kid, @amt);",
                    conn, tx);
                kCmd.Parameters.AddWithValue("did", UuidV7.NewGuid());
                kCmd.Parameters.AddWithValue("out", outletId);
                kCmd.Parameters.AddWithValue("iid", invoice.InvoiceId);
                kCmd.Parameters.AddWithValue("kid", khataId);
                kCmd.Parameters.AddWithValue("amt", a.AmountMinor);
                await kCmd.ExecuteNonQueryAsync(ct);
            }
            else
            {
                await using var pCmd = new NpgsqlCommand(
                    @"INSERT INTO public.payments (payment_id, outlet_id, invoice_id, shift_id, tender_mode, amount_minor, gateway_reference, masked_last4)
                      VALUES (@pid, @out, @iid, @sid, @mode, @amt, @gw, @l4);",
                    conn, tx);
                pCmd.Parameters.AddWithValue("pid", UuidV7.NewGuid());
                pCmd.Parameters.AddWithValue("out", outletId);
                pCmd.Parameters.AddWithValue("iid", invoice.InvoiceId);
                pCmd.Parameters.AddWithValue("sid", shiftId);
                pCmd.Parameters.AddWithValue("mode", a.TenderMode.Trim().ToUpperInvariant());
                pCmd.Parameters.AddWithValue("amt", a.AmountMinor);
                pCmd.Parameters.AddWithValue("gw", a.GatewayRef ?? string.Empty);
                pCmd.Parameters.AddWithValue("l4", (object?)a.MaskedLast4 ?? DBNull.Value);
                await pCmd.ExecuteNonQueryAsync(ct);
            }
        }

        await using (var closeOrd = new NpgsqlCommand("UPDATE public.pos_orders SET status = 'CLOSED' WHERE order_id = @oid AND outlet_id = @out;", conn, tx))
        {
            closeOrd.Parameters.AddWithValue("oid", orderId);
            closeOrd.Parameters.AddWithValue("out", outletId);
            await closeOrd.ExecuteNonQueryAsync(ct);
        }

        await using (var idemp = new NpgsqlCommand(
            "INSERT INTO public.idempotency_ledger (idempotency_key, operation_type, resource_id, response_json) VALUES (@k, 'SETTLE_SPLIT', @rid, @json::jsonb) ON CONFLICT DO NOTHING;",
            conn, tx))
        {
            idemp.Parameters.AddWithValue("k", idempotencyKey);
            idemp.Parameters.AddWithValue("rid", invoice.InvoiceId);
            idemp.Parameters.AddWithValue("json", JsonSerializer.Serialize(invoice));
            await idemp.ExecuteNonQueryAsync(ct);
        }

        return invoice;
    }

    public async Task<IssuedCreditNoteResult> IssueAuditedCreditNoteAsync(CreditNoteIssueRequest req, CancellationToken ct = default)
    {
        var decision = RbacPolicyEngine.Evaluate(req.Actor, req.OutletId, Permissions.OrderRefundCreditNote, DateTimeOffset.UtcNow);
        if (!decision.Allowed)
        {
            throw new UnauthorizedAccessException($"{decision.DenialCode}: {decision.Message}");
        }

        if (req.RefundAmountMinor <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(req.RefundAmountMinor), "Credit note refund must be positive.");
        }

        const string seriesPrefix = "CN";
        const int maxRetries = 20;
        for (var attempt = 0; attempt < maxRetries; attempt++)
        {
            try
            {
                await using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync(ct);
                await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

                await using (var checkIdemp = new NpgsqlCommand("SELECT response_json FROM public.idempotency_ledger WHERE idempotency_key = @k;", conn, tx))
                {
                    checkIdemp.Parameters.AddWithValue("k", req.IdempotencyKey);
                    if (await checkIdemp.ExecuteScalarAsync(ct) is string cached)
                    {
                        await tx.CommitAsync(ct);
                        return JsonSerializer.Deserialize<IssuedCreditNoteResult>(cached)! with { ReplayedFromIdempotency = true };
                    }
                }

                long origGrand;
                Guid origOrderId;
                string origPack;
                string origCurr;
                await using (var invCmd = new NpgsqlCommand(
                    "SELECT grand_total_minor, order_id, jurisdiction_pack_id, currency_code FROM public.invoices WHERE invoice_id = @iid AND outlet_id = @oid FOR UPDATE;",
                    conn, tx))
                {
                    invCmd.Parameters.AddWithValue("iid", req.OriginalInvoiceId);
                    invCmd.Parameters.AddWithValue("oid", req.OutletId);
                    await using var r = await invCmd.ExecuteReaderAsync(ct);
                    if (!await r.ReadAsync(ct)) throw new InvalidOperationException("Original invoice not found.");
                    origGrand = r.GetInt64(0);
                    origOrderId = r.GetGuid(1);
                    origPack = r.GetString(2);
                    origCurr = r.GetString(3);
                }

                long existingCredited;
                await using (var sumCn = new NpgsqlCommand(
                    "SELECT COALESCE(SUM(refund_total_minor), 0)::bigint FROM public.credit_notes WHERE original_invoice_id = @iid;",
                    conn, tx))
                {
                    sumCn.Parameters.AddWithValue("iid", req.OriginalInvoiceId);
                    existingCredited = (long)(await sumCn.ExecuteScalarAsync(ct) ?? 0L);
                }

                if (existingCredited + req.RefundAmountMinor > origGrand)
                {
                    throw new InvalidOperationException($"OVER_REFUND_BLOCKED: Requested refund {req.RefundAmountMinor} exceeds remaining refundable balance {origGrand - existingCredited}.");
                }

                Guid? replacementInvoiceId = null;
                if (req.IssueReplacementInvoice && req.ReplacementLines is not null && req.ReplacementSettlement is not null)
                {
                    var repKeyBytes = SHA256.HashData(Encoding.UTF8.GetBytes($"CN_REP:{req.IdempotencyKey:N}"));
                    var repIdempKey = new Guid(repKeyBytes[..16]);
                    var repInv = await SettleOrderWithSplitsAndKhataWithinTxAsync(
                        conn, tx, repIdempKey, req.TenantId, req.OutletId, origOrderId, req.ShiftId,
                        req.Actor.UserId, req.Actor.TerminalId ?? Guid.Empty, "REP", origPack, origCurr,
                        req.ReplacementLines, req.ReplacementSettlement, ct);
                    replacementInvoiceId = repInv.InvoiceId;
                }

                await using (var initCnSeq = new NpgsqlCommand(
                    @"INSERT INTO public.credit_note_sequences (outlet_id, series_prefix, last_sequence_no)
                      VALUES (@oid, @prefix, 0) ON CONFLICT (outlet_id) DO NOTHING;",
                    conn, tx))
                {
                    initCnSeq.Parameters.AddWithValue("oid", req.OutletId);
                    initCnSeq.Parameters.AddWithValue("prefix", seriesPrefix);
                    await initCnSeq.ExecuteNonQueryAsync(ct);
                }

                long nextCnSeq;
                await using (var incCnSeq = new NpgsqlCommand(
                    @"UPDATE public.credit_note_sequences
                      SET last_sequence_no = last_sequence_no + 1
                      WHERE outlet_id = @oid
                      RETURNING last_sequence_no;",
                    conn, tx))
                {
                    incCnSeq.Parameters.AddWithValue("oid", req.OutletId);
                    nextCnSeq = (long)(await incCnSeq.ExecuteScalarAsync(ct))!;
                }

                var cnId = UuidV7.NewGuid();
                var cnNum = $"{seriesPrefix}-{nextCnSeq:D6}";
                var cnType = (existingCredited + req.RefundAmountMinor == origGrand) ? "FULL" : "PARTIAL";

                await using (var insCn = new NpgsqlCommand(
                    @"INSERT INTO public.credit_notes
                      (credit_note_id, tenant_id, outlet_id, original_invoice_id, credit_note_number, reason, refund_total_minor, credit_note_type, replacement_invoice_id, actor_user_id, override_approval_token)
                      VALUES (@id, @tid, @oid, @orig, @num, @rsn, @amt, @type, @rep, @act, @ovr);",
                    conn, tx))
                {
                    insCn.Parameters.AddWithValue("id", cnId);
                    insCn.Parameters.AddWithValue("tid", req.TenantId);
                    insCn.Parameters.AddWithValue("oid", req.OutletId);
                    insCn.Parameters.AddWithValue("orig", req.OriginalInvoiceId);
                    insCn.Parameters.AddWithValue("num", cnNum);
                    insCn.Parameters.AddWithValue("rsn", req.Reason);
                    insCn.Parameters.AddWithValue("amt", req.RefundAmountMinor);
                    insCn.Parameters.AddWithValue("type", cnType);
                    insCn.Parameters.AddWithValue("rep", (object?)replacementInvoiceId ?? DBNull.Value);
                    insCn.Parameters.AddWithValue("act", req.Actor.UserId);
                    insCn.Parameters.AddWithValue("ovr", (object?)req.Actor.OverrideTicket?.TokenId ?? DBNull.Value);
                    await insCn.ExecuteNonQueryAsync(ct);
                }

                await using (var insRef = new NpgsqlCommand(
                    @"INSERT INTO public.credit_note_refunds (refund_id, outlet_id, credit_note_id, shift_id, tender_mode, amount_minor, gateway_reference)
                      VALUES (@rid, @oid, @cid, @sid, @mode, @amt, @gw);",
                    conn, tx))
                {
                    insRef.Parameters.AddWithValue("rid", UuidV7.NewGuid());
                    insRef.Parameters.AddWithValue("oid", req.OutletId);
                    insRef.Parameters.AddWithValue("cid", cnId);
                    insRef.Parameters.AddWithValue("sid", req.ShiftId);
                    insRef.Parameters.AddWithValue("mode", req.RefundTenderMode);
                    insRef.Parameters.AddWithValue("amt", req.RefundAmountMinor);
                    insRef.Parameters.AddWithValue("gw", req.GatewayReference);
                    await insRef.ExecuteNonQueryAsync(ct);
                }

                await using (var insAudit = new NpgsqlCommand(
                    @"INSERT INTO public.audit_events (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json)
                      VALUES (@eid, @tid, @oid, @act, @dev, 'CREDIT_NOTE_ISSUED', 'CREDIT_NOTE', @rid, @det::jsonb);",
                    conn, tx))
                {
                    insAudit.Parameters.AddWithValue("eid", UuidV7.NewGuid());
                    insAudit.Parameters.AddWithValue("tid", req.TenantId);
                    insAudit.Parameters.AddWithValue("oid", req.OutletId);
                    insAudit.Parameters.AddWithValue("act", req.Actor.UserId);
                    insAudit.Parameters.AddWithValue("dev", req.Actor.TerminalId ?? Guid.Empty);
                    insAudit.Parameters.AddWithValue("rid", cnId.ToString());
                    insAudit.Parameters.AddWithValue("det", JsonSerializer.Serialize(new { req.Reason, req.RefundAmountMinor, req.RefundTenderMode, replacementInvoiceId }));
                    await insAudit.ExecuteNonQueryAsync(ct);
                }

                var result = new IssuedCreditNoteResult(cnId, cnNum, req.RefundAmountMinor, replacementInvoiceId, ReplayedFromIdempotency: false);
                await using (var idemp = new NpgsqlCommand(
                    "INSERT INTO public.idempotency_ledger (idempotency_key, operation_type, resource_id, response_json) VALUES (@k, 'CREDIT_NOTE', @rid, @json::jsonb) ON CONFLICT DO NOTHING;",
                    conn, tx))
                {
                    idemp.Parameters.AddWithValue("k", req.IdempotencyKey);
                    idemp.Parameters.AddWithValue("rid", cnId);
                    idemp.Parameters.AddWithValue("json", JsonSerializer.Serialize(result));
                    await idemp.ExecuteNonQueryAsync(ct);
                }

                await tx.CommitAsync(ct);
                return result;
            }
            catch (PostgresException ex) when (ex.SqlState is "40001" or "40P01" && attempt < maxRetries - 1)
            {
                await Task.Delay(RandomNumberGenerator.GetInt32(4, 28), ct);
            }
        }

        throw new InvalidOperationException("CREDIT_NOTE_RETRY_EXHAUSTED");
    }

    public async Task<AccountingConservationSummary> VerifyAccountingConservationAsync(Guid outletId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        async Task<long> QuerySum(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("oid", outletId);
            return (long)(await cmd.ExecuteScalarAsync(ct) ?? 0L);
        }

        var payments = await QuerySum("SELECT COALESCE(SUM(amount_minor), 0)::bigint FROM public.payments WHERE outlet_id = @oid;");
        var khataDebits = await QuerySum("SELECT COALESCE(SUM(amount_minor), 0)::bigint FROM public.khata_invoice_debits WHERE outlet_id = @oid;");
        var refunds = await QuerySum("SELECT COALESCE(SUM(amount_minor), 0)::bigint FROM public.credit_note_refunds WHERE outlet_id = @oid;");
        var grossInvoiced = await QuerySum("SELECT COALESCE(SUM(grand_total_minor), 0)::bigint FROM public.invoices WHERE outlet_id = @oid;");
        var creditNotesTotal = await QuerySum("SELECT COALESCE(SUM(refund_total_minor), 0)::bigint FROM public.credit_notes WHERE outlet_id = @oid;");

        var netInvoiced = grossInvoiced - creditNotesTotal;
        var rhs = payments + khataDebits - refunds;
        var discrepancy = rhs - netInvoiced;
        return new AccountingConservationSummary(payments, khataDebits, refunds, grossInvoiced, netInvoiced, discrepancy, discrepancy == 0);
    }
}
