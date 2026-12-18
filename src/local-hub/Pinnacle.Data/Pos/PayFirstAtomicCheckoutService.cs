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
using Pinnacle.Domain.Pos;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;

namespace Pinnacle.Data.Pos;

public sealed record PayFirstOrderLineInput(
    Guid? ItemId,
    string ItemName,
    decimal QuantityOrWeight,
    long UnitPriceMinor,
    int TaxRateBps = 500,
    string HsnSacCode = "996331",
    string KitchenStation = "Main Kitchen",
    bool IsTaxInclusive = false);

public sealed record PayFirstCheckoutRequest(
    Guid IdempotencyKey,
    Guid TenantId,
    Guid OutletId,
    Guid ShiftId,
    Guid ActorUserId,
    Guid ActorDeviceId,
    string Channel,
    string SeriesPrefix,
    string JurisdictionPackId,
    string CurrencyCode,
    StoreProfileConfigSpec StoreConfig,
    IReadOnlyList<PayFirstOrderLineInput> Lines,
    IReadOnlyList<SplitTenderAllocation> Tenders,
    int OrderDiscountBps = 0,
    string? TableOrLabel = null,
    B2bGstinDetails? B2bDetails = null,
    DateTimeOffset? BusinessTimestampUtc = null);

public sealed record PayFirstCheckoutResult(
    Guid OrderId,
    string OrderNumber,
    IssuedInvoiceRecord Invoice,
    int? TokenNumber,
    string? TokenDisplayNumber,
    IReadOnlyList<FiredKotTicket> FiredKots,
    IReadOnlyList<Guid> Auto86MenuItemIds,
    bool ReplayedFromIdempotency);

public sealed record TokenQueueItem(
    Guid TokenId,
    Guid OutletId,
    Guid OrderId,
    Guid InvoiceId,
    DateOnly BusinessDate,
    int TokenNumber,
    string TokenDisplayNumber,
    string Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ReadyAtUtc,
    DateTimeOffset? CollectedAtUtc,
    string? InvoiceNumber = null,
    long? GrandTotalMinor = null);

/// <summary>
/// Atomic Pay-First Checkout Service:
/// Executes Order Creation, FEFO BOM Stock Deduction, Immutable Tax Invoice Issuance,
/// Split Payment Recording, Daily Resetting Token Allocation, and Conditional Auto-KOT
/// inside a single Serializable transaction guarded by idempotency_ledger.
/// </summary>
public sealed class PayFirstAtomicCheckoutService
{
    private readonly string _connectionString;
    private readonly InvoiceLedgerService _invoiceLedger;
    private readonly InventoryBomService _inventoryBom;

    public event Action<TokenQueueItem>? TokenQueueUpdated;

    public PayFirstAtomicCheckoutService(
        string connectionString,
        InvoiceLedgerService invoiceLedger,
        InventoryBomService inventoryBom)
    {
        _connectionString = connectionString;
        _invoiceLedger = invoiceLedger;
        _inventoryBom = inventoryBom;
    }

    public async Task<PayFirstCheckoutResult> ExecuteAtomicCheckoutAsync(
        PayFirstCheckoutRequest req,
        CancellationToken ct = default)
    {
        ValidateCheckoutRequest(req);

        var preparedLines = PrepareTaxLines(req.Lines, req.OrderDiscountBps);
        var expectedGrandTotalMinor = preparedLines.Sum(x => x.Computed.LineGrossTotalMinor);
        var tendersSumMinor = req.Tenders.Sum(t => t.AmountMinor);
        if (tendersSumMinor != expectedGrandTotalMinor)
        {
            throw new InvalidOperationException(
                $"TENDER_MISMATCH: Invoice total is {expectedGrandTotalMinor} minor units, but split tenders summed to {tendersSumMinor}.");
        }

        const int maxRetries = 25;
        for (var attempt = 1; ; attempt++)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

            try
            {
                await using (var checkIdemp = new NpgsqlCommand(
                    "SELECT response_json FROM public.idempotency_ledger WHERE idempotency_key = @k;",
                    conn,
                    tx))
                {
                    checkIdemp.Parameters.AddWithValue("k", req.IdempotencyKey);
                    if (await checkIdemp.ExecuteScalarAsync(ct) is string cachedJson)
                    {
                        var cached = JsonSerializer.Deserialize<PayFirstCheckoutResult>(cachedJson)!;
                        await tx.CommitAsync(ct);
                        return cached with { ReplayedFromIdempotency = true };
                    }
                }

                await EnsureOpenShiftAsync(conn, tx, req.OutletId, req.ShiftId, ct);

                var effectiveUtc = req.BusinessTimestampUtc ?? DateTimeOffset.UtcNow;
                var businessDate = await ResolveBusinessDateInTxAsync(conn, tx, req.OutletId, effectiveUtc, ct);

                var orderId = UuidV7.NewGuid();
                var orderNumber = $"PF-{effectiveUtc:yyyyMMdd}-{orderId.ToString("N")[..6].ToUpperInvariant()}";

                var totalSubtotalMinor = preparedLines.Sum(x => x.Computed.TaxableMinor);
                var totalTaxMinor = preparedLines.Sum(x => x.Computed.TaxTotalMinor);

                await using (var ordCmd = new NpgsqlCommand(
                    """
                    INSERT INTO public.pos_orders
                    (order_id, outlet_id, order_number, table_id, channel, status, subtotal_minor, tax_total_minor, grand_total_minor)
                    VALUES (@oid, @out, @num, NULL, @ch, 'CLOSED', @sub, @tax, @grand);
                    """,
                    conn,
                    tx))
                {
                    ordCmd.Parameters.AddWithValue("oid", orderId);
                    ordCmd.Parameters.AddWithValue("out", req.OutletId);
                    ordCmd.Parameters.AddWithValue("num", orderNumber);
                    ordCmd.Parameters.AddWithValue("ch", req.Channel);
                    ordCmd.Parameters.AddWithValue("sub", totalSubtotalMinor);
                    ordCmd.Parameters.AddWithValue("tax", totalTaxMinor);
                    ordCmd.Parameters.AddWithValue("grand", expectedGrandTotalMinor);
                    await ordCmd.ExecuteNonQueryAsync(ct);
                }

                var auto86MenuItemIds = new List<Guid>();
                var resolvedLines = new List<(Guid ItemId, string ItemName, int IntQty, decimal OriginalQty, string Station)>(preparedLines.Count);
                var shouldFireKot = ShouldAutoFireKot(req.StoreConfig.KotTrigger);

                for (var idx = 0; idx < preparedLines.Count; idx++)
                {
                    var line = preparedLines[idx];
                    var resolved = await ResolveOrCreateMenuItemInTxAsync(conn, tx, req.OutletId, line.Input, ct);

                    var orderLineId = UuidV7.NewGuid();
                    await using (var lineCmd = new NpgsqlCommand(
                        """
                        INSERT INTO public.pos_order_lines
                        (order_line_id, order_id, item_id, item_name_snapshot, quantity, unit_price_minor, tax_rate_bps, hsn_sac_code, modifier_snapshot_json, kitchen_station_id, kot_fired)
                        VALUES (@lid, @oid, @iid, @name, @qty, @price, @bps, @hsn, @meta::jsonb, @st, @kf);
                        """,
                        conn,
                        tx))
                    {
                        var metaJson = JsonSerializer.Serialize(new
                        {
                            quantityOrWeight = line.Input.QuantityOrWeight,
                            tableOrLabel = req.TableOrLabel
                        });
                        lineCmd.Parameters.AddWithValue("lid", orderLineId);
                        lineCmd.Parameters.AddWithValue("oid", orderId);
                        lineCmd.Parameters.AddWithValue("iid", resolved.ItemId);
                        lineCmd.Parameters.AddWithValue("name", line.Input.ItemName);
                        lineCmd.Parameters.AddWithValue("qty", line.TaxInput.Quantity);
                        lineCmd.Parameters.AddWithValue("price", line.TaxInput.UnitPriceMinor);
                        lineCmd.Parameters.AddWithValue("bps", line.Input.TaxRateBps);
                        lineCmd.Parameters.AddWithValue("hsn", line.Input.HsnSacCode);
                        lineCmd.Parameters.AddWithValue("meta", metaJson);
                        lineCmd.Parameters.AddWithValue("st", resolved.Station);
                        lineCmd.Parameters.AddWithValue("kf", shouldFireKot);
                        await lineCmd.ExecuteNonQueryAsync(ct);
                    }

                    var bomDeductQty = Math.Max(1, (int)Math.Ceiling(line.Input.QuantityOrWeight));
                    var bomResult = await _inventoryBom.DeductSaleBomWithinTxAsync(
                        conn,
                        tx,
                        DeriveChildKey(req.IdempotencyKey, idx, "BOM"),
                        req.OutletId,
                        orderId,
                        resolved.ItemId,
                        bomDeductQty,
                        req.Channel,
                        effectiveUtc,
                        ct);

                    if (!bomResult.Succeeded)
                    {
                        throw new InvalidOperationException(
                            $"INSUFFICIENT_STOCK_AUTO_86: Insufficient inventory to fulfill '{line.Input.ItemName}'.");
                    }

                    foreach (var item86 in bomResult.Auto86MenuItemIds)
                    {
                        if (!auto86MenuItemIds.Contains(item86))
                        {
                            auto86MenuItemIds.Add(item86);
                        }
                    }

                    resolvedLines.Add((resolved.ItemId, line.Input.ItemName, line.TaxInput.Quantity, line.Input.QuantityOrWeight, resolved.Station));
                }

                var taxInputs = preparedLines.Select(p => p.TaxInput).ToList();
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
                        taxInputs,
                        req.B2bDetails),
                    ct);

                if (invoice.GrandTotalMinor != tendersSumMinor)
                {
                    throw new InvalidOperationException(
                        $"TENDER_MISMATCH: Issued invoice grand total {invoice.GrandTotalMinor} does not match tender sum {tendersSumMinor}.");
                }

                foreach (var tender in req.Tenders)
                {
                    await using var payCmd = new NpgsqlCommand(
                        """
                        INSERT INTO public.payments
                        (payment_id, outlet_id, invoice_id, shift_id, tender_mode, amount_minor, gateway_reference, masked_last4)
                        VALUES (@pid, @oid, @iid, @sid, @mode, @amt, @gw, @l4);
                        """,
                        conn,
                        tx);
                    payCmd.Parameters.AddWithValue("pid", UuidV7.NewGuid());
                    payCmd.Parameters.AddWithValue("oid", req.OutletId);
                    payCmd.Parameters.AddWithValue("iid", invoice.InvoiceId);
                    payCmd.Parameters.AddWithValue("sid", req.ShiftId);
                    payCmd.Parameters.AddWithValue("mode", tender.TenderMode.Trim().ToUpperInvariant());
                    payCmd.Parameters.AddWithValue("amt", tender.AmountMinor);
                    payCmd.Parameters.AddWithValue("gw", tender.GatewayRef ?? string.Empty);
                    payCmd.Parameters.AddWithValue("l4", (object?)tender.MaskedLast4 ?? DBNull.Value);
                    await payCmd.ExecuteNonQueryAsync(ct);
                }

                int? tokenNumber = null;
                string? tokenDisplayNumber = null;
                TokenQueueItem? createdToken = null;
                if (req.StoreConfig.TokenDisplayEnabled)
                {
                    (tokenNumber, tokenDisplayNumber, createdToken) = await AllocateTokenInTxAsync(
                        conn,
                        tx,
                        req.OutletId,
                        orderId,
                        invoice.InvoiceId,
                        invoice.InvoiceNumber,
                        invoice.GrandTotalMinor,
                        businessDate,
                        effectiveUtc,
                        ct);
                }

                var firedKots = shouldFireKot
                    ? await FireAutoKotsInTxAsync(conn, tx, req.OutletId, orderId, businessDate, effectiveUtc, resolvedLines, ct)
                    : Array.Empty<FiredKotTicket>();

                var result = new PayFirstCheckoutResult(
                    orderId,
                    orderNumber,
                    invoice,
                    tokenNumber,
                    tokenDisplayNumber,
                    firedKots,
                    auto86MenuItemIds,
                    ReplayedFromIdempotency: false);

                await using (var saveIdemp = new NpgsqlCommand(
                    "INSERT INTO public.idempotency_ledger (idempotency_key, operation_type, resource_id, response_json) VALUES (@k, 'PAY_FIRST_CHECKOUT', @rid, @json::jsonb);",
                    conn,
                    tx))
                {
                    saveIdemp.Parameters.AddWithValue("k", req.IdempotencyKey);
                    saveIdemp.Parameters.AddWithValue("rid", orderId);
                    saveIdemp.Parameters.AddWithValue("json", JsonSerializer.Serialize(result));
                    await saveIdemp.ExecuteNonQueryAsync(ct);
                }

                await tx.CommitAsync(ct);

                if (auto86MenuItemIds.Count > 0)
                {
                    _inventoryBom.EmitAuto86Broadcasts(req.OutletId, auto86MenuItemIds);
                }

                if (createdToken is not null)
                {
                    TokenQueueUpdated?.Invoke(createdToken);
                }

                return result;
            }
            catch (PostgresException pgEx) when ((pgEx.SqlState == "40001" || pgEx.SqlState == "40P01") && attempt < maxRetries)
            {
                await tx.RollbackAsync(ct);
                await Task.Delay(RandomNumberGenerator.GetInt32(5, 30), ct);
            }
        }
    }

    public async Task<Guid?> GetActiveOpenShiftIdAsync(
        Guid outletId,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new NpgsqlCommand(
            """
            SELECT shift_id
            FROM public.register_shifts
            WHERE outlet_id = @oid AND status = 'OPEN'
            ORDER BY opened_at_utc DESC
            LIMIT 1;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);

        var scalar = await cmd.ExecuteScalarAsync(ct);
        return scalar is Guid gid ? gid : null;
    }

    public async Task<DateOnly> GetOutletBusinessDateAsync(
        Guid outletId,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        return await ResolveBusinessDateInTxAsync(conn, tx: null, outletId, utcNow, ct);
    }

    public async Task<IReadOnlyList<TokenQueueItem>> ListActiveTokenQueueAsync(
        Guid outletId,
        DateTimeOffset? utcNow = null,
        bool includeCollected = false,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        var businessDate = await ResolveBusinessDateInTxAsync(conn, tx: null, outletId, utcNow ?? DateTimeOffset.UtcNow, ct);
        var items = new List<TokenQueueItem>();

        await using var cmd = new NpgsqlCommand(
            """
            SELECT q.token_id, q.outlet_id, q.order_id, q.invoice_id, q.business_date,
                   q.token_number, q.token_display_number, q.status,
                   q.created_at_utc, q.ready_at_utc, q.collected_at_utc,
                   i.invoice_number, i.grand_total_minor
            FROM public.token_display_queue q
            JOIN public.invoices i ON i.invoice_id = q.invoice_id
            WHERE q.outlet_id = @oid
              AND q.business_date = @bd
              AND (@inc OR q.status IN ('PREPARING', 'READY'))
            ORDER BY CASE q.status WHEN 'READY' THEN 0 WHEN 'PREPARING' THEN 1 ELSE 2 END,
                     q.token_number ASC
            LIMIT 200;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("bd", businessDate);
        cmd.Parameters.AddWithValue("inc", includeCollected);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            items.Add(ReadTokenQueueRow(r));
        }

        return items;
    }

    public async Task<TokenQueueItem> UpdateTokenStatusAsync(
        Guid outletId,
        Guid tokenId,
        string nextStatus,
        DateTimeOffset? occurredAtUtc = null,
        CancellationToken ct = default)
    {
        var normalized = (nextStatus ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized is not ("PREPARING" or "READY" or "COLLECTED"))
        {
            throw new ArgumentException($"Unsupported token status '{nextStatus}'. Allowed: PREPARING, READY, COLLECTED.", nameof(nextStatus));
        }

        var now = occurredAtUtc ?? DateTimeOffset.UtcNow;

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new NpgsqlCommand(
            """
            UPDATE public.token_display_queue q
            SET status = @st,
                ready_at_utc = CASE
                    WHEN @st = 'PREPARING' THEN NULL
                    ELSE COALESCE(q.ready_at_utc, @now)
                END,
                collected_at_utc = CASE
                    WHEN @st = 'COLLECTED' THEN @now
                    ELSE NULL
                END
            FROM public.invoices i
            WHERE q.token_id = @tid
              AND q.outlet_id = @oid
              AND i.invoice_id = q.invoice_id
            RETURNING q.token_id, q.outlet_id, q.order_id, q.invoice_id, q.business_date,
                      q.token_number, q.token_display_number, q.status,
                      q.created_at_utc, q.ready_at_utc, q.collected_at_utc,
                      i.invoice_number, i.grand_total_minor;
            """,
            conn);
        cmd.Parameters.AddWithValue("tid", tokenId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("st", normalized);
        cmd.Parameters.AddWithValue("now", now);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
        {
            throw new KeyNotFoundException($"Token {tokenId} not found for outlet {outletId}.");
        }

        var updated = ReadTokenQueueRow(r);
        TokenQueueUpdated?.Invoke(updated);
        return updated;
    }

    private static bool ShouldAutoFireKot(string kotTrigger) =>
        string.Equals(kotTrigger, KotTriggers.AutoOnPaid, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(kotTrigger, KotTriggers.AutoOnOrder, StringComparison.OrdinalIgnoreCase);

    private static void ValidateCheckoutRequest(PayFirstCheckoutRequest req)
    {
        if (req.Lines is null || req.Lines.Count == 0)
        {
            throw new ArgumentException("At least one order line is required.", nameof(req));
        }

        if (req.Tenders is null || req.Tenders.Count == 0)
        {
            throw new ArgumentException("At least one tender allocation is required.", nameof(req));
        }

        if (req.OrderDiscountBps < 0 || req.OrderDiscountBps > 10_000)
        {
            throw new ArgumentOutOfRangeException(nameof(req.OrderDiscountBps), "OrderDiscountBps must be between 0 and 10000.");
        }

        foreach (var line in req.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.ItemName))
            {
                throw new ArgumentException("Each order line requires a non-empty ItemName.");
            }

            if (line.QuantityOrWeight <= 0m)
            {
                throw new ArgumentOutOfRangeException(nameof(line.QuantityOrWeight), $"Line '{line.ItemName}' quantity/weight must be positive.");
            }

            if (line.UnitPriceMinor < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(line.UnitPriceMinor), $"Line '{line.ItemName}' UnitPriceMinor cannot be negative.");
            }

            if (line.TaxRateBps < 0 || line.TaxRateBps > 10_000)
            {
                throw new ArgumentOutOfRangeException(nameof(line.TaxRateBps), $"Line '{line.ItemName}' TaxRateBps must be between 0 and 10000.");
            }
        }

        foreach (var tender in req.Tenders)
        {
            if (string.IsNullOrWhiteSpace(tender.TenderMode))
            {
                throw new ArgumentException("Each tender must specify a non-empty TenderMode.");
            }

            if (tender.AmountMinor <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(tender.AmountMinor), "Each tender AmountMinor must be positive.");
            }

            if (string.Equals(tender.TenderMode.Trim(), "KHATA", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "PAY_FIRST_IMMEDIATE_TENDERS_ONLY: Khata credit accounts must settle through the audited Khata ledger flow.");
            }
        }
    }

    private static List<(PayFirstOrderLineInput Input, TaxCalculationLineInput TaxInput, ComputedTaxLine Computed)> PrepareTaxLines(
        IReadOnlyList<PayFirstOrderLineInput> lines,
        int orderDiscountBps)
    {
        var result = new List<(PayFirstOrderLineInput, TaxCalculationLineInput, ComputedTaxLine)>(lines.Count);

        foreach (var line in lines)
        {
            int intQty;
            long taxUnitPriceMinor;
            if (line.QuantityOrWeight == Math.Truncate(line.QuantityOrWeight) &&
                line.QuantityOrWeight >= 1m &&
                line.QuantityOrWeight <= int.MaxValue)
            {
                intQty = (int)line.QuantityOrWeight;
                taxUnitPriceMinor = line.UnitPriceMinor;
            }
            else
            {
                intQty = 1;
                taxUnitPriceMinor = (long)Math.Round(line.QuantityOrWeight * line.UnitPriceMinor, MidpointRounding.AwayFromZero);
            }

            var rawLineAmount = checked(intQty * taxUnitPriceMinor);
            var lineDiscountMinor = orderDiscountBps == 0
                ? 0L
                : (long)Math.Round(rawLineAmount * (decimal)orderDiscountBps / 10_000m, MidpointRounding.AwayFromZero);

            TaxRuleGroup taxGroup;
            if (line.TaxRateBps == 0)
            {
                taxGroup = new TaxRuleGroup("ZERO", false, Array.Empty<TaxComponentRule>());
            }
            else
            {
                var cgstBps = line.TaxRateBps / 2;
                var sgstBps = line.TaxRateBps - cgstBps;
                taxGroup = new TaxRuleGroup(
                    $"GST-{line.TaxRateBps}",
                    false,
                    [
                        new TaxComponentRule("CGST", $"CGST {cgstBps / 100.0m:0.##}%", cgstBps),
                        new TaxComponentRule("SGST", $"SGST {sgstBps / 100.0m:0.##}%", sgstBps)
                    ]);
            }

            var taxInput = new TaxCalculationLineInput(
                line.ItemName,
                string.IsNullOrWhiteSpace(line.HsnSacCode) ? "996331" : line.HsnSacCode,
                intQty,
                taxUnitPriceMinor,
                lineDiscountMinor,
                line.IsTaxInclusive,
                taxGroup);

            var computed = JurisdictionTaxEngine.ComputeLine(taxInput);
            result.Add((line, taxInput, computed));
        }

        return result;
    }

    private static async Task EnsureOpenShiftAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid outletId,
        Guid shiftId,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT status FROM public.register_shifts WHERE shift_id = @sid AND outlet_id = @oid;",
            conn,
            tx);
        cmd.Parameters.AddWithValue("sid", shiftId);
        cmd.Parameters.AddWithValue("oid", outletId);

        var status = await cmd.ExecuteScalarAsync(ct) as string;
        if (!string.Equals(status, "OPEN", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"OPEN_SHIFT_REQUIRED: Shift {shiftId} is not open for outlet {outletId}.");
        }
    }

    private static async Task<DateOnly> ResolveBusinessDateInTxAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        Guid outletId,
        DateTimeOffset effectiveUtc,
        CancellationToken ct)
    {
        var resetHour = 4;
        string? timezoneId = "Asia/Kolkata";

        await using var cmd = new NpgsqlCommand(
            """
            SELECT CASE WHEN to_regclass('public.outlet_shift_policies') IS NOT NULL
                        THEN (SELECT kot_reset_hour_local FROM public.outlet_shift_policies WHERE outlet_id = @oid)
                        ELSE NULL END,
                   CASE WHEN to_regclass('public.outlet_shift_policies') IS NOT NULL
                        THEN (SELECT outlet_timezone FROM public.outlet_shift_policies WHERE outlet_id = @oid)
                        ELSE NULL END;
            """,
            conn,
            tx);
        cmd.Parameters.AddWithValue("oid", outletId);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (await r.ReadAsync(ct))
        {
            if (!r.IsDBNull(0)) resetHour = r.GetInt32(0);
            if (!r.IsDBNull(1)) timezoneId = r.GetString(1);
        }

        return PosOrderLifecycleService.ComputeOutletBusinessDate(effectiveUtc, resetHour, timezoneId);
    }

    private static async Task<(Guid ItemId, string Station)> ResolveOrCreateMenuItemInTxAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid outletId,
        PayFirstOrderLineInput line,
        CancellationToken ct)
    {
        var fallbackStation = string.IsNullOrWhiteSpace(line.KitchenStation) ? "Main Kitchen" : line.KitchenStation.Trim();

        if (line.ItemId.HasValue && line.ItemId.Value != Guid.Empty)
        {
            await using var findCmd = new NpgsqlCommand(
                "SELECT is_available, kitchen_station_id FROM public.menu_items WHERE outlet_id = @oid AND item_id = @iid;",
                conn,
                tx);
            findCmd.Parameters.AddWithValue("oid", outletId);
            findCmd.Parameters.AddWithValue("iid", line.ItemId.Value);

            await using var r = await findCmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
            {
                throw new InvalidOperationException($"MENU_ITEM_NOT_FOUND: Menu item {line.ItemId.Value} not found for outlet {outletId}.");
            }

            var isAvailable = r.GetBoolean(0);
            var dbStation = r.IsDBNull(1) ? string.Empty : r.GetString(1);
            if (!isAvailable)
            {
                throw new InvalidOperationException($"ITEM_86_UNAVAILABLE: '{line.ItemName}' is currently 86/out of stock.");
            }

            var chosenStation = string.IsNullOrWhiteSpace(line.KitchenStation) ? (string.IsNullOrWhiteSpace(dbStation) ? "Main Kitchen" : dbStation) : fallbackStation;
            return (line.ItemId.Value, chosenStation);
        }

        // Ad-hoc line without pre-registered menu_item: ensure FK-backing category & item row exist deterministically.
        var adHocCategoryId = DeriveDeterministicGuid("ADHOC-CAT", outletId);
        await using (var catCmd = new NpgsqlCommand(
            """
            INSERT INTO public.menu_categories (category_id, outlet_id, name_guest_lang, name_kitchen_lang)
            VALUES (@cid, @oid, 'Counter Items', 'Counter Items')
            ON CONFLICT (category_id) DO NOTHING;
            """,
            conn,
            tx))
        {
            catCmd.Parameters.AddWithValue("cid", adHocCategoryId);
            catCmd.Parameters.AddWithValue("oid", outletId);
            await catCmd.ExecuteNonQueryAsync(ct);
        }

        var adHocItemId = UuidV7.NewGuid();
        var tokenHex = adHocItemId.ToString("N")[..10].ToUpperInvariant();
        await using (var itemCmd = new NpgsqlCommand(
            """
            INSERT INTO public.menu_items
            (item_id, outlet_id, category_id, short_code, sku, name_guest_lang, name_kitchen_lang,
             dietary_type, tax_group_id, hsn_sac_code, kitchen_station_id, base_price_minor, is_tax_inclusive)
            VALUES
            (@iid, @oid, @cid, @sc, @sku, @ng, @nk, 'VEG', @tg, @hsn, @st, @price, @incl);
            """,
            conn,
            tx))
        {
            itemCmd.Parameters.AddWithValue("iid", adHocItemId);
            itemCmd.Parameters.AddWithValue("oid", outletId);
            itemCmd.Parameters.AddWithValue("cid", adHocCategoryId);
            itemCmd.Parameters.AddWithValue("sc", $"AF{tokenHex[..6]}");
            itemCmd.Parameters.AddWithValue("sku", $"ADHOC-{tokenHex}");
            itemCmd.Parameters.AddWithValue("ng", line.ItemName);
            itemCmd.Parameters.AddWithValue("nk", line.ItemName);
            itemCmd.Parameters.AddWithValue("tg", line.TaxRateBps == 0 ? "ZERO" : $"GST-{line.TaxRateBps}");
            itemCmd.Parameters.AddWithValue("hsn", string.IsNullOrWhiteSpace(line.HsnSacCode) ? "996331" : line.HsnSacCode);
            itemCmd.Parameters.AddWithValue("st", fallbackStation);
            itemCmd.Parameters.AddWithValue("price", line.UnitPriceMinor);
            itemCmd.Parameters.AddWithValue("incl", line.IsTaxInclusive);
            await itemCmd.ExecuteNonQueryAsync(ct);
        }

        return (adHocItemId, fallbackStation);
    }

    private static async Task<(int TokenNumber, string TokenDisplayNumber, TokenQueueItem QueueItem)> AllocateTokenInTxAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid outletId,
        Guid orderId,
        Guid invoiceId,
        string invoiceNumber,
        long grandTotalMinor,
        DateOnly businessDate,
        DateTimeOffset effectiveUtc,
        CancellationToken ct)
    {
        await using (var ensureCmd = new NpgsqlCommand(
            """
            INSERT INTO public.token_daily_sequences (outlet_id, business_date, last_sequence_no)
            VALUES (@oid, @bd, 0)
            ON CONFLICT DO NOTHING;
            """,
            conn,
            tx))
        {
            ensureCmd.Parameters.AddWithValue("oid", outletId);
            ensureCmd.Parameters.AddWithValue("bd", businessDate);
            await ensureCmd.ExecuteNonQueryAsync(ct);
        }

        int tokenNum;
        await using (var nextCmd = new NpgsqlCommand(
            """
            UPDATE public.token_daily_sequences
            SET last_sequence_no = last_sequence_no + 1,
                updated_at_utc = NOW()
            WHERE outlet_id = @oid AND business_date = @bd
            RETURNING last_sequence_no;
            """,
            conn,
            tx))
        {
            nextCmd.Parameters.AddWithValue("oid", outletId);
            nextCmd.Parameters.AddWithValue("bd", businessDate);
            tokenNum = Convert.ToInt32(await nextCmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
        }

        var display = tokenNum.ToString("D3", CultureInfo.InvariantCulture);

        await using (var updOrderCmd = new NpgsqlCommand(
            "UPDATE public.pos_orders SET token_display_number = @td WHERE order_id = @oid;",
            conn,
            tx))
        {
            updOrderCmd.Parameters.AddWithValue("td", display);
            updOrderCmd.Parameters.AddWithValue("oid", orderId);
            await updOrderCmd.ExecuteNonQueryAsync(ct);
        }

        var tokenId = UuidV7.NewGuid();
        await using (var qCmd = new NpgsqlCommand(
            """
            INSERT INTO public.token_display_queue
            (token_id, outlet_id, order_id, invoice_id, business_date, token_number, token_display_number, status, created_at_utc)
            VALUES (@tid, @oid, @ord, @inv, @bd, @num, @disp, 'PREPARING', @now);
            """,
            conn,
            tx))
        {
            qCmd.Parameters.AddWithValue("tid", tokenId);
            qCmd.Parameters.AddWithValue("oid", outletId);
            qCmd.Parameters.AddWithValue("ord", orderId);
            qCmd.Parameters.AddWithValue("inv", invoiceId);
            qCmd.Parameters.AddWithValue("bd", businessDate);
            qCmd.Parameters.AddWithValue("num", tokenNum);
            qCmd.Parameters.AddWithValue("disp", display);
            qCmd.Parameters.AddWithValue("now", effectiveUtc);
            await qCmd.ExecuteNonQueryAsync(ct);
        }

        var item = new TokenQueueItem(
            tokenId,
            outletId,
            orderId,
            invoiceId,
            businessDate,
            tokenNum,
            display,
            "PREPARING",
            effectiveUtc,
            null,
            null,
            invoiceNumber,
            grandTotalMinor);

        return (tokenNum, display, item);
    }

    private static async Task<IReadOnlyList<FiredKotTicket>> FireAutoKotsInTxAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid outletId,
        Guid orderId,
        DateOnly businessDate,
        DateTimeOffset effectiveUtc,
        List<(Guid ItemId, string ItemName, int IntQty, decimal OriginalQty, string Station)> lines,
        CancellationToken ct)
    {
        var firedKots = new List<FiredKotTicket>();

        await using (var ensureKotCmd = new NpgsqlCommand(
            """
            INSERT INTO public.kot_daily_sequences (outlet_id, business_date, last_sequence_no)
            VALUES (@oid, @bd, 0)
            ON CONFLICT DO NOTHING;
            """,
            conn,
            tx))
        {
            ensureKotCmd.Parameters.AddWithValue("oid", outletId);
            ensureKotCmd.Parameters.AddWithValue("bd", businessDate);
            await ensureKotCmd.ExecuteNonQueryAsync(ct);
        }

        var stationGroups = lines
            .GroupBy(l => l.Station, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var grp in stationGroups)
        {
            int kotNum;
            await using (var nextKotCmd = new NpgsqlCommand(
                """
                UPDATE public.kot_daily_sequences
                SET last_sequence_no = last_sequence_no + 1,
                    updated_at_utc = NOW()
                WHERE outlet_id = @oid AND business_date = @bd
                RETURNING last_sequence_no;
                """,
                conn,
                tx))
            {
                nextKotCmd.Parameters.AddWithValue("oid", outletId);
                nextKotCmd.Parameters.AddWithValue("bd", businessDate);
                kotNum = Convert.ToInt32(await nextKotCmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
            }

            var kotId = UuidV7.NewGuid();
            var kotDisplay = $"KOT-{kotNum:D3}";
            var snapshotJson = JsonSerializer.Serialize(
                grp.Select(g => new
                {
                    itemId = g.ItemId,
                    itemName = g.ItemName,
                    quantity = g.OriginalQty,
                    stationId = grp.Key
                }));

            await using (var insKot = new NpgsqlCommand(
                """
                INSERT INTO public.kitchen_tickets
                (kot_id, outlet_id, order_id, station_id, kot_number, business_date, kot_display_number, lines_snapshot_json, status, fired_at_utc)
                VALUES (@kid, @oid, @ord, @st, @num, @bd, @disp, @json::jsonb, 'FIRED', @now);
                """,
                conn,
                tx))
            {
                insKot.Parameters.AddWithValue("kid", kotId);
                insKot.Parameters.AddWithValue("oid", outletId);
                insKot.Parameters.AddWithValue("ord", orderId);
                insKot.Parameters.AddWithValue("st", grp.Key);
                insKot.Parameters.AddWithValue("num", kotNum);
                insKot.Parameters.AddWithValue("bd", businessDate);
                insKot.Parameters.AddWithValue("disp", kotDisplay);
                insKot.Parameters.AddWithValue("json", snapshotJson);
                insKot.Parameters.AddWithValue("now", effectiveUtc);
                await insKot.ExecuteNonQueryAsync(ct);
            }

            firedKots.Add(new FiredKotTicket(kotId, grp.Key, kotNum, kotDisplay, businessDate));
        }

        return firedKots;
    }

    private static TokenQueueItem ReadTokenQueueRow(NpgsqlDataReader r) =>
        new(
            r.GetGuid(0),
            r.GetGuid(1),
            r.GetGuid(2),
            r.GetGuid(3),
            DateOnly.FromDateTime(r.GetDateTime(4)),
            r.GetInt32(5),
            r.GetString(6),
            r.GetString(7),
            r.GetFieldValue<DateTimeOffset>(8),
            r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9),
            r.IsDBNull(10) ? null : r.GetFieldValue<DateTimeOffset>(10),
            r.IsDBNull(11) ? null : r.GetString(11),
            r.IsDBNull(12) ? null : r.GetInt64(12));

    private static Guid DeriveChildKey(Guid idempotencyKey, int index, string salt)
    {
        var input = Encoding.UTF8.GetBytes($"{idempotencyKey:N}:{salt}:{index}");
        var hash = SHA256.HashData(input);
        return new Guid(hash.AsSpan(0, 16));
    }

    private static Guid DeriveDeterministicGuid(string prefix, Guid scopeId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{prefix}:{scopeId:N}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}
