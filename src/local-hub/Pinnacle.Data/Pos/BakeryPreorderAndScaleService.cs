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
using Pinnacle.Data.Inventory;
using Pinnacle.Data.Ledger;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;
using Pinnacle.Hal.Contracts;

namespace Pinnacle.Data.Pos;

public sealed record ParsedScaleBarcode(
    string Barcode,
    string Format,
    string ItemCodeOrPlu,
    string EmbeddedType,
    decimal? WeightGrams,
    long? EmbeddedPriceMinor);

public sealed record TareWeightPriceResult(
    decimal GrossWeightGrams,
    decimal TareWeightGrams,
    decimal NetWeightGrams,
    long PricePerKgMinor,
    long ComputedPriceMinor);

public sealed record BookBakeryPreorderRequest(
    Guid IdempotencyKey,
    Guid TenantId,
    Guid OutletId,
    Guid? CustomerId,
    Guid? ShiftId,
    Guid ActorUserId,
    Guid ActorDeviceId,
    DateTimeOffset PickupDatetimeUtc,
    string CustomSpecsJson,
    long EstimatedTotalMinor,
    long AdvancePaidMinor,
    string AdvanceTenderMode = "CASH",
    DateTimeOffset? OccurredAtUtc = null);

public sealed record BakeryPreorderRecord(
    Guid PreorderId,
    Guid OutletId,
    Guid? CustomerId,
    string AdvanceReceiptNumber,
    DateTimeOffset PickupDatetimeUtc,
    string CustomSpecsJson,
    long EstimatedTotalMinor,
    long AdvancePaidMinor,
    string Status,
    string AdvanceTenderMode,
    Guid? FinalOrderId,
    Guid? FinalInvoiceId,
    DateTimeOffset CreatedAtUtc,
    bool ReplayedFromIdempotency = false);

public sealed record FulfillPreorderRequest(
    Guid IdempotencyKey,
    Guid TenantId,
    Guid OutletId,
    Guid PreorderId,
    Guid ShiftId,
    Guid ActorUserId,
    Guid ActorDeviceId,
    string SeriesPrefix,
    string JurisdictionPackId,
    string CurrencyCode,
    IReadOnlyList<PayFirstOrderLineInput> FinalLines,
    IReadOnlyList<SplitTenderAllocation> BalanceTenders,
    B2bGstinDetails? B2bDetails = null,
    DateTimeOffset? OccurredAtUtc = null);

public sealed record FulfillPreorderResult(
    BakeryPreorderRecord Preorder,
    IssuedInvoiceRecord FinalInvoice,
    long AdvanceAppliedMinor,
    long BalanceCollectedMinor,
    bool ReplayedFromIdempotency);

/// <summary>
/// Deterministic GS1 EAN-13 / UPC-A embedded weight and price barcode parser.
/// </summary>
public static class ScaleBarcodeParser
{
    public static TareWeightPriceResult ComputeTarePrice(
        decimal grossWeightGrams,
        decimal tareWeightGrams,
        long pricePerKgMinor)
    {
        if (tareWeightGrams < 0m) throw new ArgumentOutOfRangeException(nameof(tareWeightGrams), "Tare weight cannot be negative.");
        if (pricePerKgMinor < 0) throw new ArgumentOutOfRangeException(nameof(pricePerKgMinor), "Price per kg cannot be negative.");

        var net = grossWeightGrams - tareWeightGrams;
        if (net <= 0m)
        {
            throw new InvalidOperationException(
                $"NET_WEIGHT_MUST_BE_POSITIVE: Gross {grossWeightGrams}g minus tare {tareWeightGrams}g must exceed 0g.");
        }

        var priceMinor = (long)Math.Round(net * pricePerKgMinor / 1000m, MidpointRounding.AwayFromZero);
        return new TareWeightPriceResult(grossWeightGrams, tareWeightGrams, net, pricePerKgMinor, priceMinor);
    }

    public static bool ValidateModulo10CheckDigit(string digits)
    {
        if (string.IsNullOrEmpty(digits) || digits.Any(c => !char.IsAsciiDigit(c))) return false;
        if (digits.Length != 12 && digits.Length != 13) return false;

        var expectedCheck = digits[^1] - '0';
        var sum = 0;
        // GS1 weight alternating from rightmost data digit *3, then *1
        for (var i = digits.Length - 2; i >= 0; i--)
        {
            var posFromRight = digits.Length - 1 - i;
            var weight = posFromRight % 2 == 1 ? 3 : 1;
            sum += (digits[i] - '0') * weight;
        }
        var calcCheck = (10 - (sum % 10)) % 10;
        return calcCheck == expectedCheck;
    }

    public static ParsedScaleBarcode Parse(
        string barcode,
        IReadOnlyDictionary<string, (string EmbeddedType, int SkuDigits, int ValueDigits)>? customPrefixRules = null)
    {
        var clean = (barcode ?? string.Empty).Trim();
        if (clean.Length is not (12 or 13) || clean.Any(c => !char.IsAsciiDigit(c)))
        {
            throw new ArgumentException("BARCODE_FORMAT_INVALID: Weight/price barcode must be 12 (UPC-A) or 13 (EAN-13) numeric digits.", nameof(barcode));
        }

        if (!ValidateModulo10CheckDigit(clean))
        {
            throw new ArgumentException("INVALID_BARCODE_CHECK_DIGIT: Barcode modulo-10 checksum failed.", nameof(barcode));
        }

        if (clean.Length == 13)
        {
            var p2 = clean[..2];
            var embeddedType = "WEIGHT_GRAMS";
            var skuLen = 5;
            var valLen = 5;

            if (customPrefixRules is not null && customPrefixRules.TryGetValue(p2, out var rule))
            {
                embeddedType = rule.EmbeddedType;
                skuLen = rule.SkuDigits;
                valLen = rule.ValueDigits;
            }
            else if (p2[0] != '2')
            {
                throw new InvalidOperationException($"UNSUPPORTED_VARIABLE_PREFIX: EAN-13 prefix '{p2}' is not a variable weight/price prefix (20-29).");
            }
            else if (int.Parse(p2, CultureInfo.InvariantCulture) >= 25)
            {
                embeddedType = "PRICE_MINOR";
            }

            if (2 + skuLen + valLen != 12)
            {
                throw new InvalidOperationException("INVALID_PREFIX_LAYOUT: Prefix + SKU + Value digits must total 12.");
            }

            var plu = clean.Substring(2, skuLen);
            var valRaw = long.Parse(clean.Substring(2 + skuLen, valLen), CultureInfo.InvariantCulture);
            return embeddedType == "WEIGHT_GRAMS"
                ? new ParsedScaleBarcode(clean, "EAN13", plu, embeddedType, valRaw, null)
                : new ParsedScaleBarcode(clean, "EAN13", plu, embeddedType, null, valRaw);
        }

        // 12-digit UPC-A variable measure (prefix '2' + 5-digit PLU + 5-digit price in minor units + check digit)
        if (clean[0] != '2')
        {
            throw new InvalidOperationException("UNSUPPORTED_VARIABLE_PREFIX: UPC-A variable measure must start with digit '2'.");
        }

        var upcPlu = clean.Substring(1, 5);
        var upcVal = long.Parse(clean.Substring(6, 5), CultureInfo.InvariantCulture);
        return new ParsedScaleBarcode(clean, "UPCA", upcPlu, "PRICE_MINOR", null, upcVal);
    }
}

/// <summary>
/// Slice 4: Bakery Pre-Orders with Deferred Advance Liability Accounting,
/// Tare-Weight Pricing &amp; Scale/Barcode Integration.
/// </summary>
public sealed class BakeryPreorderAndScaleService
{
    private readonly string _connectionString;
    private readonly InvoiceLedgerService _invoiceLedger;
    private readonly InventoryBomService _inventoryBom;
    private readonly IWeighingScale? _scale;

    public BakeryPreorderAndScaleService(
        string connectionString,
        InvoiceLedgerService invoiceLedger,
        InventoryBomService inventoryBom,
        IWeighingScale? scale = null)
    {
        _connectionString = connectionString;
        _invoiceLedger = invoiceLedger;
        _inventoryBom = inventoryBom;
        _scale = scale;
    }

    public async Task<TareWeightPriceResult> ReadScaleAndComputeTarePriceAsync(
        decimal tareWeightGrams,
        long pricePerKgMinor,
        decimal? manualGrossWeightGrams = null,
        CancellationToken ct = default)
    {
        decimal grossGrams;
        if (manualGrossWeightGrams.HasValue)
        {
            grossGrams = manualGrossWeightGrams.Value;
        }
        else if (_scale is not null)
        {
            grossGrams = await _scale.ReadWeightGramsAsync(ct);
        }
        else
        {
            throw new InvalidOperationException("WEIGHING_SCALE_UNAVAILABLE: Connect a weighing scale or provide grossWeightGrams.");
        }

        return ScaleBarcodeParser.ComputeTarePrice(grossGrams, tareWeightGrams, pricePerKgMinor);
    }

    public async Task UpsertBarcodePrefixRuleAsync(
        Guid outletId,
        string prefixDigits,
        string embeddedType,
        int skuDigits = 5,
        int valueDigits = 5,
        CancellationToken ct = default)
    {
        if (prefixDigits.Length + skuDigits + valueDigits != 12)
        {
            throw new ArgumentException("prefixDigits + skuDigits + valueDigits must total 12 for EAN-13.");
        }

        var normalizedType = embeddedType.Trim().ToUpperInvariant();
        if (normalizedType is not ("WEIGHT_GRAMS" or "PRICE_MINOR"))
        {
            throw new ArgumentException("embeddedType must be WEIGHT_GRAMS or PRICE_MINOR.", nameof(embeddedType));
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.scale_barcode_prefixes
            (prefix_id, outlet_id, prefix_digits, embedded_type, sku_digits, value_digits)
            VALUES (@id, @oid, @pfx, @et, @sd, @vd)
            ON CONFLICT (outlet_id, prefix_digits) DO UPDATE SET
                embedded_type = EXCLUDED.embedded_type,
                sku_digits = EXCLUDED.sku_digits,
                value_digits = EXCLUDED.value_digits;
            """,
            conn);
        cmd.Parameters.AddWithValue("id", UuidV7.NewGuid());
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("pfx", prefixDigits.Trim());
        cmd.Parameters.AddWithValue("et", normalizedType);
        cmd.Parameters.AddWithValue("sd", skuDigits);
        cmd.Parameters.AddWithValue("vd", valueDigits);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<ParsedScaleBarcode> ParseBarcodeForOutletAsync(
        Guid outletId,
        string barcode,
        CancellationToken ct = default)
    {
        var rules = new Dictionary<string, (string, int, int)>(StringComparer.Ordinal);
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using (var cmd = new NpgsqlCommand(
            "SELECT prefix_digits, embedded_type, sku_digits, value_digits FROM public.scale_barcode_prefixes WHERE outlet_id = @oid;",
            conn))
        {
            cmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                rules[r.GetString(0)] = (r.GetString(1), r.GetInt32(2), r.GetInt32(3));
            }
        }

        return ScaleBarcodeParser.Parse(barcode, rules);
    }

    public async Task<BakeryPreorderRecord> BookPreorderAsync(
        BookBakeryPreorderRequest req,
        CancellationToken ct = default)
    {
        if (req.EstimatedTotalMinor < 0) throw new ArgumentOutOfRangeException(nameof(req.EstimatedTotalMinor));
        if (req.AdvancePaidMinor < 0 || req.AdvancePaidMinor > req.EstimatedTotalMinor)
        {
            throw new ArgumentOutOfRangeException(nameof(req.AdvancePaidMinor), "AdvancePaidMinor must be between 0 and EstimatedTotalMinor.");
        }

        var tenderMode = string.IsNullOrWhiteSpace(req.AdvanceTenderMode)
            ? "CASH"
            : req.AdvanceTenderMode.Trim().ToUpperInvariant();
        if (req.AdvancePaidMinor > 0 && !req.ShiftId.HasValue)
        {
            throw new InvalidOperationException("OPEN_SHIFT_REQUIRED: Advance payments require an active open shift.");
        }

        var occurred = req.OccurredAtUtc ?? DateTimeOffset.UtcNow;

        const int maxRetries = 3;
        for (var attempt = 1; ; attempt++)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

            try
            {
                await using (var chkIdemp = new NpgsqlCommand(
                    "SELECT response_json FROM public.idempotency_ledger WHERE idempotency_key = @k;",
                    conn, tx))
                {
                    chkIdemp.Parameters.AddWithValue("k", req.IdempotencyKey);
                    if (await chkIdemp.ExecuteScalarAsync(ct) is string cachedJson)
                    {
                        var cached = JsonSerializer.Deserialize<BakeryPreorderRecord>(cachedJson)!;
                        return cached with { ReplayedFromIdempotency = true };
                    }
                }

                await using (var ensureSeq = new NpgsqlCommand(
                    "INSERT INTO public.advance_receipt_sequences (outlet_id, series_prefix, last_sequence_no) VALUES (@oid, 'ADV', 0) ON CONFLICT DO NOTHING;",
                    conn, tx))
                {
                    ensureSeq.Parameters.AddWithValue("oid", req.OutletId);
                    await ensureSeq.ExecuteNonQueryAsync(ct);
                }

                long advSeqNo;
                await using (var nextSeq = new NpgsqlCommand(
                    "UPDATE public.advance_receipt_sequences SET last_sequence_no = last_sequence_no + 1 WHERE outlet_id = @oid RETURNING last_sequence_no;",
                    conn, tx))
                {
                    nextSeq.Parameters.AddWithValue("oid", req.OutletId);
                    advSeqNo = Convert.ToInt64(await nextSeq.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
                }

                var advNumber = $"ADV-{advSeqNo:D6}";
                var preorderId = UuidV7.NewGuid();
                var specsJson = string.IsNullOrWhiteSpace(req.CustomSpecsJson) ? "{}" : req.CustomSpecsJson;

                await using (var insPre = new NpgsqlCommand(
                    """
                    INSERT INTO public.bakery_preorders
                    (preorder_id, outlet_id, customer_id, advance_receipt_number, pickup_datetime_utc,
                     custom_specs_json, estimated_total_minor, advance_paid_minor, status, shift_id_booked,
                     advance_tender_mode, idempotency_key, created_at_utc, updated_at_utc)
                    VALUES
                    (@pid, @oid, @cid, @num, @pk, @spec::jsonb, @est, @adv, 'BOOKED', @sid, @tm, @ik, @now, @now);
                    """,
                    conn, tx))
                {
                    insPre.Parameters.AddWithValue("pid", preorderId);
                    insPre.Parameters.AddWithValue("oid", req.OutletId);
                    insPre.Parameters.AddWithValue("cid", (object?)req.CustomerId ?? DBNull.Value);
                    insPre.Parameters.AddWithValue("num", advNumber);
                    insPre.Parameters.AddWithValue("pk", req.PickupDatetimeUtc);
                    insPre.Parameters.AddWithValue("spec", specsJson);
                    insPre.Parameters.AddWithValue("est", req.EstimatedTotalMinor);
                    insPre.Parameters.AddWithValue("adv", req.AdvancePaidMinor);
                    insPre.Parameters.AddWithValue("sid", (object?)req.ShiftId ?? DBNull.Value);
                    insPre.Parameters.AddWithValue("tm", tenderMode);
                    insPre.Parameters.AddWithValue("ik", req.IdempotencyKey);
                    insPre.Parameters.AddWithValue("now", occurred);
                    await insPre.ExecuteNonQueryAsync(ct);
                }

                if (req.AdvancePaidMinor > 0)
                {
                    await using var defCmd = new NpgsqlCommand(
                        """
                        INSERT INTO public.deferred_revenue_ledger
                        (entry_id, outlet_id, instrument_type, instrument_id, invoice_id, entry_type,
                         amount_minor, idempotency_key, occurred_at_utc, shift_id, tender_mode)
                        VALUES
                        (@eid, @oid, 'BAKERY_PREORDER', @pid, NULL, 'DEFERRED_ISSUED', @amt, @ik, @now, @sid, @tm);
                        """,
                        conn, tx);
                    defCmd.Parameters.AddWithValue("eid", UuidV7.NewGuid());
                    defCmd.Parameters.AddWithValue("oid", req.OutletId);
                    defCmd.Parameters.AddWithValue("pid", preorderId);
                    defCmd.Parameters.AddWithValue("amt", req.AdvancePaidMinor);
                    defCmd.Parameters.AddWithValue("ik", DeriveKey(req.IdempotencyKey, "DEFERRED_ISSUED"));
                    defCmd.Parameters.AddWithValue("now", occurred);
                    defCmd.Parameters.AddWithValue("sid", req.ShiftId!.Value);
                    defCmd.Parameters.AddWithValue("tm", tenderMode);
                    await defCmd.ExecuteNonQueryAsync(ct);
                }

                await InsertAuditAsync(
                    conn, tx, req.TenantId, req.OutletId, req.ActorUserId, req.ActorDeviceId,
                    "PREORDER_BOOKED", preorderId.ToString("D"),
                    new { advNumber, estimatedTotalMinor = req.EstimatedTotalMinor, advancePaidMinor = req.AdvancePaidMinor, tenderMode },
                    ct);

                var record = new BakeryPreorderRecord(
                    preorderId, req.OutletId, req.CustomerId, advNumber, req.PickupDatetimeUtc,
                    specsJson, req.EstimatedTotalMinor, req.AdvancePaidMinor, "BOOKED",
                    tenderMode, null, null, occurred, ReplayedFromIdempotency: false);

                await SaveIdempotencyAsync(conn, tx, req.IdempotencyKey, "BAKERY_PREORDER_BOOK", preorderId, record, ct);
                await tx.CommitAsync(ct);
                return record;
            }
            catch (PostgresException ex) when (ex.SqlState is "40001" or "40P01" && attempt < maxRetries)
            {
                await tx.RollbackAsync(ct);
            }
        }
    }

    public async Task<BakeryPreorderRecord> TransitionPreorderStatusAsync(
        Guid tenantId,
        Guid outletId,
        Guid preorderId,
        string nextStatus,
        Guid actorUserId,
        Guid deviceId,
        string reason = "Kitchen/Counter workflow update",
        CancellationToken ct = default)
    {
        var normalized = (nextStatus ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized is not ("IN_PREP" or "READY" or "CANCELLED"))
        {
            throw new ArgumentException("Transition target must be IN_PREP, READY, or CANCELLED.", nameof(nextStatus));
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        string currentStatus;
        await using (var sel = new NpgsqlCommand(
            "SELECT status FROM public.bakery_preorders WHERE outlet_id = @oid AND preorder_id = @pid FOR UPDATE;",
            conn, tx))
        {
            sel.Parameters.AddWithValue("oid", outletId);
            sel.Parameters.AddWithValue("pid", preorderId);
            var s = await sel.ExecuteScalarAsync(ct) as string
                ?? throw new KeyNotFoundException($"Pre-order {preorderId} not found.");
            currentStatus = s;
        }

        if (currentStatus is "FULFILLED" or "CANCELLED")
        {
            throw new InvalidOperationException($"PREORDER_TERMINAL_STATE: Cannot transition from {currentStatus} to {normalized}.");
        }

        await using (var upd = new NpgsqlCommand(
            """
            UPDATE public.bakery_preorders
            SET status = @st, updated_at_utc = NOW()
            WHERE outlet_id = @oid AND preorder_id = @pid
            RETURNING preorder_id, outlet_id, customer_id, advance_receipt_number, pickup_datetime_utc,
                      custom_specs_json::text, estimated_total_minor, advance_paid_minor, status,
                      advance_tender_mode, final_order_id, final_invoice_id, created_at_utc;
            """,
            conn, tx))
        {
            upd.Parameters.AddWithValue("st", normalized);
            upd.Parameters.AddWithValue("oid", outletId);
            upd.Parameters.AddWithValue("pid", preorderId);
            await using var r = await upd.ExecuteReaderAsync(ct);
            await r.ReadAsync(ct);
            var rec = ReadPreorderRow(r);
            await r.CloseAsync();

            await InsertAuditAsync(
                conn, tx, tenantId, outletId, actorUserId, deviceId,
                $"PREORDER_STATUS_{normalized}", preorderId.ToString("D"),
                new { previousStatus = currentStatus, nextStatus = normalized, reason },
                ct);

            await tx.CommitAsync(ct);
            return rec;
        }
    }

    public async Task<FulfillPreorderResult> FulfillAndSettlePreorderAsync(
        FulfillPreorderRequest req,
        CancellationToken ct = default)
    {
        if (req.FinalLines is null || req.FinalLines.Count == 0)
        {
            throw new ArgumentException("At least one item line is required to fulfill a pre-order.", nameof(req));
        }

        var occurred = req.OccurredAtUtc ?? DateTimeOffset.UtcNow;

        const int maxRetries = 3;
        for (var attempt = 1; ; attempt++)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

            try
            {
                await using (var chkIdemp = new NpgsqlCommand(
                    "SELECT response_json FROM public.idempotency_ledger WHERE idempotency_key = @k;",
                    conn, tx))
                {
                    chkIdemp.Parameters.AddWithValue("k", req.IdempotencyKey);
                    if (await chkIdemp.ExecuteScalarAsync(ct) is string cachedJson)
                    {
                        var cached = JsonSerializer.Deserialize<FulfillPreorderResult>(cachedJson)!;
                        return cached with { ReplayedFromIdempotency = true };
                    }
                }

                BakeryPreorderRecord existing;
                await using (var sel = new NpgsqlCommand(
                    """
                    SELECT preorder_id, outlet_id, customer_id, advance_receipt_number, pickup_datetime_utc,
                           custom_specs_json::text, estimated_total_minor, advance_paid_minor, status,
                           advance_tender_mode, final_order_id, final_invoice_id, created_at_utc
                    FROM public.bakery_preorders
                    WHERE outlet_id = @oid AND preorder_id = @pid
                    FOR UPDATE;
                    """,
                    conn, tx))
                {
                    sel.Parameters.AddWithValue("oid", req.OutletId);
                    sel.Parameters.AddWithValue("pid", req.PreorderId);
                    await using var r = await sel.ExecuteReaderAsync(ct);
                    if (!await r.ReadAsync(ct))
                    {
                        throw new KeyNotFoundException($"Pre-order {req.PreorderId} not found.");
                    }
                    existing = ReadPreorderRow(r);
                }

                if (existing.Status is not ("BOOKED" or "IN_PREP" or "READY"))
                {
                    throw new InvalidOperationException($"PREORDER_CANNOT_FULFILL: Pre-order status is '{existing.Status}'.");
                }

                var prepared = PrepareLines(req.FinalLines);
                var grandTotal = prepared.Sum(p => p.Computed.LineGrossTotalMinor);
                var subtotal = prepared.Sum(p => p.Computed.TaxableMinor);
                var taxTotal = prepared.Sum(p => p.Computed.TaxTotalMinor);

                var advanceToApply = Math.Min(existing.AdvancePaidMinor, grandTotal);
                var balanceDue = checked(grandTotal - advanceToApply);
                var balanceTendersSum = (req.BalanceTenders ?? Array.Empty<SplitTenderAllocation>()).Sum(t => t.AmountMinor);
                if (balanceTendersSum != balanceDue)
                {
                    throw new InvalidOperationException(
                        $"PREORDER_BALANCE_MISMATCH: Final invoice {grandTotal} minus advance {advanceToApply} leaves balance {balanceDue}, but balance tenders summed to {balanceTendersSum}.");
                }

                var orderId = UuidV7.NewGuid();
                var orderNumber = $"BKP-{occurred:yyyyMMdd}-{orderId.ToString("N")[..6].ToUpperInvariant()}";

                await using (var insOrd = new NpgsqlCommand(
                    """
                    INSERT INTO public.pos_orders
                    (order_id, outlet_id, order_number, table_id, channel, status, subtotal_minor, tax_total_minor, grand_total_minor)
                    VALUES (@oid, @out, @num, NULL, 'BAKERY_PREORDER', 'CLOSED', @sub, @tax, @grand);
                    """,
                    conn, tx))
                {
                    insOrd.Parameters.AddWithValue("oid", orderId);
                    insOrd.Parameters.AddWithValue("out", req.OutletId);
                    insOrd.Parameters.AddWithValue("num", orderNumber);
                    insOrd.Parameters.AddWithValue("sub", subtotal);
                    insOrd.Parameters.AddWithValue("tax", taxTotal);
                    insOrd.Parameters.AddWithValue("grand", grandTotal);
                    await insOrd.ExecuteNonQueryAsync(ct);
                }

                var auto86Ids = new List<Guid>();
                for (var idx = 0; idx < prepared.Count; idx++)
                {
                    var line = prepared[idx];
                    if (line.Input.ItemId.HasValue && line.Input.ItemId.Value != Guid.Empty)
                    {
                        var bomRes = await _inventoryBom.DeductSaleBomWithinTxAsync(
                            conn,
                            tx,
                            DeriveKey(req.IdempotencyKey, $"BOM-{idx}"),
                            req.OutletId,
                            orderId,
                            line.Input.ItemId.Value,
                            Math.Max(1, (int)Math.Ceiling(line.Input.QuantityOrWeight)),
                            "BAKERY_PREORDER",
                            occurred,
                            ct);
                        if (!bomRes.Succeeded)
                        {
                            throw new InvalidOperationException($"INSUFFICIENT_STOCK_AUTO_86: Insufficient inventory for '{line.Input.ItemName}'.");
                        }
                        auto86Ids.AddRange(bomRes.Auto86MenuItemIds);
                    }
                }

                var invoice = await _invoiceLedger.IssueClosedInvoiceWithinTxAsync(
                    conn,
                    tx,
                    new IssueInvoiceRequest(
                        req.TenantId,
                        req.OutletId,
                        orderId,
                        req.ShiftId,
                        req.ActorUserId,
                        req.ActorDeviceId,
                        req.SeriesPrefix,
                        req.JurisdictionPackId,
                        req.CurrencyCode,
                        prepared.Select(p => p.TaxInput).ToList(),
                        req.B2bDetails),
                    ct);

                // Record advance application (never re-counted as Day-2 cash!)
                if (advanceToApply > 0)
                {
                    await using var advPay = new NpgsqlCommand(
                        """
                        INSERT INTO public.payments
                        (payment_id, outlet_id, invoice_id, shift_id, tender_mode, amount_minor, gateway_reference, masked_last4)
                        VALUES (@pid, @oid, @iid, @sid, 'PREORDER_ADVANCE_APPLIED', @amt, @gw, NULL);
                        """,
                        conn, tx);
                    advPay.Parameters.AddWithValue("pid", UuidV7.NewGuid());
                    advPay.Parameters.AddWithValue("oid", req.OutletId);
                    advPay.Parameters.AddWithValue("iid", invoice.InvoiceId);
                    advPay.Parameters.AddWithValue("sid", req.ShiftId);
                    advPay.Parameters.AddWithValue("amt", advanceToApply);
                    advPay.Parameters.AddWithValue("gw", existing.AdvanceReceiptNumber);
                    await advPay.ExecuteNonQueryAsync(ct);
                }

                // Realize deferred revenue liability cleanly into revenue
                if (existing.AdvancePaidMinor > 0)
                {
                    await using var realCmd = new NpgsqlCommand(
                        """
                        INSERT INTO public.deferred_revenue_ledger
                        (entry_id, outlet_id, instrument_type, instrument_id, invoice_id, entry_type, amount_minor, idempotency_key, occurred_at_utc, shift_id, tender_mode)
                        VALUES
                        (@eid, @oid, 'BAKERY_PREORDER', @pid, @iid, 'REALIZED_REDEEMED', @amt, @ik, @now, @sid, @tm);
                        """,
                        conn, tx);
                    realCmd.Parameters.AddWithValue("eid", UuidV7.NewGuid());
                    realCmd.Parameters.AddWithValue("oid", req.OutletId);
                    realCmd.Parameters.AddWithValue("pid", req.PreorderId);
                    realCmd.Parameters.AddWithValue("iid", invoice.InvoiceId);
                    realCmd.Parameters.AddWithValue("amt", existing.AdvancePaidMinor);
                    realCmd.Parameters.AddWithValue("ik", DeriveKey(req.IdempotencyKey, "REALIZED"));
                    realCmd.Parameters.AddWithValue("now", occurred);
                    realCmd.Parameters.AddWithValue("sid", req.ShiftId);
                    realCmd.Parameters.AddWithValue("tm", existing.AdvanceTenderMode);
                    await realCmd.ExecuteNonQueryAsync(ct);
                }

                foreach (var bt in req.BalanceTenders ?? Array.Empty<SplitTenderAllocation>())
                {
                    if (bt.AmountMinor <= 0) continue;
                    await using var payCmd = new NpgsqlCommand(
                        """
                        INSERT INTO public.payments
                        (payment_id, outlet_id, invoice_id, shift_id, tender_mode, amount_minor, gateway_reference, masked_last4)
                        VALUES (@pid, @oid, @iid, @sid, @mode, @amt, @gw, @l4);
                        """,
                        conn, tx);
                    payCmd.Parameters.AddWithValue("pid", UuidV7.NewGuid());
                    payCmd.Parameters.AddWithValue("oid", req.OutletId);
                    payCmd.Parameters.AddWithValue("iid", invoice.InvoiceId);
                    payCmd.Parameters.AddWithValue("sid", req.ShiftId);
                    payCmd.Parameters.AddWithValue("mode", bt.TenderMode.Trim().ToUpperInvariant());
                    payCmd.Parameters.AddWithValue("amt", bt.AmountMinor);
                    payCmd.Parameters.AddWithValue("gw", bt.GatewayRef ?? string.Empty);
                    payCmd.Parameters.AddWithValue("l4", (object?)bt.MaskedLast4 ?? DBNull.Value);
                    await payCmd.ExecuteNonQueryAsync(ct);
                }

                BakeryPreorderRecord updatedPreorder;
                await using (var updPre = new NpgsqlCommand(
                    """
                    UPDATE public.bakery_preorders
                    SET status = 'FULFILLED',
                        final_order_id = @ordId,
                        final_invoice_id = @invId,
                        updated_at_utc = @now
                    WHERE outlet_id = @oid AND preorder_id = @pid
                    RETURNING preorder_id, outlet_id, customer_id, advance_receipt_number, pickup_datetime_utc,
                              custom_specs_json::text, estimated_total_minor, advance_paid_minor, status,
                              advance_tender_mode, final_order_id, final_invoice_id, created_at_utc;
                    """,
                    conn, tx))
                {
                    updPre.Parameters.AddWithValue("ordId", orderId);
                    updPre.Parameters.AddWithValue("invId", invoice.InvoiceId);
                    updPre.Parameters.AddWithValue("now", occurred);
                    updPre.Parameters.AddWithValue("oid", req.OutletId);
                    updPre.Parameters.AddWithValue("pid", req.PreorderId);
                    await using var ur = await updPre.ExecuteReaderAsync(ct);
                    await ur.ReadAsync(ct);
                    updatedPreorder = ReadPreorderRow(ur);
                }

                var result = new FulfillPreorderResult(updatedPreorder, invoice, advanceToApply, balanceTendersSum, false);
                await SaveIdempotencyAsync(conn, tx, req.IdempotencyKey, "BAKERY_PREORDER_FULFILL", req.PreorderId, result, ct);
                await tx.CommitAsync(ct);

                if (auto86Ids.Count > 0)
                {
                    _inventoryBom.EmitAuto86Broadcasts(req.OutletId, auto86Ids);
                }

                return result;
            }
            catch (PostgresException ex) when (ex.SqlState is "40001" or "40P01" && attempt < maxRetries)
            {
                await tx.RollbackAsync(ct);
            }
        }
    }

    public async Task<IReadOnlyList<BakeryPreorderRecord>> ListPreordersAsync(
        Guid outletId,
        string? statusFilter = null,
        CancellationToken ct = default)
    {
        var list = new List<BakeryPreorderRecord>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new NpgsqlCommand(
            """
            SELECT preorder_id, outlet_id, customer_id, advance_receipt_number, pickup_datetime_utc,
                   custom_specs_json::text, estimated_total_minor, advance_paid_minor, status,
                   advance_tender_mode, final_order_id, final_invoice_id, created_at_utc
            FROM public.bakery_preorders
            WHERE outlet_id = @oid
              AND (@st IS NULL OR status = @st)
            ORDER BY pickup_datetime_utc ASC
            LIMIT 200;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.Add(new NpgsqlParameter("st", NpgsqlTypes.NpgsqlDbType.Text)
        {
            Value = string.IsNullOrWhiteSpace(statusFilter) ? DBNull.Value : statusFilter.Trim().ToUpperInvariant()
        });

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(ReadPreorderRow(r));
        }
        return list;
    }

    private static List<(PayFirstOrderLineInput Input, TaxCalculationLineInput TaxInput, ComputedTaxLine Computed)> PrepareLines(
        IReadOnlyList<PayFirstOrderLineInput> lines)
    {
        var res = new List<(PayFirstOrderLineInput, TaxCalculationLineInput, ComputedTaxLine)>(lines.Count);
        foreach (var line in lines)
        {
            int intQty;
            long unitPrice;
            if (line.QuantityOrWeight == Math.Truncate(line.QuantityOrWeight) && line.QuantityOrWeight >= 1m && line.QuantityOrWeight <= int.MaxValue)
            {
                intQty = (int)line.QuantityOrWeight;
                unitPrice = line.UnitPriceMinor;
            }
            else
            {
                intQty = 1;
                unitPrice = (long)Math.Round(line.QuantityOrWeight * line.UnitPriceMinor, MidpointRounding.AwayFromZero);
            }

            var taxGroup = line.TaxRateBps == 0
                ? new TaxRuleGroup("ZERO", false, Array.Empty<TaxComponentRule>())
                : new TaxRuleGroup($"GST-{line.TaxRateBps}", false, [
                    new TaxComponentRule("CGST", "CGST", line.TaxRateBps / 2),
                    new TaxComponentRule("SGST", "SGST", line.TaxRateBps - (line.TaxRateBps / 2))
                ]);

            var taxInput = new TaxCalculationLineInput(
                line.ItemName,
                string.IsNullOrWhiteSpace(line.HsnSacCode) ? "1905" : line.HsnSacCode,
                intQty,
                unitPrice,
                0,
                line.IsTaxInclusive,
                taxGroup);

            res.Add((line, taxInput, JurisdictionTaxEngine.ComputeLine(taxInput)));
        }
        return res;
    }

    private static BakeryPreorderRecord ReadPreorderRow(NpgsqlDataReader r) =>
        new(
            r.GetGuid(0),
            r.GetGuid(1),
            r.IsDBNull(2) ? null : r.GetGuid(2),
            r.GetString(3),
            r.GetFieldValue<DateTimeOffset>(4),
            r.GetString(5),
            r.GetInt64(6),
            r.GetInt64(7),
            r.GetString(8),
            r.GetString(9),
            r.IsDBNull(10) ? null : r.GetGuid(10),
            r.IsDBNull(11) ? null : r.GetGuid(11),
            r.GetFieldValue<DateTimeOffset>(12));

    private static async Task InsertAuditAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx,
        Guid tenantId, Guid outletId, Guid userId, Guid deviceId,
        string action, string resourceId, object details, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.audit_events
            (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json)
            VALUES (@eid, @tid, @oid, @uid, @did, @act, 'BakeryPreorder', @rid, @det::jsonb);
            """,
            conn, tx);
        cmd.Parameters.AddWithValue("eid", UuidV7.NewGuid());
        cmd.Parameters.AddWithValue("tid", tenantId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("uid", userId);
        cmd.Parameters.AddWithValue("did", deviceId);
        cmd.Parameters.AddWithValue("act", action);
        cmd.Parameters.AddWithValue("rid", resourceId);
        cmd.Parameters.AddWithValue("det", JsonSerializer.Serialize(details));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task SaveIdempotencyAsync<T>(
        NpgsqlConnection conn, NpgsqlTransaction tx,
        Guid key, string opType, Guid resId, T payload, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO public.idempotency_ledger (idempotency_key, operation_type, resource_id, response_json) VALUES (@k, @op, @rid, @json::jsonb) ON CONFLICT DO NOTHING;",
            conn, tx);
        cmd.Parameters.AddWithValue("k", key);
        cmd.Parameters.AddWithValue("op", opType);
        cmd.Parameters.AddWithValue("rid", resId);
        cmd.Parameters.AddWithValue("json", JsonSerializer.Serialize(payload));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static Guid DeriveKey(Guid root, string suffix)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{root:N}:{suffix}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}
