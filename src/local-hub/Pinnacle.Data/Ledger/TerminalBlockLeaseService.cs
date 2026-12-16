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
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;

namespace Pinnacle.Data.Ledger;

public sealed record TerminalInvoiceBlock(
    Guid BlockId,
    Guid OutletId,
    Guid TerminalId,
    string TerminalCode,
    string SeriesPrefix,
    long RangeStart,
    long RangeEnd,
    long NextSequenceNo,
    string Status,
    DateTimeOffset LeasedAtUtc,
    DateTimeOffset ExpiresAtUtc);

public sealed record OfflineTerminalInvoiceInput(
    Guid IdempotencyKey,
    Guid TenantId,
    Guid OutletId,
    Guid TerminalId,
    Guid BlockId,
    long SequenceNo,
    Guid OrderId,
    Guid ShiftId,
    Guid ActorUserId,
    string JurisdictionPackId,
    string CurrencyCode,
    long DiscountMinor,
    DateTimeOffset IssuedAtUtc,
    IReadOnlyList<TaxCalculationLineInput> Lines);

/// <summary>
/// Manages per-terminal offline invoice number block reservations for zero-internet LAN split-brain billing.
/// Every leased terminal maintains an independent, contiguous, SHA-256 hash-chained sub-series without gaps.
/// </summary>
public sealed class TerminalBlockLeaseService
{
    private readonly string _connectionString;
    private readonly IFiscalSigner _fiscalSigner;

    public TerminalBlockLeaseService(string connectionString, IFiscalSigner? fiscalSigner = null)
    {
        _connectionString = connectionString;
        _fiscalSigner = fiscalSigner ?? new SoftwareHashChainFiscalSigner();
    }

    public async Task<TerminalInvoiceBlock> LeaseOrResumeOfflineBlockAsync(
        Guid outletId,
        Guid terminalId,
        string terminalCode,
        Guid actorUserId,
        int blockSize = 50,
        TimeSpan? ttl = null,
        CancellationToken ct = default)
    {
        if (blockSize is < 5 or > 5000)
            throw new ArgumentOutOfRangeException(nameof(blockSize), "Block size must be between 5 and 5000.");

        var normalizedCode = NormalizeTerminalCode(terminalCode);
        var seriesPrefix = $"INV-{normalizedCode}";
        var nowUtc = DateTimeOffset.UtcNow;
        var expiresAt = nowUtc.Add(ttl ?? TimeSpan.FromDays(7));

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var selExisting = new NpgsqlCommand(
            @"SELECT block_id, range_start, range_end, next_sequence_no, status, leased_at_utc, expires_at_utc
              FROM public.terminal_invoice_blocks
              WHERE outlet_id = @oid AND terminal_id = @tid AND series_prefix = @sp
                AND status = 'ACTIVE' AND next_sequence_no <= range_end AND expires_at_utc > @now
              ORDER BY leased_at_utc DESC
              LIMIT 1
              FOR UPDATE;",
            conn,
            tx))
        {
            selExisting.Parameters.AddWithValue("oid", outletId);
            selExisting.Parameters.AddWithValue("tid", terminalId);
            selExisting.Parameters.AddWithValue("sp", seriesPrefix);
            selExisting.Parameters.AddWithValue("now", nowUtc.UtcDateTime);
            await using var r = await selExisting.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                var active = new TerminalInvoiceBlock(
                    r.GetGuid(0),
                    outletId,
                    terminalId,
                    normalizedCode,
                    seriesPrefix,
                    r.GetInt64(1),
                    r.GetInt64(2),
                    r.GetInt64(3),
                    r.GetString(4),
                    r.GetFieldValue<DateTimeOffset>(5),
                    r.GetFieldValue<DateTimeOffset>(6));
                await r.CloseAsync();
                await tx.CommitAsync(ct);
                return active;
            }
        }

        // Reclaim any stale expired ACTIVE block for this terminal before leasing the next contiguous range
        await using (var reclaimOld = new NpgsqlCommand(
            @"UPDATE public.terminal_invoice_blocks
              SET status = 'RECLAIMED'
              WHERE outlet_id = @oid AND terminal_id = @tid AND series_prefix = @sp AND status = 'ACTIVE';",
            conn,
            tx))
        {
            reclaimOld.Parameters.AddWithValue("oid", outletId);
            reclaimOld.Parameters.AddWithValue("tid", terminalId);
            reclaimOld.Parameters.AddWithValue("sp", seriesPrefix);
            await reclaimOld.ExecuteNonQueryAsync(ct);
        }

        // Next contiguous sequence picks up right after the highest actually issued sequence for this terminal series (gap-free!)
        long maxIssuedSeq;
        await using (var maxCmd = new NpgsqlCommand(
            "SELECT COALESCE(MAX(sequence_no), 0)::bigint FROM public.invoices WHERE outlet_id = @oid AND series_prefix = @sp;",
            conn,
            tx))
        {
            maxCmd.Parameters.AddWithValue("oid", outletId);
            maxCmd.Parameters.AddWithValue("sp", seriesPrefix);
            maxIssuedSeq = (long)(await maxCmd.ExecuteScalarAsync(ct) ?? 0L);
        }

        var rangeStart = maxIssuedSeq + 1;
        var rangeEnd = rangeStart + blockSize - 1;
        var blockId = UuidV7.NewGuid();

        await using (var insBlock = new NpgsqlCommand(
            @"INSERT INTO public.terminal_invoice_blocks
              (block_id, outlet_id, terminal_id, terminal_code, series_prefix, range_start, range_end, next_sequence_no, status, leased_at_utc, expires_at_utc)
              VALUES (@bid, @oid, @tid, @code, @sp, @rs, @re, @rs, 'ACTIVE', @now, @exp);",
            conn,
            tx))
        {
            insBlock.Parameters.AddWithValue("bid", blockId);
            insBlock.Parameters.AddWithValue("oid", outletId);
            insBlock.Parameters.AddWithValue("tid", terminalId);
            insBlock.Parameters.AddWithValue("code", normalizedCode);
            insBlock.Parameters.AddWithValue("sp", seriesPrefix);
            insBlock.Parameters.AddWithValue("rs", rangeStart);
            insBlock.Parameters.AddWithValue("re", rangeEnd);
            insBlock.Parameters.AddWithValue("now", nowUtc.UtcDateTime);
            insBlock.Parameters.AddWithValue("exp", expiresAt.UtcDateTime);
            await insBlock.ExecuteNonQueryAsync(ct);
        }

        await using (var insAud = new NpgsqlCommand(
            @"INSERT INTO public.audit_events
              (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json)
              VALUES (@eid, @tid, @oid, @uid, @did, 'TERMINAL_BLOCK_LEASED', 'TerminalInvoiceBlock', @rid, @det::jsonb);",
            conn,
            tx))
        {
            insAud.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            insAud.Parameters.AddWithValue("tid", outletId);
            insAud.Parameters.AddWithValue("oid", outletId);
            insAud.Parameters.AddWithValue("uid", actorUserId);
            insAud.Parameters.AddWithValue("did", terminalId);
            insAud.Parameters.AddWithValue("rid", $"{seriesPrefix}:{rangeStart}-{rangeEnd}");
            insAud.Parameters.AddWithValue("det", JsonSerializer.Serialize(new { blockId, seriesPrefix, rangeStart, rangeEnd, blockSize }));
            await insAud.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new TerminalInvoiceBlock(blockId, outletId, terminalId, normalizedCode, seriesPrefix, rangeStart, rangeEnd, rangeStart, "ACTIVE", nowUtc, expiresAt);
    }

    public async Task<IssuedInvoiceRecord> SyncOrIssueFromTerminalBlockAsync(
        OfflineTerminalInvoiceInput req,
        CancellationToken ct = default)
    {
        if (req.Lines is null || req.Lines.Count == 0)
            throw new ArgumentException("Invoice requires at least one line.", nameof(req));

        var computedLines = req.Lines.Select(JurisdictionTaxEngine.ComputeLine).ToList();
        var subtotal = computedLines.Sum(l => l.TaxableMinor);
        var taxTotal = computedLines.Sum(l => l.TaxTotalMinor);
        var grossBeforeDisc = computedLines.Sum(l => l.LineGrossTotalMinor);
        var grandTotal = Math.Max(0, grossBeforeDisc - req.DiscountMinor);

        var breakdown = computedLines
            .SelectMany(l => l.Components)
            .GroupBy(c => c.Code)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.TaxMinor));
        var taxBreakdownJson = JsonSerializer.Serialize(breakdown);

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        string seriesPrefix;
        long rangeStart, rangeEnd, expectedSeq;
        await using (var blkCmd = new NpgsqlCommand(
            @"SELECT series_prefix, range_start, range_end, next_sequence_no, status
              FROM public.terminal_invoice_blocks
              WHERE block_id = @bid AND outlet_id = @oid AND terminal_id = @tid
              FOR UPDATE;",
            conn,
            tx))
        {
            blkCmd.Parameters.AddWithValue("bid", req.BlockId);
            blkCmd.Parameters.AddWithValue("oid", req.OutletId);
            blkCmd.Parameters.AddWithValue("tid", req.TerminalId);
            await using var r = await blkCmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                throw new InvalidOperationException("TERMINAL_BLOCK_NOT_FOUND: Requested offline block does not belong to terminal.");
            seriesPrefix = r.GetString(0);
            rangeStart = r.GetInt64(1);
            rangeEnd = r.GetInt64(2);
            expectedSeq = r.GetInt64(3);
            var st = r.GetString(4);
            if (st == "EXHAUSTED")
                throw new InvalidOperationException("TERMINAL_BLOCK_EXHAUSTED: Terminal offline invoice block is exhausted.");
        }

        // Idempotent replay check via deterministic invoice number
        var invoiceNumber = $"{seriesPrefix}-{req.SequenceNo:D6}";
        await using (var dupCmd = new NpgsqlCommand(
            @"SELECT invoice_id, sequence_no, invoice_number, subtotal_minor, discount_minor, tax_total_minor, grand_total_minor,
                     prev_invoice_hash, invoice_hash, issued_at_utc
              FROM public.invoices
              WHERE outlet_id = @oid AND invoice_number = @num;",
            conn,
            tx))
        {
            dupCmd.Parameters.AddWithValue("oid", req.OutletId);
            dupCmd.Parameters.AddWithValue("num", invoiceNumber);
            await using var dr = await dupCmd.ExecuteReaderAsync(ct);
            if (await dr.ReadAsync(ct))
            {
                var existing = new IssuedInvoiceRecord(
                    dr.GetGuid(0), dr.GetInt64(1), dr.GetString(2), dr.GetInt64(3), dr.GetInt64(4),
                    dr.GetInt64(5), dr.GetInt64(6), dr.GetString(7), dr.GetString(8), dr.GetFieldValue<DateTimeOffset>(9));
                await dr.CloseAsync();
                await tx.CommitAsync(ct);
                return existing;
            }
        }

        if (req.SequenceNo < rangeStart || req.SequenceNo > rangeEnd || req.SequenceNo != expectedSeq)
        {
            throw new InvalidOperationException(
                $"TERMINAL_SEQUENCE_OUT_OF_ORDER: Expected sequence {expectedSeq} within [{rangeStart}..{rangeEnd}], received {req.SequenceNo}.");
        }

        var prevHash = "0000000000000000000000000000000000000000000000000000000000000000";
        if (req.SequenceNo > 1)
        {
            await using var prevCmd = new NpgsqlCommand(
                "SELECT invoice_hash FROM public.invoices WHERE outlet_id = @oid AND series_prefix = @sp AND sequence_no = @prevSeq;",
                conn,
                tx);
            prevCmd.Parameters.AddWithValue("oid", req.OutletId);
            prevCmd.Parameters.AddWithValue("sp", seriesPrefix);
            prevCmd.Parameters.AddWithValue("prevSeq", req.SequenceNo - 1);
            prevHash = (await prevCmd.ExecuteScalarAsync(ct) as string)
                ?? throw new InvalidOperationException($"PREV_CHAIN_MISSING: Sequence {req.SequenceNo - 1} in series '{seriesPrefix}' missing.");
        }

        var invoiceId = UuidV7.NewGuid();
        var canonical = InvoiceLedgerService.BuildCanonicalPayload(
            invoiceId, req.TenantId, req.OutletId, req.SequenceNo, invoiceNumber,
            req.JurisdictionPackId, req.CurrencyCode, subtotal, req.DiscountMinor, taxTotal, grandTotal, req.IssuedAtUtc);
        var invoiceHash = InvoiceLedgerService.ComputeInvoiceHash(prevHash, canonical);
        var fiscal = await _fiscalSigner.SignFiscalInvoiceAsync(
            new FiscalSignContext(req.TenantId, req.OutletId, invoiceNumber, req.JurisdictionPackId, grandTotal, taxTotal, invoiceHash, req.IssuedAtUtc),
            ct);

        await using (var insInv = new NpgsqlCommand(
            @"INSERT INTO public.invoices
              (invoice_id, tenant_id, outlet_id, sequence_no, invoice_number, series_prefix, issuing_terminal_id, sync_origin,
               order_id, shift_id, jurisdiction_pack_id, currency_code,
               subtotal_minor, discount_minor, tax_total_minor, grand_total_minor, tax_breakdown_json, canonical_payload,
               prev_invoice_hash, invoice_hash, fiscal_signer_name, fiscal_payload, status, issued_at_utc)
              VALUES
              (@id, @tid, @oid, @seq, @num, @sp, @term, 'TERMINAL_OFFLINE_BLOCK',
               @ord, @shf, @pack, @curr,
               @sub, @disc, @tax, @grand, @tb::jsonb, @canon,
               @prev, @hash, @fsign, @fpay, 'CLOSED', @issued);",
            conn,
            tx))
        {
            insInv.Parameters.AddWithValue("id", invoiceId);
            insInv.Parameters.AddWithValue("tid", req.TenantId);
            insInv.Parameters.AddWithValue("oid", req.OutletId);
            insInv.Parameters.AddWithValue("seq", req.SequenceNo);
            insInv.Parameters.AddWithValue("num", invoiceNumber);
            insInv.Parameters.AddWithValue("sp", seriesPrefix);
            insInv.Parameters.AddWithValue("term", req.TerminalId);
            insInv.Parameters.AddWithValue("ord", req.OrderId);
            insInv.Parameters.AddWithValue("shf", req.ShiftId);
            insInv.Parameters.AddWithValue("pack", req.JurisdictionPackId);
            insInv.Parameters.AddWithValue("curr", req.CurrencyCode);
            insInv.Parameters.AddWithValue("sub", subtotal);
            insInv.Parameters.AddWithValue("disc", req.DiscountMinor);
            insInv.Parameters.AddWithValue("tax", taxTotal);
            insInv.Parameters.AddWithValue("grand", grandTotal);
            insInv.Parameters.AddWithValue("tb", taxBreakdownJson);
            insInv.Parameters.AddWithValue("canon", canonical);
            insInv.Parameters.AddWithValue("prev", prevHash);
            insInv.Parameters.AddWithValue("hash", invoiceHash);
            insInv.Parameters.AddWithValue("fsign", fiscal.SignerName);
            insInv.Parameters.AddWithValue("fpay", fiscal.FiscalPayload);
            insInv.Parameters.AddWithValue("issued", req.IssuedAtUtc.UtcDateTime);
            await insInv.ExecuteNonQueryAsync(ct);
        }

        foreach (var line in computedLines)
        {
            await using var insLine = new NpgsqlCommand(
                @"INSERT INTO public.invoice_lines
                  (line_id, invoice_id, item_name, hsn_sac_code, quantity, unit_price_minor, taxable_minor, tax_total_minor, line_gross_total_minor)
                  VALUES (@lid, @iid, @name, @hsn, @qty, @up, @txb, @tx, @grs);",
                conn,
                tx);
            insLine.Parameters.AddWithValue("lid", UuidV7.NewGuid());
            insLine.Parameters.AddWithValue("iid", invoiceId);
            insLine.Parameters.AddWithValue("name", line.ItemName);
            insLine.Parameters.AddWithValue("hsn", line.HsnSacCode);
            insLine.Parameters.AddWithValue("qty", line.Quantity);
            insLine.Parameters.AddWithValue("up", line.UnitPriceMinor);
            insLine.Parameters.AddWithValue("txb", line.TaxableMinor);
            insLine.Parameters.AddWithValue("tx", line.TaxTotalMinor);
            insLine.Parameters.AddWithValue("grs", line.LineGrossTotalMinor);
            await insLine.ExecuteNonQueryAsync(ct);
        }

        var nextSeq = req.SequenceNo + 1;
        var nextStatus = req.SequenceNo >= rangeEnd ? "EXHAUSTED" : "ACTIVE";
        await using (var advBlk = new NpgsqlCommand(
            "UPDATE public.terminal_invoice_blocks SET next_sequence_no = @nxt, status = @st WHERE block_id = @bid;",
            conn,
            tx))
        {
            advBlk.Parameters.AddWithValue("nxt", nextSeq);
            advBlk.Parameters.AddWithValue("st", nextStatus);
            advBlk.Parameters.AddWithValue("bid", req.BlockId);
            await advBlk.ExecuteNonQueryAsync(ct);
        }

        await using (var insAudit = new NpgsqlCommand(
            @"INSERT INTO public.audit_events
              (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json)
              VALUES (@eid, @tid, @oid, @uid, @did, 'TERMINAL_OFFLINE_INVOICE_SYNCED', 'Invoice', @rid, @det::jsonb);",
            conn,
            tx))
        {
            insAudit.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            insAudit.Parameters.AddWithValue("tid", req.TenantId);
            insAudit.Parameters.AddWithValue("oid", req.OutletId);
            insAudit.Parameters.AddWithValue("uid", req.ActorUserId);
            insAudit.Parameters.AddWithValue("did", req.TerminalId);
            insAudit.Parameters.AddWithValue("rid", invoiceNumber);
            insAudit.Parameters.AddWithValue("det", JsonSerializer.Serialize(new { req.BlockId, seriesPrefix, req.SequenceNo, invoiceHash }));
            await insAudit.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new IssuedInvoiceRecord(invoiceId, req.SequenceNo, invoiceNumber, subtotal, req.DiscountMinor, taxTotal, grandTotal, prevHash, invoiceHash, req.IssuedAtUtc);
    }

    private static string NormalizeTerminalCode(string code)
    {
        var cleaned = new string((code ?? string.Empty).Trim().ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned.Length > 8)
            throw new ArgumentException("Terminal code must be 1..8 alphanumeric characters (e.g. T02).", nameof(code));
        return cleaned;
    }
}
