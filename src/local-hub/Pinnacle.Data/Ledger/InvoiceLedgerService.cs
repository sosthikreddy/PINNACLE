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
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;

namespace Pinnacle.Data.Ledger;

public sealed record B2bGstinDetails(string Gstin, string LegalName, string? BillingAddress = null);

public sealed record IssueInvoiceRequest(
    Guid TenantId,
    Guid OutletId,
    Guid OrderId,
    Guid ShiftId,
    Guid ActorUserId,
    Guid ActorDeviceId,
    string SeriesPrefix,
    string JurisdictionPackId,
    string CurrencyCode,
    IReadOnlyList<TaxCalculationLineInput> Lines,
    B2bGstinDetails? B2bDetails = null);

public sealed record IssuedInvoiceRecord(
    Guid InvoiceId,
    long SequenceNo,
    string InvoiceNumber,
    long SubtotalMinor,
    long DiscountMinor,
    long TaxTotalMinor,
    long GrandTotalMinor,
    string PrevInvoiceHash,
    string InvoiceHash,
    DateTimeOffset IssuedAtUtc);

public sealed record HashChainVerificationResult(
    bool IsValid,
    int InvoiceCount,
    long? BrokenAtSequence,
    string? FailureReason);

/// <summary>
/// SERIALIZABLE gap-free monotonic invoice sequence and SHA-256 hash-chained fiscal ledger.
/// </summary>
public sealed class InvoiceLedgerService
{
    public static readonly string GenesisHash = new('0', 64);
    private readonly string _connectionString;
    private readonly IFiscalSigner _fiscalSigner;

    public InvoiceLedgerService(string connectionString, IFiscalSigner? fiscalSigner = null)
    {
        _connectionString = connectionString;
        _fiscalSigner = fiscalSigner ?? new SoftwareHashChainFiscalSigner();
    }

    public async Task ApplySchemaAsync(string migrationSqlPath, CancellationToken ct = default)
    {
        var sql = await File.ReadAllTextAsync(migrationSqlPath, ct);
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IssuedInvoiceRecord> IssueClosedInvoiceAsync(IssueInvoiceRequest req, CancellationToken ct = default)
    {
        var computedLines = req.Lines.Select(JurisdictionTaxEngine.ComputeLine).ToList();
        var subtotal = computedLines.Sum(l => l.TaxableMinor);
        var discount = computedLines.Sum(l => l.DiscountMinor);
        var taxTotal = computedLines.Sum(l => l.TaxTotalMinor);
        var grandTotal = computedLines.Sum(l => l.LineGrossTotalMinor);
        var taxBreakdownJson = JsonSerializer.Serialize(computedLines.SelectMany(l => l.Components)
            .GroupBy(c => c.Code)
            .Select(g => new { code = g.Key, taxMinor = g.Sum(x => x.TaxMinor) }));

        const int maxRetries = 40;
        for (var attempt = 0; attempt < maxRetries; attempt++)
        {
            try
            {
                await using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync(ct);
                await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

                await using (var initSeq = new NpgsqlCommand(
                    @"INSERT INTO public.invoice_sequences (outlet_id, series_prefix, last_sequence_no)
                      VALUES (@oid, @prefix, 0) ON CONFLICT (outlet_id) DO NOTHING;",
                    conn,
                    tx))
                {
                    initSeq.Parameters.AddWithValue("oid", req.OutletId);
                    initSeq.Parameters.AddWithValue("prefix", req.SeriesPrefix);
                    await initSeq.ExecuteNonQueryAsync(ct);
                }

                long nextSeq;
                await using (var incCmd = new NpgsqlCommand(
                    @"UPDATE public.invoice_sequences
                      SET last_sequence_no = last_sequence_no + 1
                      WHERE outlet_id = @oid
                      RETURNING last_sequence_no;",
                    conn,
                    tx))
                {
                    incCmd.Parameters.AddWithValue("oid", req.OutletId);
                    nextSeq = (long)(await incCmd.ExecuteScalarAsync(ct))!;
                }

                string prevHash = GenesisHash;
                if (nextSeq > 1)
                {
                    var hasSeriesCol = await HasSeriesPrefixColumnAsync(conn, tx, ct);
                    var prevSql = hasSeriesCol
                        ? "SELECT invoice_hash FROM public.invoices WHERE outlet_id = @oid AND series_prefix = @sp AND sequence_no = @prevSeq;"
                        : "SELECT invoice_hash FROM public.invoices WHERE outlet_id = @oid AND sequence_no = @prevSeq;";
                    await using var prevCmd = new NpgsqlCommand(prevSql, conn, tx);
                    prevCmd.Parameters.AddWithValue("oid", req.OutletId);
                    if (hasSeriesCol) prevCmd.Parameters.AddWithValue("sp", req.SeriesPrefix);
                    prevCmd.Parameters.AddWithValue("prevSeq", nextSeq - 1);
                    prevHash = (await prevCmd.ExecuteScalarAsync(ct) as string) ?? GenesisHash;
                }

                var invoiceId = UuidV7.NewGuid();
                var issuedAt = DateTimeOffset.UtcNow;
                var invoiceNumber = $"{req.SeriesPrefix}-{nextSeq:D6}";
                var canonicalPayload = BuildCanonicalPayload(
                    invoiceId,
                    req.TenantId,
                    req.OutletId,
                    nextSeq,
                    invoiceNumber,
                    req.JurisdictionPackId,
                    req.CurrencyCode,
                    subtotal,
                    discount,
                    taxTotal,
                    grandTotal,
                    issuedAt);

                var invoiceHash = ComputeInvoiceHash(prevHash, canonicalPayload);
                var fiscalResult = await _fiscalSigner.SignFiscalInvoiceAsync(
                    new FiscalSignContext(req.TenantId, req.OutletId, invoiceNumber, req.JurisdictionPackId, grandTotal, taxTotal, invoiceHash, issuedAt),
                    ct);

                var hasSeriesForIns = await HasSeriesPrefixColumnAsync(conn, tx, ct);
                var hasB2bCols = hasSeriesForIns && await HasColumnAsync(conn, tx, "invoices", "customer_b2b_gstin", ct);
                string insInvSql;
                if (hasB2bCols)
                {
                    insInvSql = @"INSERT INTO public.invoices
                        (invoice_id, tenant_id, outlet_id, sequence_no, invoice_number, series_prefix, issuing_terminal_id, order_id, shift_id, jurisdiction_pack_id, currency_code,
                         subtotal_minor, discount_minor, tax_total_minor, grand_total_minor, tax_breakdown_json, canonical_payload, prev_invoice_hash,
                         invoice_hash, fiscal_signer_name, fiscal_payload, customer_b2b_gstin, customer_b2b_legal_name, customer_b2b_address, status, issued_at_utc)
                        VALUES
                        (@id, @tid, @oid, @seq, @num, @sp, @term, @ord, @shf, @pack, @curr,
                         @sub, @disc, @tax, @grand, @tb::jsonb, @canon, @prev,
                         @hash, @fsign, @fpay, @b2bg, @b2bn, @b2ba, 'CLOSED', @issued);";
                }
                else
                {
                    insInvSql = hasSeriesForIns
                        ? @"INSERT INTO public.invoices
                            (invoice_id, tenant_id, outlet_id, sequence_no, invoice_number, series_prefix, issuing_terminal_id, order_id, shift_id, jurisdiction_pack_id, currency_code,
                             subtotal_minor, discount_minor, tax_total_minor, grand_total_minor, tax_breakdown_json, canonical_payload, prev_invoice_hash,
                             invoice_hash, fiscal_signer_name, fiscal_payload, status, issued_at_utc)
                            VALUES
                            (@id, @tid, @oid, @seq, @num, @sp, @term, @ord, @shf, @pack, @curr,
                             @sub, @disc, @tax, @grand, @tb::jsonb, @canon, @prev,
                             @hash, @fsign, @fpay, 'CLOSED', @issued);"
                        : @"INSERT INTO public.invoices
                            (invoice_id, tenant_id, outlet_id, sequence_no, invoice_number, order_id, shift_id, jurisdiction_pack_id, currency_code,
                             subtotal_minor, discount_minor, tax_total_minor, grand_total_minor, tax_breakdown_json, canonical_payload, prev_invoice_hash,
                             invoice_hash, fiscal_signer_name, fiscal_payload, status, issued_at_utc)
                            VALUES
                            (@id, @tid, @oid, @seq, @num, @ord, @shf, @pack, @curr,
                             @sub, @disc, @tax, @grand, @tb::jsonb, @canon, @prev,
                             @hash, @fsign, @fpay, 'CLOSED', @issued);";
                }

                await using (var insInv = new NpgsqlCommand(insInvSql, conn, tx))
                {
                    insInv.Parameters.AddWithValue("id", invoiceId);
                    insInv.Parameters.AddWithValue("tid", req.TenantId);
                    insInv.Parameters.AddWithValue("oid", req.OutletId);
                    insInv.Parameters.AddWithValue("seq", nextSeq);
                    insInv.Parameters.AddWithValue("num", invoiceNumber);
                    if (hasSeriesForIns)
                    {
                        insInv.Parameters.AddWithValue("sp", req.SeriesPrefix);
                        insInv.Parameters.AddWithValue("term", req.ActorDeviceId);
                    }
                    if (hasB2bCols)
                    {
                        insInv.Parameters.AddWithValue("b2bg", (object?)req.B2bDetails?.Gstin?.Trim().ToUpperInvariant() ?? DBNull.Value);
                        insInv.Parameters.AddWithValue("b2bn", (object?)req.B2bDetails?.LegalName?.Trim() ?? DBNull.Value);
                        insInv.Parameters.AddWithValue("b2ba", (object?)req.B2bDetails?.BillingAddress?.Trim() ?? DBNull.Value);
                    }
                    insInv.Parameters.AddWithValue("ord", req.OrderId);
                    insInv.Parameters.AddWithValue("shf", req.ShiftId);
                    insInv.Parameters.AddWithValue("pack", req.JurisdictionPackId);
                    insInv.Parameters.AddWithValue("curr", req.CurrencyCode);
                    insInv.Parameters.AddWithValue("sub", subtotal);
                    insInv.Parameters.AddWithValue("disc", discount);
                    insInv.Parameters.AddWithValue("tax", taxTotal);
                    insInv.Parameters.AddWithValue("grand", grandTotal);
                    insInv.Parameters.AddWithValue("tb", taxBreakdownJson);
                    insInv.Parameters.AddWithValue("canon", canonicalPayload);
                    insInv.Parameters.AddWithValue("prev", prevHash);
                    insInv.Parameters.AddWithValue("hash", invoiceHash);
                    insInv.Parameters.AddWithValue("fsign", fiscalResult.SignerName);
                    insInv.Parameters.AddWithValue("fpay", fiscalResult.FiscalPayload);
                    insInv.Parameters.AddWithValue("issued", issuedAt.UtcDateTime);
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

                await using (var insAudit = new NpgsqlCommand(
                    @"INSERT INTO public.audit_events
                      (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json)
                      VALUES (@eid, @tid, @oid, @uid, @did, 'INVOICE_ISSUED', 'Invoice', @rid, @det::jsonb);",
                    conn,
                    tx))
                {
                    insAudit.Parameters.AddWithValue("eid", UuidV7.NewGuid());
                    insAudit.Parameters.AddWithValue("tid", req.TenantId);
                    insAudit.Parameters.AddWithValue("oid", req.OutletId);
                    insAudit.Parameters.AddWithValue("uid", req.ActorUserId);
                    insAudit.Parameters.AddWithValue("did", req.ActorDeviceId);
                    insAudit.Parameters.AddWithValue("rid", invoiceNumber);
                    insAudit.Parameters.AddWithValue("det", JsonSerializer.Serialize(new { sequenceNo = nextSeq, invoiceHash }));
                    await insAudit.ExecuteNonQueryAsync(ct);
                }

                await tx.CommitAsync(ct);
                return new IssuedInvoiceRecord(invoiceId, nextSeq, invoiceNumber, subtotal, discount, taxTotal, grandTotal, prevHash, invoiceHash, issuedAt);
            }
            catch (PostgresException ex) when (ex.SqlState is "40001" or "40P01")
            {
                if (attempt == maxRetries - 1)
                {
                    throw;
                }
                await Task.Delay(RandomNumberGenerator.GetInt32(5, 35), ct);
            }
        }

        throw new InvalidOperationException("Exhausted serialization retries.");
    }

    public Task<HashChainVerificationResult> VerifyHashChainAsync(Guid outletId, CancellationToken ct = default) =>
        VerifyHashChainAsync(outletId, seriesPrefix: null, ct);

    public async Task<HashChainVerificationResult> VerifyHashChainAsync(Guid outletId, string? seriesPrefix, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        var hasSeriesCol = await HasSeriesPrefixColumnAsync(conn, tx: null, ct);
        string sql;
        if (hasSeriesCol)
        {
            var effectiveSeries = seriesPrefix;
            if (string.IsNullOrWhiteSpace(effectiveSeries))
            {
                await using var firstCmd = new NpgsqlCommand(
                    "SELECT series_prefix FROM public.invoices WHERE outlet_id = @oid ORDER BY issued_at_utc ASC LIMIT 1;",
                    conn);
                firstCmd.Parameters.AddWithValue("oid", outletId);
                effectiveSeries = (await firstCmd.ExecuteScalarAsync(ct) as string) ?? "INV";
            }
            seriesPrefix = effectiveSeries;
            sql = @"SELECT invoice_id, tenant_id, sequence_no, invoice_number, jurisdiction_pack_id, currency_code,
                           subtotal_minor, discount_minor, tax_total_minor, grand_total_minor,
                           canonical_payload, prev_invoice_hash, invoice_hash, issued_at_utc
                    FROM public.invoices
                    WHERE outlet_id = @oid AND series_prefix = @sp
                    ORDER BY sequence_no ASC;";
        }
        else
        {
            sql = @"SELECT invoice_id, tenant_id, sequence_no, invoice_number, jurisdiction_pack_id, currency_code,
                           subtotal_minor, discount_minor, tax_total_minor, grand_total_minor,
                           canonical_payload, prev_invoice_hash, invoice_hash, issued_at_utc
                    FROM public.invoices
                    WHERE outlet_id = @oid
                    ORDER BY sequence_no ASC;";
        }

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        if (hasSeriesCol && seriesPrefix is not null) cmd.Parameters.AddWithValue("sp", seriesPrefix);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        long expectedSeq = 1;
        var expectedPrev = GenesisHash;
        var count = 0;

        while (await reader.ReadAsync(ct))
        {
            count++;
            var id = reader.GetGuid(0);
            var tid = reader.GetGuid(1);
            var seq = reader.GetInt64(2);
            var invNum = reader.GetString(3);
            var pack = reader.GetString(4);
            var curr = reader.GetString(5);
            var sub = reader.GetInt64(6);
            var disc = reader.GetInt64(7);
            var tax = reader.GetInt64(8);
            var grand = reader.GetInt64(9);
            var canon = reader.GetString(10);
            var prev = reader.GetString(11);
            var hash = reader.GetString(12);
            var issuedAt = new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(13), DateTimeKind.Utc));

            if (seq != expectedSeq)
            {
                return new HashChainVerificationResult(false, count, expectedSeq, $"SEQUENCE_GAP_DETECTED: expected {expectedSeq}, found {seq}");
            }

            if (!string.Equals(prev, expectedPrev, StringComparison.Ordinal))
            {
                return new HashChainVerificationResult(false, count, seq, "PREV_HASH_LINK_BROKEN");
            }

            var recomputedPayload = BuildCanonicalPayload(id, tid, outletId, seq, invNum, pack, curr, sub, disc, tax, grand, issuedAt);
            if (!string.Equals(canon, recomputedPayload, StringComparison.Ordinal))
            {
                return new HashChainVerificationResult(false, count, seq, "CANONICAL_PAYLOAD_TAMPERED");
            }

            var recomputedHash = ComputeInvoiceHash(prev, recomputedPayload);
            if (!string.Equals(hash, recomputedHash, StringComparison.Ordinal))
            {
                return new HashChainVerificationResult(false, count, seq, "HASH_CHAIN_MISMATCH");
            }

            expectedPrev = hash;
            expectedSeq++;
        }

        return new HashChainVerificationResult(true, count, null, null);
    }

    public async Task<IReadOnlyDictionary<string, HashChainVerificationResult>> VerifyAllSeriesHashChainsAsync(Guid outletId, CancellationToken ct = default)
    {
        var results = new Dictionary<string, HashChainVerificationResult>(StringComparer.Ordinal);
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        var hasSeriesCol = await HasSeriesPrefixColumnAsync(conn, tx: null, ct);
        if (!hasSeriesCol)
        {
            results["DEFAULT"] = await VerifyHashChainAsync(outletId, ct);
            return results;
        }

        var series = new List<string>();
        await using (var sCmd = new NpgsqlCommand(
            "SELECT DISTINCT series_prefix FROM public.invoices WHERE outlet_id = @oid ORDER BY series_prefix ASC;",
            conn))
        {
            sCmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await sCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) series.Add(r.GetString(0));
        }

        foreach (var sp in series)
        {
            results[sp] = await VerifyHashChainAsync(outletId, sp, ct);
        }
        return results;
    }

    private static Task<bool> HasSeriesPrefixColumnAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct) =>
        HasColumnAsync(conn, tx, "invoices", "series_prefix", ct);

    private static async Task<bool> HasColumnAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string tableName, string columnName, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public' AND table_name = @tbl AND column_name = @col);",
            conn,
            tx);
        cmd.Parameters.AddWithValue("tbl", tableName);
        cmd.Parameters.AddWithValue("col", columnName);
        return Convert.ToBoolean(await cmd.ExecuteScalarAsync(ct));
    }

    public static string BuildCanonicalPayload(
        Guid invoiceId,
        Guid tenantId,
        Guid outletId,
        long sequenceNo,
        string invoiceNumber,
        string jurisdictionPackId,
        string currencyCode,
        long subtotalMinor,
        long discountMinor,
        long taxTotalMinor,
        long grandTotalMinor,
        DateTimeOffset issuedAtUtc)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{invoiceId:D}|{tenantId:D}|{outletId:D}|{sequenceNo}|{invoiceNumber}|{jurisdictionPackId}|{currencyCode}|{subtotalMinor}|{discountMinor}|{taxTotalMinor}|{grandTotalMinor}|{issuedAtUtc.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.fffZ}");
    }

    public static string ComputeInvoiceHash(string prevInvoiceHash, string canonicalPayload)
    {
        var raw = Encoding.UTF8.GetBytes($"{prevInvoiceHash}||{canonicalPayload}");
        return Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
    }
}
