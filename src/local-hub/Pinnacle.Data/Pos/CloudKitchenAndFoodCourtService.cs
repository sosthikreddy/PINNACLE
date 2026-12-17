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

namespace Pinnacle.Data.Pos;

public sealed record VirtualBrandRecord(
    Guid BrandId,
    Guid OutletId,
    string BrandCode,
    string BrandName,
    string? LogoUrl,
    string ReceiptHeaderLine1,
    string? ReceiptHeaderLine2,
    string? GstinOverride,
    string AggregatorStoreIdsJson,
    bool IsActive);

public sealed record VirtualBrandMenuItemView(
    Guid MappingId,
    Guid BrandId,
    Guid MasterItemId,
    string BrandDisplayName,
    long BrandPriceMinor,
    string EffectiveKitchenStation,
    bool IsMasterAvailable86,
    int TaxRateBps,
    string HsnSacCode);

public sealed record VirtualBrandOrderLineInput(Guid MasterItemId, int Quantity);

public sealed record VirtualBrandCheckoutRequest(
    Guid IdempotencyKey,
    Guid TenantId,
    Guid OutletId,
    Guid ShiftId,
    Guid BrandId,
    Guid ActorUserId,
    Guid ActorDeviceId,
    string AggregatorOrChannel,
    string SeriesPrefix,
    string JurisdictionPackId,
    string CurrencyCode,
    IReadOnlyList<VirtualBrandOrderLineInput> Lines,
    IReadOnlyList<SplitTenderAllocation> Tenders,
    DateTimeOffset? OccurredAtUtc = null);

public sealed record VirtualBrandCheckoutResult(
    Guid OrderId,
    string OrderNumber,
    VirtualBrandRecord Brand,
    IssuedInvoiceRecord Invoice,
    IReadOnlyList<FiredKotTicket> FiredKots,
    IReadOnlyList<Guid> Auto86MasterItemIds,
    string FormattedBrandReceiptHeader,
    bool ReplayedFromIdempotency);

public sealed record VendorStallRecord(
    Guid StallId,
    Guid OutletId,
    string StallCode,
    string StallName,
    string KotStationId,
    string? KotPrinterIp,
    int CommissionBps,
    bool IsActive);

public sealed record FoodCourtOrderLineInput(Guid MenuItemId, int Quantity, int TaxRateBps = 500);

public sealed record FoodCourtCheckoutRequest(
    Guid IdempotencyKey,
    Guid TenantId,
    Guid OutletId,
    Guid ShiftId,
    Guid ActorUserId,
    Guid ActorDeviceId,
    string SeriesPrefix,
    string JurisdictionPackId,
    string CurrencyCode,
    bool IssueToken,
    IReadOnlyList<FoodCourtOrderLineInput> Lines,
    IReadOnlyList<SplitTenderAllocation> Tenders,
    DateTimeOffset? OccurredAtUtc = null);

public sealed record VendorSettlementAllocation(
    Guid StallId,
    string StallCode,
    string StallName,
    long GrossSalesMinor,
    int CommissionBpsApplied,
    long PlatformCommissionMinor,
    long NetVendorPayableMinor);

public sealed record FoodCourtCheckoutResult(
    Guid OrderId,
    string OrderNumber,
    IssuedInvoiceRecord Invoice,
    int? TokenNumber,
    string? TokenDisplayNumber,
    IReadOnlyList<FiredKotTicket> StallKots,
    IReadOnlyList<VendorSettlementAllocation> VendorSettlements,
    bool ReplayedFromIdempotency);

public sealed record VendorPayoutSummaryRow(
    Guid StallId,
    string StallCode,
    string StallName,
    int CommissionBps,
    long TotalGrossSalesMinor,
    long TotalPlatformCommissionMinor,
    long TotalNetVendorPayableMinor,
    int OrderCount);

/// <summary>
/// Slice 5: Cloud Kitchen Virtual Multi-Brand Engine (shared FEFO stock &amp; auto-86 across virtual storefronts)
/// and Food Court Central Billing -> Multi-Stall KOT Routing &amp; Immutable Vendor Settlement Ledger.
/// </summary>
public sealed class CloudKitchenAndFoodCourtService
{
    private readonly string _connectionString;
    private readonly InvoiceLedgerService _invoiceLedger;
    private readonly InventoryBomService _inventoryBom;

    public CloudKitchenAndFoodCourtService(
        string connectionString,
        InvoiceLedgerService invoiceLedger,
        InventoryBomService inventoryBom)
    {
        _connectionString = connectionString;
        _invoiceLedger = invoiceLedger;
        _inventoryBom = inventoryBom;
    }

    public async Task<VirtualBrandRecord> UpsertVirtualBrandAsync(
        Guid outletId,
        string brandCode,
        string brandName,
        string receiptHeaderLine1,
        string? receiptHeaderLine2 = null,
        string? gstinOverride = null,
        string? logoUrl = null,
        string aggregatorStoreIdsJson = "{}",
        CancellationToken ct = default)
    {
        var brandId = UuidV7.NewGuid();
        var code = brandCode.Trim().ToUpperInvariant();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.virtual_brands
            (brand_id, outlet_id, brand_code, brand_name, logo_url, receipt_header_line1, receipt_header_line2, gstin_override, aggregator_store_ids_json)
            VALUES (@id, @oid, @code, @nm, @logo, @h1, @h2, @gst, @agg::jsonb)
            ON CONFLICT (outlet_id, brand_code) DO UPDATE SET
                brand_name = EXCLUDED.brand_name,
                logo_url = EXCLUDED.logo_url,
                receipt_header_line1 = EXCLUDED.receipt_header_line1,
                receipt_header_line2 = EXCLUDED.receipt_header_line2,
                gstin_override = EXCLUDED.gstin_override,
                aggregator_store_ids_json = EXCLUDED.aggregator_store_ids_json,
                is_active = TRUE
            RETURNING brand_id, outlet_id, brand_code, brand_name, logo_url, receipt_header_line1, receipt_header_line2, gstin_override, aggregator_store_ids_json::text, is_active;
            """,
            conn);
        cmd.Parameters.AddWithValue("id", brandId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("code", code);
        cmd.Parameters.AddWithValue("nm", brandName.Trim());
        cmd.Parameters.AddWithValue("logo", (object?)logoUrl ?? DBNull.Value);
        cmd.Parameters.AddWithValue("h1", receiptHeaderLine1.Trim());
        cmd.Parameters.AddWithValue("h2", (object?)receiptHeaderLine2 ?? DBNull.Value);
        cmd.Parameters.AddWithValue("gst", (object?)gstinOverride ?? DBNull.Value);
        cmd.Parameters.AddWithValue("agg", string.IsNullOrWhiteSpace(aggregatorStoreIdsJson) ? "{}" : aggregatorStoreIdsJson);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return ReadBrandRow(r);
    }

    public async Task<IReadOnlyList<VirtualBrandRecord>> ListVirtualBrandsAsync(Guid outletId, CancellationToken ct = default)
    {
        var list = new List<VirtualBrandRecord>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT brand_id, outlet_id, brand_code, brand_name, logo_url, receipt_header_line1, receipt_header_line2, gstin_override, aggregator_store_ids_json::text, is_active FROM public.virtual_brands WHERE outlet_id = @oid ORDER BY brand_name;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(ReadBrandRow(r));
        return list;
    }

    public async Task MapBrandMenuItemAsync(
        Guid outletId,
        Guid brandId,
        Guid masterItemId,
        string brandDisplayName,
        long brandPriceMinor,
        string? kitchenStationOverride = null,
        CancellationToken ct = default)
    {
        if (brandPriceMinor < 0) throw new ArgumentOutOfRangeException(nameof(brandPriceMinor));
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.virtual_brand_menu_items
            (mapping_id, outlet_id, brand_id, master_item_id, brand_display_name, brand_price_minor, kitchen_station_override, is_active)
            VALUES (@id, @oid, @bid, @mid, @nm, @pr, @st, TRUE)
            ON CONFLICT (outlet_id, brand_id, master_item_id) DO UPDATE SET
                brand_display_name = EXCLUDED.brand_display_name,
                brand_price_minor = EXCLUDED.brand_price_minor,
                kitchen_station_override = EXCLUDED.kitchen_station_override,
                is_active = TRUE;
            """,
            conn);
        cmd.Parameters.AddWithValue("id", UuidV7.NewGuid());
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("bid", brandId);
        cmd.Parameters.AddWithValue("mid", masterItemId);
        cmd.Parameters.AddWithValue("nm", brandDisplayName.Trim());
        cmd.Parameters.AddWithValue("pr", brandPriceMinor);
        cmd.Parameters.AddWithValue("st", (object?)kitchenStationOverride ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<VirtualBrandMenuItemView>> GetBrandMenuWithLive86Async(
        Guid outletId,
        Guid brandId,
        CancellationToken ct = default)
    {
        var items = new List<VirtualBrandMenuItemView>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new NpgsqlCommand(
            """
            SELECT vb.mapping_id, vb.brand_id, vb.master_item_id, vb.brand_display_name, vb.brand_price_minor,
                   COALESCE(vb.kitchen_station_override, mi.kitchen_station_id), mi.is_available,
                   500, mi.hsn_sac_code
            FROM public.virtual_brand_menu_items vb
            JOIN public.menu_items mi ON mi.item_id = vb.master_item_id AND mi.outlet_id = vb.outlet_id
            WHERE vb.outlet_id = @oid AND vb.brand_id = @bid AND vb.is_active = TRUE
            ORDER BY vb.brand_display_name;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("bid", brandId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            items.Add(new VirtualBrandMenuItemView(
                r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3),
                r.GetInt64(4), r.GetString(5), r.GetBoolean(6), r.GetInt32(7), r.GetString(8)));
        }
        return items;
    }

    public async Task<VirtualBrandCheckoutResult> CheckoutVirtualBrandOrderAsync(
        VirtualBrandCheckoutRequest req,
        CancellationToken ct = default)
    {
        if (req.Lines is null || req.Lines.Count == 0) throw new ArgumentException("Order lines required.", nameof(req));
        var occurred = req.OccurredAtUtc ?? DateTimeOffset.UtcNow;

        const int maxRetries = 3;
        for (var attempt = 1; ; attempt++)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

            try
            {
                await using (var chk = new NpgsqlCommand("SELECT response_json FROM public.idempotency_ledger WHERE idempotency_key = @k;", conn, tx))
                {
                    chk.Parameters.AddWithValue("k", req.IdempotencyKey);
                    if (await chk.ExecuteScalarAsync(ct) is string cachedJson)
                    {
                        var cached = JsonSerializer.Deserialize<VirtualBrandCheckoutResult>(cachedJson)!;
                        return cached with { ReplayedFromIdempotency = true };
                    }
                }

                VirtualBrandRecord brand;
                await using (var bCmd = new NpgsqlCommand(
                    "SELECT brand_id, outlet_id, brand_code, brand_name, logo_url, receipt_header_line1, receipt_header_line2, gstin_override, aggregator_store_ids_json::text, is_active FROM public.virtual_brands WHERE outlet_id = @oid AND brand_id = @bid;",
                    conn, tx))
                {
                    bCmd.Parameters.AddWithValue("oid", req.OutletId);
                    bCmd.Parameters.AddWithValue("bid", req.BrandId);
                    await using var r = await bCmd.ExecuteReaderAsync(ct);
                    if (!await r.ReadAsync(ct)) throw new KeyNotFoundException($"Virtual brand {req.BrandId} not found.");
                    brand = ReadBrandRow(r);
                }

                var taxGroup = new TaxRuleGroup("GST-5", false, [new("CGST", "CGST 2.5%", 250), new("SGST", "SGST 2.5%", 250)]);
                var taxInputs = new List<TaxCalculationLineInput>(req.Lines.Count);
                var stationLines = new List<(Guid ItemId, string Name, int Qty, string Station, long Price)>(req.Lines.Count);
                long sub = 0, tax = 0, grand = 0;

                foreach (var l in req.Lines)
                {
                    if (l.Quantity <= 0) throw new ArgumentOutOfRangeException(nameof(req.Lines));
                    await using var mCmd = new NpgsqlCommand(
                        """
                        SELECT vb.brand_display_name, vb.brand_price_minor, COALESCE(vb.kitchen_station_override, mi.kitchen_station_id),
                               mi.is_available, mi.hsn_sac_code, mi.is_tax_inclusive
                        FROM public.virtual_brand_menu_items vb
                        JOIN public.menu_items mi ON mi.item_id = vb.master_item_id AND mi.outlet_id = vb.outlet_id
                        WHERE vb.outlet_id = @oid AND vb.brand_id = @bid AND vb.master_item_id = @mid AND vb.is_active = TRUE;
                        """,
                        conn, tx);
                    mCmd.Parameters.AddWithValue("oid", req.OutletId);
                    mCmd.Parameters.AddWithValue("bid", req.BrandId);
                    mCmd.Parameters.AddWithValue("mid", l.MasterItemId);
                    await using var mr = await mCmd.ExecuteReaderAsync(ct);
                    if (!await mr.ReadAsync(ct))
                        throw new InvalidOperationException($"VIRTUAL_BRAND_ITEM_NOT_MAPPED: Item {l.MasterItemId} not mapped to {brand.BrandName}.");

                    var dispName = mr.GetString(0);
                    var price = mr.GetInt64(1);
                    var station = mr.GetString(2);
                    var isAvail = mr.GetBoolean(3);
                    var hsn = mr.GetString(4);
                    var incl = mr.GetBoolean(5);
                    if (!isAvail)
                        throw new InvalidOperationException($"ITEM_86_UNAVAILABLE: Shared master ingredient for '{dispName}' ({brand.BrandName}) is Auto-86 out of stock.");

                    var ti = new TaxCalculationLineInput($"{brand.BrandName}: {dispName}", hsn, l.Quantity, price, 0, incl, taxGroup);
                    var comp = JurisdictionTaxEngine.ComputeLine(ti);
                    taxInputs.Add(ti);
                    stationLines.Add((l.MasterItemId, $"{brand.BrandName} | {dispName}", l.Quantity, station, price));
                    sub += comp.TaxableMinor;
                    tax += comp.TaxTotalMinor;
                    grand += comp.LineGrossTotalMinor;
                }

                var tendersSum = (req.Tenders ?? Array.Empty<SplitTenderAllocation>()).Sum(t => t.AmountMinor);
                if (tendersSum != grand)
                {
                    throw new InvalidOperationException($"TENDER_MISMATCH: Grand total {grand} != tenders sum {tendersSum}.");
                }

                var orderId = UuidV7.NewGuid();
                var orderNumber = $"{brand.BrandCode}-{occurred:yyyyMMdd}-{orderId.ToString("N")[..5].ToUpperInvariant()}";

                await using (var insOrd = new NpgsqlCommand(
                    """
                    INSERT INTO public.pos_orders
                    (order_id, outlet_id, order_number, table_id, channel, status, subtotal_minor, tax_total_minor, grand_total_minor)
                    VALUES (@oid, @out, @num, NULL, @ch, 'CLOSED', @sub, @tax, @grand);
                    """,
                    conn, tx))
                {
                    insOrd.Parameters.AddWithValue("oid", orderId);
                    insOrd.Parameters.AddWithValue("out", req.OutletId);
                    insOrd.Parameters.AddWithValue("num", orderNumber);
                    insOrd.Parameters.AddWithValue("ch", $"{req.AggregatorOrChannel}:{brand.BrandCode}");
                    insOrd.Parameters.AddWithValue("sub", sub);
                    insOrd.Parameters.AddWithValue("tax", tax);
                    insOrd.Parameters.AddWithValue("grand", grand);
                    await insOrd.ExecuteNonQueryAsync(ct);
                }

                var auto86Ids = new List<Guid>();
                for (var idx = 0; idx < stationLines.Count; idx++)
                {
                    var sl = stationLines[idx];
                    await using (var lc = new NpgsqlCommand(
                        """
                        INSERT INTO public.pos_order_lines
                        (order_line_id, order_id, item_id, item_name_snapshot, quantity, unit_price_minor, tax_rate_bps, hsn_sac_code, modifier_snapshot_json, kitchen_station_id, kot_fired)
                        VALUES (@lid, @oid, @iid, @name, @qty, @pr, 500, '996331', @meta::jsonb, @st, TRUE);
                        """,
                        conn, tx))
                    {
                        lc.Parameters.AddWithValue("lid", UuidV7.NewGuid());
                        lc.Parameters.AddWithValue("oid", orderId);
                        lc.Parameters.AddWithValue("iid", sl.ItemId);
                        lc.Parameters.AddWithValue("name", sl.Name);
                        lc.Parameters.AddWithValue("qty", sl.Qty);
                        lc.Parameters.AddWithValue("pr", sl.Price);
                        lc.Parameters.AddWithValue("meta", JsonSerializer.Serialize(new { virtualBrand = brand.BrandCode, brandName = brand.BrandName }));
                        lc.Parameters.AddWithValue("st", sl.Station);
                        await lc.ExecuteNonQueryAsync(ct);
                    }

                    var bom = await _inventoryBom.DeductSaleBomWithinTxAsync(
                        conn, tx, DeriveKey(req.IdempotencyKey, $"VBOM-{idx}"),
                        req.OutletId, orderId, sl.ItemId, sl.Qty, req.AggregatorOrChannel, occurred, ct);
                    if (!bom.Succeeded)
                        throw new InvalidOperationException($"INSUFFICIENT_STOCK_AUTO_86: Shared master recipe depleted for '{sl.Name}'.");
                    auto86Ids.AddRange(bom.Auto86MenuItemIds);
                }

                var invoice = await _invoiceLedger.IssueClosedInvoiceWithinTxAsync(
                    conn, tx,
                    new IssueInvoiceRequest(
                        req.TenantId, req.OutletId, orderId, req.ShiftId, req.ActorUserId, req.ActorDeviceId,
                        req.SeriesPrefix, req.JurisdictionPackId, req.CurrencyCode, taxInputs),
                    ct);

                foreach (var t in req.Tenders!)
                {
                    await using var payCmd = new NpgsqlCommand(
                        "INSERT INTO public.payments (payment_id, outlet_id, invoice_id, shift_id, tender_mode, amount_minor, gateway_reference, masked_last4) VALUES (@pid, @oid, @iid, @sid, @m, @a, @g, @l4);",
                        conn, tx);
                    payCmd.Parameters.AddWithValue("pid", UuidV7.NewGuid());
                    payCmd.Parameters.AddWithValue("oid", req.OutletId);
                    payCmd.Parameters.AddWithValue("iid", invoice.InvoiceId);
                    payCmd.Parameters.AddWithValue("sid", req.ShiftId);
                    payCmd.Parameters.AddWithValue("m", t.TenderMode.Trim().ToUpperInvariant());
                    payCmd.Parameters.AddWithValue("a", t.AmountMinor);
                    payCmd.Parameters.AddWithValue("g", t.GatewayRef ?? string.Empty);
                    payCmd.Parameters.AddWithValue("l4", (object?)t.MaskedLast4 ?? DBNull.Value);
                    await payCmd.ExecuteNonQueryAsync(ct);
                }

                var bdate = await ResolveBusinessDateAsync(conn, tx, req.OutletId, occurred, ct);
                var kots = await FireGroupedKotsInTxAsync(conn, tx, req.OutletId, orderId, bdate, occurred, stationLines.Select(s => (s.ItemId, s.Name, s.Qty, s.Station)), ct);

                var headerText = brand.ReceiptHeaderLine1
                    + (string.IsNullOrWhiteSpace(brand.ReceiptHeaderLine2) ? "" : $"\n{brand.ReceiptHeaderLine2}")
                    + (string.IsNullOrWhiteSpace(brand.GstinOverride) ? "" : $"\nGSTIN: {brand.GstinOverride}");

                var result = new VirtualBrandCheckoutResult(orderId, orderNumber, brand, invoice, kots, auto86Ids, headerText, false);
                await SaveIdempotencyAsync(conn, tx, req.IdempotencyKey, "VIRTUAL_BRAND_CHECKOUT", orderId, result, ct);
                await tx.CommitAsync(ct);

                if (auto86Ids.Count > 0) _inventoryBom.EmitAuto86Broadcasts(req.OutletId, auto86Ids);
                return result;
            }
            catch (PostgresException ex) when (ex.SqlState is "40001" or "40P01" && attempt < maxRetries)
            {
                await tx.RollbackAsync(ct);
            }
        }
    }

    // ==================== FOOD COURT MULTI-STALL ROUTING & SETTLEMENT LEDGER ====================

    public async Task<VendorStallRecord> UpsertVendorStallAsync(
        Guid outletId,
        string stallCode,
        string stallName,
        string kotStationId,
        int commissionBps,
        string? kotPrinterIp = null,
        CancellationToken ct = default)
    {
        if (commissionBps < 0 || commissionBps > 10_000) throw new ArgumentOutOfRangeException(nameof(commissionBps));
        var stallId = UuidV7.NewGuid();
        var code = stallCode.Trim().ToUpperInvariant();

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.vendor_stalls
            (stall_id, outlet_id, stall_code, stall_name, kot_station_id, kot_printer_ip, commission_bps, is_active)
            VALUES (@id, @oid, @code, @nm, @ks, @ip, @bps, TRUE)
            ON CONFLICT (outlet_id, stall_code) DO UPDATE SET
                stall_name = EXCLUDED.stall_name,
                kot_station_id = EXCLUDED.kot_station_id,
                kot_printer_ip = EXCLUDED.kot_printer_ip,
                commission_bps = EXCLUDED.commission_bps,
                is_active = TRUE
            RETURNING stall_id, outlet_id, stall_code, stall_name, kot_station_id, kot_printer_ip, commission_bps, is_active;
            """,
            conn);
        cmd.Parameters.AddWithValue("id", stallId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("code", code);
        cmd.Parameters.AddWithValue("nm", stallName.Trim());
        cmd.Parameters.AddWithValue("ks", kotStationId.Trim());
        cmd.Parameters.AddWithValue("ip", (object?)kotPrinterIp ?? DBNull.Value);
        cmd.Parameters.AddWithValue("bps", commissionBps);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return ReadStallRow(r);
    }

    public async Task<IReadOnlyList<VendorStallRecord>> ListVendorStallsAsync(Guid outletId, CancellationToken ct = default)
    {
        var list = new List<VendorStallRecord>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT stall_id, outlet_id, stall_code, stall_name, kot_station_id, kot_printer_ip, commission_bps, is_active FROM public.vendor_stalls WHERE outlet_id = @oid ORDER BY stall_name;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(ReadStallRow(r));
        return list;
    }

    public async Task AssignMenuItemToStallAsync(Guid outletId, Guid itemId, Guid stallId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.menu_item_vendor_stalls (outlet_id, item_id, stall_id)
            VALUES (@oid, @iid, @sid)
            ON CONFLICT (outlet_id, item_id) DO UPDATE SET stall_id = EXCLUDED.stall_id;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("iid", itemId);
        cmd.Parameters.AddWithValue("sid", stallId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<FoodCourtCheckoutResult> CheckoutFoodCourtOrderAsync(
        FoodCourtCheckoutRequest req,
        CancellationToken ct = default)
    {
        if (req.Lines is null || req.Lines.Count == 0) throw new ArgumentException("Order lines required.", nameof(req));
        var occurred = req.OccurredAtUtc ?? DateTimeOffset.UtcNow;

        const int maxRetries = 3;
        for (var attempt = 1; ; attempt++)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

            try
            {
                await using (var chk = new NpgsqlCommand("SELECT response_json FROM public.idempotency_ledger WHERE idempotency_key = @k;", conn, tx))
                {
                    chk.Parameters.AddWithValue("k", req.IdempotencyKey);
                    if (await chk.ExecuteScalarAsync(ct) is string cachedJson)
                    {
                        var cached = JsonSerializer.Deserialize<FoodCourtCheckoutResult>(cachedJson)!;
                        return cached with { ReplayedFromIdempotency = true };
                    }
                }

                var taxInputs = new List<TaxCalculationLineInput>(req.Lines.Count);
                var stallLines = new List<(Guid ItemId, string Name, int Qty, Guid StallId, string StallCode, string StallName, string KotStation, int CommBps, long UnitPrice, long LineGross)>();
                long sub = 0, tax = 0, grand = 0;

                foreach (var l in req.Lines)
                {
                    if (l.Quantity <= 0) throw new ArgumentOutOfRangeException(nameof(req.Lines));
                    await using var qCmd = new NpgsqlCommand(
                        """
                        SELECT mi.name_guest_lang, mi.base_price_minor, mi.hsn_sac_code, mi.is_tax_inclusive, mi.is_available,
                               vs.stall_id, vs.stall_code, vs.stall_name, vs.kot_station_id, vs.commission_bps
                        FROM public.menu_items mi
                        JOIN public.menu_item_vendor_stalls mvs ON mvs.outlet_id = mi.outlet_id AND mvs.item_id = mi.item_id
                        JOIN public.vendor_stalls vs ON vs.stall_id = mvs.stall_id AND vs.outlet_id = mi.outlet_id
                        WHERE mi.outlet_id = @oid AND mi.item_id = @iid;
                        """,
                        conn, tx);
                    qCmd.Parameters.AddWithValue("oid", req.OutletId);
                    qCmd.Parameters.AddWithValue("iid", l.MenuItemId);
                    await using var r = await qCmd.ExecuteReaderAsync(ct);
                    if (!await r.ReadAsync(ct))
                        throw new InvalidOperationException($"VENDOR_STALL_NOT_MAPPED: Menu item {l.MenuItemId} is not mapped to any food court stall.");

                    var itemName = r.GetString(0);
                    var unitPrice = r.GetInt64(1);
                    var hsn = r.GetString(2);
                    var incl = r.GetBoolean(3);
                    var avail = r.GetBoolean(4);
                    var stallId = r.GetGuid(5);
                    var stallCode = r.GetString(6);
                    var stallName = r.GetString(7);
                    var kotStation = r.GetString(8);
                    var commBps = r.GetInt32(9);

                    if (!avail) throw new InvalidOperationException($"ITEM_86_UNAVAILABLE: '{itemName}' is 86'd at {stallName}.");

                    var tg = l.TaxRateBps == 0
                        ? new TaxRuleGroup("ZERO", false, Array.Empty<TaxComponentRule>())
                        : new TaxRuleGroup($"GST-{l.TaxRateBps}", false, [
                            new("CGST", "CGST", l.TaxRateBps / 2),
                            new("SGST", "SGST", l.TaxRateBps - (l.TaxRateBps / 2))
                        ]);

                    var ti = new TaxCalculationLineInput($"{itemName} [{stallCode}]", hsn, l.Quantity, unitPrice, 0, incl, tg);
                    var comp = JurisdictionTaxEngine.ComputeLine(ti);
                    taxInputs.Add(ti);
                    sub += comp.TaxableMinor;
                    tax += comp.TaxTotalMinor;
                    grand += comp.LineGrossTotalMinor;
                    stallLines.Add((l.MenuItemId, itemName, l.Quantity, stallId, stallCode, stallName, kotStation, commBps, unitPrice, comp.LineGrossTotalMinor));
                }

                var tendersSum = (req.Tenders ?? Array.Empty<SplitTenderAllocation>()).Sum(t => t.AmountMinor);
                if (tendersSum != grand) throw new InvalidOperationException($"TENDER_MISMATCH: Expected {grand}, got {tendersSum}.");

                var orderId = UuidV7.NewGuid();
                var orderNumber = $"FC-{occurred:yyyyMMdd}-{orderId.ToString("N")[..6].ToUpperInvariant()}";

                await using (var insOrd = new NpgsqlCommand(
                    "INSERT INTO public.pos_orders (order_id, outlet_id, order_number, table_id, channel, status, subtotal_minor, tax_total_minor, grand_total_minor) VALUES (@oid, @out, @num, NULL, 'FOOD_COURT', 'CLOSED', @sub, @tax, @grand);",
                    conn, tx))
                {
                    insOrd.Parameters.AddWithValue("oid", orderId);
                    insOrd.Parameters.AddWithValue("out", req.OutletId);
                    insOrd.Parameters.AddWithValue("num", orderNumber);
                    insOrd.Parameters.AddWithValue("sub", sub);
                    insOrd.Parameters.AddWithValue("tax", tax);
                    insOrd.Parameters.AddWithValue("grand", grand);
                    await insOrd.ExecuteNonQueryAsync(ct);
                }

                for (var idx = 0; idx < stallLines.Count; idx++)
                {
                    var sl = stallLines[idx];
                    await using (var lc = new NpgsqlCommand(
                        "INSERT INTO public.pos_order_lines (order_line_id, order_id, item_id, item_name_snapshot, quantity, unit_price_minor, tax_rate_bps, hsn_sac_code, modifier_snapshot_json, kitchen_station_id, kot_fired) VALUES (@lid, @oid, @iid, @name, @qty, @pr, 500, '996331', @meta::jsonb, @st, TRUE);",
                        conn, tx))
                    {
                        lc.Parameters.AddWithValue("lid", UuidV7.NewGuid());
                        lc.Parameters.AddWithValue("oid", orderId);
                        lc.Parameters.AddWithValue("iid", sl.ItemId);
                        lc.Parameters.AddWithValue("name", sl.Name);
                        lc.Parameters.AddWithValue("qty", sl.Qty);
                        lc.Parameters.AddWithValue("pr", sl.UnitPrice);
                        lc.Parameters.AddWithValue("meta", JsonSerializer.Serialize(new { stallCode = sl.StallCode, stallName = sl.StallName }));
                        lc.Parameters.AddWithValue("st", sl.KotStation);
                        await lc.ExecuteNonQueryAsync(ct);
                    }

                    var bom = await _inventoryBom.DeductSaleBomWithinTxAsync(
                        conn, tx, DeriveKey(req.IdempotencyKey, $"FCBOM-{idx}"),
                        req.OutletId, orderId, sl.ItemId, sl.Qty, "FOOD_COURT", occurred, ct);
                    if (!bom.Succeeded) throw new InvalidOperationException($"INSUFFICIENT_STOCK_AUTO_86: '{sl.Name}' out of stock.");
                }

                var invoice = await _invoiceLedger.IssueClosedInvoiceWithinTxAsync(
                    conn, tx,
                    new IssueInvoiceRequest(req.TenantId, req.OutletId, orderId, req.ShiftId, req.ActorUserId, req.ActorDeviceId, req.SeriesPrefix, req.JurisdictionPackId, req.CurrencyCode, taxInputs),
                    ct);

                foreach (var t in req.Tenders!)
                {
                    await using var payCmd = new NpgsqlCommand(
                        "INSERT INTO public.payments (payment_id, outlet_id, invoice_id, shift_id, tender_mode, amount_minor, gateway_reference, masked_last4) VALUES (@pid, @oid, @iid, @sid, @m, @a, @g, @l4);",
                        conn, tx);
                    payCmd.Parameters.AddWithValue("pid", UuidV7.NewGuid());
                    payCmd.Parameters.AddWithValue("oid", req.OutletId);
                    payCmd.Parameters.AddWithValue("iid", invoice.InvoiceId);
                    payCmd.Parameters.AddWithValue("sid", req.ShiftId);
                    payCmd.Parameters.AddWithValue("m", t.TenderMode.Trim().ToUpperInvariant());
                    payCmd.Parameters.AddWithValue("a", t.AmountMinor);
                    payCmd.Parameters.AddWithValue("g", t.GatewayRef ?? string.Empty);
                    payCmd.Parameters.AddWithValue("l4", (object?)t.MaskedLast4 ?? DBNull.Value);
                    await payCmd.ExecuteNonQueryAsync(ct);
                }

                var bdate = await ResolveBusinessDateAsync(conn, tx, req.OutletId, occurred, ct);
                int? tokenNum = null;
                string? tokenDisp = null;
                if (req.IssueToken)
                {
                    (tokenNum, tokenDisp) = await AllocateTokenInTxAsync(conn, tx, req.OutletId, orderId, invoice.InvoiceId, bdate, occurred, ct);
                }

                var kots = await FireGroupedKotsInTxAsync(conn, tx, req.OutletId, orderId, bdate, occurred, stallLines.Select(s => (s.ItemId, s.Name, s.Qty, s.KotStation)), ct);

                var settlements = new List<VendorSettlementAllocation>();
                foreach (var stGrp in stallLines.GroupBy(s => s.StallId))
                {
                    var first = stGrp.First();
                    var grossStall = stGrp.Sum(x => x.LineGross);
                    var commissionMinor = (long)Math.Round(grossStall * (decimal)first.CommBps / 10_000m, MidpointRounding.AwayFromZero);
                    var netPayable = checked(grossStall - commissionMinor);

                    await using var stlCmd = new NpgsqlCommand(
                        """
                        INSERT INTO public.vendor_settlement_ledger
                        (entry_id, outlet_id, stall_id, order_id, invoice_id, shift_id,
                         gross_sales_minor, commission_bps_applied, platform_commission_minor, net_vendor_payable_minor,
                         idempotency_key, occurred_at_utc)
                        VALUES
                        (@eid, @oid, @sid, @ord, @inv, @sh, @gr, @bps, @cm, @net, @ik, @ts);
                        """,
                        conn, tx);
                    stlCmd.Parameters.AddWithValue("eid", UuidV7.NewGuid());
                    stlCmd.Parameters.AddWithValue("oid", req.OutletId);
                    stlCmd.Parameters.AddWithValue("sid", first.StallId);
                    stlCmd.Parameters.AddWithValue("ord", orderId);
                    stlCmd.Parameters.AddWithValue("inv", invoice.InvoiceId);
                    stlCmd.Parameters.AddWithValue("sh", req.ShiftId);
                    stlCmd.Parameters.AddWithValue("gr", grossStall);
                    stlCmd.Parameters.AddWithValue("bps", first.CommBps);
                    stlCmd.Parameters.AddWithValue("cm", commissionMinor);
                    stlCmd.Parameters.AddWithValue("net", netPayable);
                    stlCmd.Parameters.AddWithValue("ik", req.IdempotencyKey);
                    stlCmd.Parameters.AddWithValue("ts", occurred);
                    await stlCmd.ExecuteNonQueryAsync(ct);

                    settlements.Add(new VendorSettlementAllocation(
                        first.StallId, first.StallCode, first.StallName, grossStall, first.CommBps, commissionMinor, netPayable));
                }

                var result = new FoodCourtCheckoutResult(orderId, orderNumber, invoice, tokenNum, tokenDisp, kots, settlements, false);
                await SaveIdempotencyAsync(conn, tx, req.IdempotencyKey, "FOOD_COURT_CHECKOUT", orderId, result, ct);
                await tx.CommitAsync(ct);
                return result;
            }
            catch (PostgresException ex) when (ex.SqlState is "40001" or "40P01" && attempt < maxRetries)
            {
                await tx.RollbackAsync(ct);
            }
        }
    }

    public async Task<IReadOnlyList<VendorPayoutSummaryRow>> GetVendorPayoutSummaryAsync(
        Guid outletId,
        Guid? stallId = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        CancellationToken ct = default)
    {
        var list = new List<VendorPayoutSummaryRow>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new NpgsqlCommand(
            """
            SELECT vs.stall_id, vs.stall_code, vs.stall_name, vs.commission_bps,
                   COALESCE(SUM(vsl.gross_sales_minor), 0)::bigint,
                   COALESCE(SUM(vsl.platform_commission_minor), 0)::bigint,
                   COALESCE(SUM(vsl.net_vendor_payable_minor), 0)::bigint,
                   COUNT(vsl.entry_id)::int
            FROM public.vendor_stalls vs
            LEFT JOIN public.vendor_settlement_ledger vsl
              ON vsl.stall_id = vs.stall_id
             AND (@f IS NULL OR vsl.occurred_at_utc >= @f)
             AND (@t IS NULL OR vsl.occurred_at_utc <= @t)
            WHERE vs.outlet_id = @oid
              AND (@sid IS NULL OR vs.stall_id = @sid)
            GROUP BY vs.stall_id, vs.stall_code, vs.stall_name, vs.commission_bps
            ORDER BY vs.stall_name;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.Add(new NpgsqlParameter("sid", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)stallId ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("f", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = fromUtc.HasValue ? fromUtc.Value : DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("t", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = toUtc.HasValue ? toUtc.Value : DBNull.Value });

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new VendorPayoutSummaryRow(
                r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetInt32(3),
                r.GetInt64(4), r.GetInt64(5), r.GetInt64(6), r.GetInt32(7)));
        }
        return list;
    }

    private static VirtualBrandRecord ReadBrandRow(NpgsqlDataReader r) =>
        new(
            r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3),
            r.IsDBNull(4) ? null : r.GetString(4), r.GetString(5),
            r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7),
            r.GetString(8), r.GetBoolean(9));

    private static VendorStallRecord ReadStallRow(NpgsqlDataReader r) =>
        new(
            r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3),
            r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5), r.GetInt32(6), r.GetBoolean(7));

    private static async Task<DateOnly> ResolveBusinessDateAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid outletId, DateTimeOffset utcNow, CancellationToken ct)
    {
        var hr = 4;
        var tz = "Asia/Kolkata";
        await using var cmd = new NpgsqlCommand(
            """
            SELECT CASE WHEN to_regclass('public.outlet_shift_policies') IS NOT NULL
                        THEN (SELECT kot_reset_hour_local FROM public.outlet_shift_policies WHERE outlet_id = @oid) ELSE NULL END,
                   CASE WHEN to_regclass('public.outlet_shift_policies') IS NOT NULL
                        THEN (SELECT outlet_timezone FROM public.outlet_shift_policies WHERE outlet_id = @oid) ELSE NULL END;
            """,
            conn, tx);
        cmd.Parameters.AddWithValue("oid", outletId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (await r.ReadAsync(ct))
        {
            if (!r.IsDBNull(0)) hr = r.GetInt32(0);
            if (!r.IsDBNull(1)) tz = r.GetString(1);
        }
        return PosOrderLifecycleService.ComputeOutletBusinessDate(utcNow, hr, tz);
    }

    private static async Task<(int Number, string Display)> AllocateTokenInTxAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid outletId, Guid orderId, Guid invoiceId, DateOnly bdate, DateTimeOffset occurred, CancellationToken ct)
    {
        await using (var ec = new NpgsqlCommand("INSERT INTO public.token_daily_sequences (outlet_id, business_date, last_sequence_no) VALUES (@oid, @bd, 0) ON CONFLICT DO NOTHING;", conn, tx))
        {
            ec.Parameters.AddWithValue("oid", outletId);
            ec.Parameters.AddWithValue("bd", bdate);
            await ec.ExecuteNonQueryAsync(ct);
        }
        int num;
        await using (var nc = new NpgsqlCommand("UPDATE public.token_daily_sequences SET last_sequence_no = last_sequence_no + 1, updated_at_utc = NOW() WHERE outlet_id = @oid AND business_date = @bd RETURNING last_sequence_no;", conn, tx))
        {
            nc.Parameters.AddWithValue("oid", outletId);
            nc.Parameters.AddWithValue("bd", bdate);
            num = Convert.ToInt32(await nc.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
        }
        var disp = num.ToString("D3", CultureInfo.InvariantCulture);
        await using (var uo = new NpgsqlCommand("UPDATE public.pos_orders SET token_display_number = @td WHERE order_id = @oid;", conn, tx))
        {
            uo.Parameters.AddWithValue("td", disp);
            uo.Parameters.AddWithValue("oid", orderId);
            await uo.ExecuteNonQueryAsync(ct);
        }
        await using (var qc = new NpgsqlCommand(
            "INSERT INTO public.token_display_queue (token_id, outlet_id, order_id, invoice_id, business_date, token_number, token_display_number, status, created_at_utc) VALUES (@tid, @oid, @ord, @inv, @bd, @num, @disp, 'PREPARING', @now);",
            conn, tx))
        {
            qc.Parameters.AddWithValue("tid", UuidV7.NewGuid());
            qc.Parameters.AddWithValue("oid", outletId);
            qc.Parameters.AddWithValue("ord", orderId);
            qc.Parameters.AddWithValue("inv", invoiceId);
            qc.Parameters.AddWithValue("bd", bdate);
            qc.Parameters.AddWithValue("num", num);
            qc.Parameters.AddWithValue("disp", disp);
            qc.Parameters.AddWithValue("now", occurred);
            await qc.ExecuteNonQueryAsync(ct);
        }
        return (num, disp);
    }

    private static async Task<IReadOnlyList<FiredKotTicket>> FireGroupedKotsInTxAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid outletId, Guid orderId, DateOnly bdate, DateTimeOffset occurred,
        IEnumerable<(Guid ItemId, string Name, int Qty, string Station)> lines, CancellationToken ct)
    {
        var fired = new List<FiredKotTicket>();
        await using (var ec = new NpgsqlCommand("INSERT INTO public.kot_daily_sequences (outlet_id, business_date, last_sequence_no) VALUES (@oid, @bd, 0) ON CONFLICT DO NOTHING;", conn, tx))
        {
            ec.Parameters.AddWithValue("oid", outletId);
            ec.Parameters.AddWithValue("bd", bdate);
            await ec.ExecuteNonQueryAsync(ct);
        }

        foreach (var grp in lines.GroupBy(l => l.Station, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            int kn;
            await using (var nc = new NpgsqlCommand("UPDATE public.kot_daily_sequences SET last_sequence_no = last_sequence_no + 1, updated_at_utc = NOW() WHERE outlet_id = @oid AND business_date = @bd RETURNING last_sequence_no;", conn, tx))
            {
                nc.Parameters.AddWithValue("oid", outletId);
                nc.Parameters.AddWithValue("bd", bdate);
                kn = Convert.ToInt32(await nc.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
            }
            var kid = UuidV7.NewGuid();
            var kdisp = $"KOT-{kn:D3}";
            await using var ik = new NpgsqlCommand(
                "INSERT INTO public.kitchen_tickets (kot_id, outlet_id, order_id, station_id, kot_number, business_date, kot_display_number, lines_snapshot_json, status, fired_at_utc) VALUES (@kid, @oid, @ord, @st, @num, @bd, @disp, @json::jsonb, 'FIRED', @now);",
                conn, tx);
            ik.Parameters.AddWithValue("kid", kid);
            ik.Parameters.AddWithValue("oid", outletId);
            ik.Parameters.AddWithValue("ord", orderId);
            ik.Parameters.AddWithValue("st", grp.Key);
            ik.Parameters.AddWithValue("num", kn);
            ik.Parameters.AddWithValue("bd", bdate);
            ik.Parameters.AddWithValue("disp", kdisp);
            ik.Parameters.AddWithValue("json", JsonSerializer.Serialize(grp.Select(g => new { g.ItemId, g.Name, g.Qty })));
            ik.Parameters.AddWithValue("now", occurred);
            await ik.ExecuteNonQueryAsync(ct);
            fired.Add(new FiredKotTicket(kid, grp.Key, kn, kdisp, bdate));
        }

        return fired;
    }

    private static async Task SaveIdempotencyAsync<T>(NpgsqlConnection conn, NpgsqlTransaction tx, Guid key, string opType, Guid resId, T payload, CancellationToken ct)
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
