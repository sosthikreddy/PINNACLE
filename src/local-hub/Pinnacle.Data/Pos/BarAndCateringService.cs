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
using Pinnacle.Data.Orders;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;

namespace Pinnacle.Data.Pos;

public sealed record BarTabLineAddInput(
    Guid MenuItemId,
    int Quantity,
    string TaxProfile = "FOOD_GST",
    int TaxRateBps = 500);

public sealed record OpenBarTabRequest(
    Guid IdempotencyKey,
    Guid OutletId,
    Guid ShiftId,
    Guid? ExistingTabId,
    string TabLabel,
    string? GuestName,
    IReadOnlyList<BarTabLineAddInput> Lines,
    DateTimeOffset? OccurredAtUtc = null);

public sealed record BarTabItemSnapshot(
    Guid OrderLineId,
    Guid MenuItemId,
    string ItemName,
    int Quantity,
    long UnitPriceMinor,
    int TaxRateBps,
    string TaxProfile,
    bool IsSettled);

public sealed record BarTabSnapshot(
    Guid TabId,
    Guid OutletId,
    string TabLabel,
    string? GuestName,
    Guid? DiningTableId,
    Guid OrderId,
    string Status,
    IReadOnlyList<BarTabItemSnapshot> Items,
    bool ReplayedFromIdempotency = false);

public sealed record PartialSplitBarTabRequest(
    Guid IdempotencyKey,
    Guid TenantId,
    Guid OutletId,
    Guid ShiftId,
    Guid TabId,
    Guid ActorUserId,
    Guid ActorDeviceId,
    IReadOnlyList<Guid> OrderLineIdsToSettle,
    IReadOnlyList<SplitTenderAllocation> Tenders,
    string SeriesPrefix = "INV",
    string JurisdictionPackId = "IN-GST-DPDP",
    string CurrencyCode = "INR",
    DateTimeOffset? OccurredAtUtc = null);

public sealed record DualTaxBlockSummary(
    string TaxProfile,
    long SubtotalMinor,
    long TaxMinor,
    long GrossTotalMinor,
    string FormattedReceiptBlock);

public sealed record PartialSplitBarTabResult(
    BarTabSnapshot UpdatedTab,
    IssuedInvoiceRecord IssuedInvoice,
    DualTaxBlockSummary FoodGstBlock,
    DualTaxBlockSummary LiquorVatBlock,
    long CombinedGrandTotalMinor,
    bool ReplayedFromIdempotency);

public sealed record LiquorBottleState(
    Guid BottleId,
    Guid StockItemId,
    string LotCode,
    int CapacityMl,
    int RemainingMl,
    string State,
    DateTimeOffset? ExpiresAtUtc);

public sealed record LiquorDipVarianceResult(
    Guid BottleId,
    int ExpectedRemainingMl,
    int PhysicalRemainingMl,
    int VarianceMl,
    string FormattedNotice);

public sealed record CateringDishSpecInput(Guid MenuItemId, decimal PerGuestQty);

public sealed record CreateCateringEventRequest(
    Guid OutletId,
    Guid? CustomerId,
    string EventName,
    DateTimeOffset EventDateUtc,
    int Headcount,
    long QuotedTotalMinor,
    IReadOnlyList<CateringDishSpecInput> Dishes);

public sealed record CateringIngredientDemandRow(
    Guid StockItemId,
    string Sku,
    string IngredientName,
    string BaseUnit,
    decimal RequiredTotalQty,
    decimal CurrentStockQty,
    decimal ShortageQty);

public sealed record CateringEventMilestoneResult(
    Guid MilestoneId,
    Guid EventId,
    string ReceiptNumber,
    long AmountMinor,
    long TotalAdvanceCollectedMinor,
    bool ReplayedFromIdempotency);

public sealed record CompleteCateringEventResult(
    Guid EventId,
    IssuedInvoiceRecord FinalInvoice,
    long MilestoneAdvancesAppliedMinor,
    long BalanceCollectedMinor,
    bool ReplayedFromIdempotency);

public sealed record MessSubscriptionCheckInResult(
    Guid PackId,
    string PackCode,
    string PackName,
    int RemainingMeals,
    DateTimeOffset? ValidUntilUtc,
    bool CheckedInByPhone);

/// <summary>
/// Slice 6: Bar Open Tabs, Liquor ml-to-Bottle FEFO Tracking, Dual Food-GST / Liquor-VAT Tax Separation,
/// and Catering Events / Milestones / Cycle-Scoped Mess Subscriptions.
/// </summary>
public sealed class BarAndCateringService
{
    private readonly string _connectionString;
    private readonly InvoiceLedgerService _invoiceLedger;
    private readonly InventoryBomService _inventoryBom;

    public BarAndCateringService(
        string connectionString,
        InvoiceLedgerService invoiceLedger,
        InventoryBomService inventoryBom)
    {
        _connectionString = connectionString;
        _invoiceLedger = invoiceLedger;
        _inventoryBom = inventoryBom;
    }

    // ==================== 1. LIQUOR BOTTLES & ML-TO-BOTTLE FEFO STOCK ====================

    public async Task<Guid> AddLiquorBottleIntakeAsync(
        Guid outletId,
        Guid stockItemId,
        string lotCode,
        int bottleCapacityMl = 750,
        DateTimeOffset? expiresAtUtc = null,
        DateTimeOffset? receivedAtUtc = null,
        CancellationToken ct = default)
    {
        if (bottleCapacityMl <= 0) throw new ArgumentOutOfRangeException(nameof(bottleCapacityMl));
        var bottleId = UuidV7.NewGuid();
        var received = receivedAtUtc ?? DateTimeOffset.UtcNow;

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.liquor_bottles
            (bottle_id, outlet_id, stock_item_id, bottle_serial_or_lot, bottle_capacity_ml, remaining_ml, bottle_state, expires_at_utc, received_at_utc)
            VALUES (@bid, @oid, @sid, @lot, @cap, @cap, 'SEALED', @exp, @rec);
            """,
            conn);
        cmd.Parameters.AddWithValue("bid", bottleId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("sid", stockItemId);
        cmd.Parameters.AddWithValue("lot", lotCode.Trim());
        cmd.Parameters.AddWithValue("cap", bottleCapacityMl);
        cmd.Parameters.Add(new NpgsqlParameter("exp", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = expiresAtUtc.HasValue ? expiresAtUtc.Value : DBNull.Value });
        cmd.Parameters.AddWithValue("rec", received);
        await cmd.ExecuteNonQueryAsync(ct);
        return bottleId;
    }

    public async Task LinkLiquorRecipeAsync(Guid outletId, Guid menuItemId, Guid stockItemId, int pourMl, CancellationToken ct = default)
    {
        if (pourMl <= 0) throw new ArgumentOutOfRangeException(nameof(pourMl));
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.menu_item_liquor_recipes (recipe_id, outlet_id, menu_item_id, stock_item_id, pour_ml)
            VALUES (@id, @oid, @mid, @sid, @ml)
            ON CONFLICT (outlet_id, menu_item_id, stock_item_id) DO UPDATE SET pour_ml = EXCLUDED.pour_ml;
            """,
            conn);
        cmd.Parameters.AddWithValue("id", UuidV7.NewGuid());
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("mid", menuItemId);
        cmd.Parameters.AddWithValue("sid", stockItemId);
        cmd.Parameters.AddWithValue("ml", pourMl);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<LiquorBottleState>> ListLiquorBottlesAsync(Guid outletId, Guid? stockItemId = null, CancellationToken ct = default)
    {
        var list = new List<LiquorBottleState>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            SELECT bottle_id, stock_item_id, bottle_serial_or_lot, bottle_capacity_ml, remaining_ml, bottle_state, expires_at_utc
            FROM public.liquor_bottles
            WHERE outlet_id = @oid AND (@sid::uuid IS NULL OR stock_item_id = @sid)
            ORDER BY CASE bottle_state WHEN 'OPEN' THEN 0 WHEN 'SEALED' THEN 1 ELSE 2 END,
                     expires_at_utc ASC NULLS LAST, received_at_utc ASC;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.Add(new NpgsqlParameter("sid", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)stockItemId ?? DBNull.Value });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new LiquorBottleState(
                r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetInt32(3),
                r.GetInt32(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6)));
        }
        return list;
    }

    public async Task<LiquorDipVarianceResult> RecordShiftLiquorDipVarianceAsync(
        Guid idempotencyKey,
        Guid tenantId,
        Guid outletId,
        Guid bottleId,
        int physicalRemainingMl,
        Guid actorUserId,
        Guid actorDeviceId,
        string reason,
        DateTimeOffset? occurredAtUtc = null,
        CancellationToken ct = default)
    {
        if (physicalRemainingMl < 0) throw new ArgumentOutOfRangeException(nameof(physicalRemainingMl));
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Audit reason required for dip adjustment.", nameof(reason));
        var now = occurredAtUtc ?? DateTimeOffset.UtcNow;

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        int expectedMl, capacityMl;
        await using (var sel = new NpgsqlCommand(
            "SELECT remaining_ml, bottle_capacity_ml FROM public.liquor_bottles WHERE outlet_id = @oid AND bottle_id = @bid FOR UPDATE;",
            conn, tx))
        {
            sel.Parameters.AddWithValue("oid", outletId);
            sel.Parameters.AddWithValue("bid", bottleId);
            await using var r = await sel.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new KeyNotFoundException($"Bottle {bottleId} not found.");
            expectedMl = r.GetInt32(0);
            capacityMl = r.GetInt32(1);
        }

        if (physicalRemainingMl > capacityMl)
        {
            throw new InvalidOperationException($"DIP_EXCEEDS_CAPACITY: {physicalRemainingMl}ml > bottle capacity {capacityMl}ml.");
        }

        var varianceMl = physicalRemainingMl - expectedMl;
        var nextState = physicalRemainingMl == 0 ? "EMPTY" : "OPEN";

        await using (var upd = new NpgsqlCommand(
            "UPDATE public.liquor_bottles SET remaining_ml = @rem, bottle_state = @st, opened_at_utc = COALESCE(opened_at_utc, @now), emptied_at_utc = CASE WHEN @rem = 0 THEN @now ELSE emptied_at_utc END WHERE bottle_id = @bid;",
            conn, tx))
        {
            upd.Parameters.AddWithValue("rem", physicalRemainingMl);
            upd.Parameters.AddWithValue("st", nextState);
            upd.Parameters.AddWithValue("now", now);
            upd.Parameters.AddWithValue("bid", bottleId);
            await upd.ExecuteNonQueryAsync(ct);
        }

        await using (var mov = new NpgsqlCommand(
            "INSERT INTO public.liquor_pour_movements (movement_id, outlet_id, bottle_id, order_id, pour_type, delta_ml, balance_after_ml, reason, idempotency_key, occurred_at_utc) VALUES (@mid, @oid, @bid, NULL, 'SHIFT_DIP_ADJUSTMENT', @dlt, @bal, @rsn, @ik, @now);",
            conn, tx))
        {
            mov.Parameters.AddWithValue("mid", UuidV7.NewGuid());
            mov.Parameters.AddWithValue("oid", outletId);
            mov.Parameters.AddWithValue("bid", bottleId);
            mov.Parameters.AddWithValue("dlt", varianceMl);
            mov.Parameters.AddWithValue("bal", physicalRemainingMl);
            mov.Parameters.AddWithValue("rsn", reason.Trim());
            mov.Parameters.AddWithValue("ik", idempotencyKey);
            mov.Parameters.AddWithValue("now", now);
            await mov.ExecuteNonQueryAsync(ct);
        }

        await InsertAuditAsync(conn, tx, tenantId, outletId, actorUserId, actorDeviceId, "LIQUOR_DIP_VARIANCE", bottleId.ToString("D"),
            new { expectedMl, physicalRemainingMl, varianceMl, reason }, ct);

        await tx.CommitAsync(ct);
        return new LiquorDipVarianceResult(bottleId, expectedMl, physicalRemainingMl, varianceMl,
            $"Bottle Dip Audit: Expected {expectedMl}ml, Physical {physicalRemainingMl}ml, Variance {varianceMl:+#;-#;0}ml");
    }

    // ==================== 2. BAR OPEN TABS, TABLE TRANSFER & PARTIAL SPLIT + DUAL TAX ====================

    public async Task<BarTabSnapshot> OpenOrAppendBarTabAsync(OpenBarTabRequest req, CancellationToken ct = default)
    {
        if (req.Lines is null || req.Lines.Count == 0) throw new ArgumentException("At least 1 item required for bar tab.", nameof(req));
        var now = req.OccurredAtUtc ?? DateTimeOffset.UtcNow;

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
                        var cached = JsonSerializer.Deserialize<BarTabSnapshot>(cachedJson)!;
                        return cached with { ReplayedFromIdempotency = true };
                    }
                }

                Guid tabId, orderId;
                if (req.ExistingTabId.HasValue)
                {
                    await using var selTab = new NpgsqlCommand(
                        "SELECT tab_id, order_id, status FROM public.bar_open_tabs WHERE outlet_id = @oid AND tab_id = @tid FOR UPDATE;",
                        conn, tx);
                    selTab.Parameters.AddWithValue("oid", req.OutletId);
                    selTab.Parameters.AddWithValue("tid", req.ExistingTabId.Value);
                    await using var r = await selTab.ExecuteReaderAsync(ct);
                    if (!await r.ReadAsync(ct)) throw new KeyNotFoundException($"Bar tab {req.ExistingTabId} not found.");
                    if (r.GetString(2) != "OPEN") throw new InvalidOperationException("BAR_TAB_CLOSED");
                    tabId = r.GetGuid(0);
                    orderId = r.GetGuid(1);
                }
                else
                {
                    tabId = UuidV7.NewGuid();
                    orderId = UuidV7.NewGuid();
                    var orderNumber = $"TAB-{now:yyyyMMdd}-{orderId.ToString("N")[..6].ToUpperInvariant()}";

                    await using (var insOrd = new NpgsqlCommand(
                        "INSERT INTO public.pos_orders (order_id, outlet_id, order_number, table_id, channel, status) VALUES (@oid, @out, @num, NULL, 'BAR_TAB', 'OPEN');",
                        conn, tx))
                    {
                        insOrd.Parameters.AddWithValue("oid", orderId);
                        insOrd.Parameters.AddWithValue("out", req.OutletId);
                        insOrd.Parameters.AddWithValue("num", orderNumber);
                        await insOrd.ExecuteNonQueryAsync(ct);
                    }

                    await using (var insTab = new NpgsqlCommand(
                        "INSERT INTO public.bar_open_tabs (tab_id, outlet_id, tab_label, guest_name, dining_table_id, order_id, shift_id, status, opened_at_utc) VALUES (@tid, @oid, @lbl, @gn, NULL, @ord, @sid, 'OPEN', @now);",
                        conn, tx))
                    {
                        insTab.Parameters.AddWithValue("tid", tabId);
                        insTab.Parameters.AddWithValue("oid", req.OutletId);
                        insTab.Parameters.AddWithValue("lbl", req.TabLabel.Trim());
                        insTab.Parameters.AddWithValue("gn", (object?)req.GuestName ?? DBNull.Value);
                        insTab.Parameters.AddWithValue("ord", orderId);
                        insTab.Parameters.AddWithValue("sid", req.ShiftId);
                        insTab.Parameters.AddWithValue("now", now);
                        await insTab.ExecuteNonQueryAsync(ct);
                    }
                }

                for (var idx = 0; idx < req.Lines.Count; idx++)
                {
                    var line = req.Lines[idx];
                    if (line.Quantity <= 0) throw new ArgumentOutOfRangeException(nameof(req.Lines));

                    string itemName, hsn, station, dbTaxProfile;
                    long unitPrice;
                    await using (var miCmd = new NpgsqlCommand(
                        "SELECT name_guest_lang, base_price_minor, hsn_sac_code, kitchen_station_id, COALESCE(tax_profile, 'FOOD_GST') FROM public.menu_items WHERE outlet_id = @oid AND item_id = @iid;",
                        conn, tx))
                    {
                        miCmd.Parameters.AddWithValue("oid", req.OutletId);
                        miCmd.Parameters.AddWithValue("iid", line.MenuItemId);
                        await using var mr = await miCmd.ExecuteReaderAsync(ct);
                        if (!await mr.ReadAsync(ct)) throw new InvalidOperationException($"MENU_ITEM_NOT_FOUND: {line.MenuItemId}");
                        itemName = mr.GetString(0);
                        unitPrice = mr.GetInt64(1);
                        hsn = mr.GetString(2);
                        station = mr.GetString(3);
                        dbTaxProfile = mr.GetString(4);
                    }

                    var effectiveProfile = string.IsNullOrWhiteSpace(line.TaxProfile) ? dbTaxProfile : line.TaxProfile.Trim().ToUpperInvariant();
                    await using (var insLine = new NpgsqlCommand(
                        "INSERT INTO public.pos_order_lines (order_line_id, order_id, item_id, item_name_snapshot, quantity, unit_price_minor, tax_rate_bps, hsn_sac_code, modifier_snapshot_json, kitchen_station_id, kot_fired) VALUES (@lid, @oid, @iid, @nm, @qty, @pr, @bps, @hsn, @meta::jsonb, @st, TRUE);",
                        conn, tx))
                    {
                        insLine.Parameters.AddWithValue("lid", UuidV7.NewGuid());
                        insLine.Parameters.AddWithValue("oid", orderId);
                        insLine.Parameters.AddWithValue("iid", line.MenuItemId);
                        insLine.Parameters.AddWithValue("nm", itemName);
                        insLine.Parameters.AddWithValue("qty", line.Quantity);
                        insLine.Parameters.AddWithValue("pr", unitPrice);
                        insLine.Parameters.AddWithValue("bps", line.TaxRateBps);
                        insLine.Parameters.AddWithValue("hsn", hsn);
                        insLine.Parameters.AddWithValue("meta", JsonSerializer.Serialize(new { taxProfile = effectiveProfile }));
                        insLine.Parameters.AddWithValue("st", station);
                        await insLine.ExecuteNonQueryAsync(ct);
                    }

                    // Deduct exact liquor ml across OPEN -> next SEALED FEFO bottles if item has liquor recipes
                    await DeductLiquorRecipesInTxAsync(conn, tx, req.OutletId, orderId, line.MenuItemId, line.Quantity, DeriveKey(req.IdempotencyKey, $"LIQ-{idx}"), now, ct);
                }

                var snap = await LoadTabSnapshotInTxAsync(conn, tx, req.OutletId, tabId, ct);
                await SaveIdempotencyAsync(conn, tx, req.IdempotencyKey, "BAR_TAB_APPEND", tabId, snap, ct);
                await tx.CommitAsync(ct);
                return snap;
            }
            catch (PostgresException ex) when (ex.SqlState is "40001" or "40P01" && attempt < maxRetries)
            {
                await tx.RollbackAsync(ct);
            }
        }
    }

    public async Task<BarTabSnapshot> TransferBarTabToTableAsync(
        Guid outletId,
        Guid tabId,
        Guid diningTableId,
        string newTabLabel,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        Guid orderId;
        await using (var upd = new NpgsqlCommand(
            "UPDATE public.bar_open_tabs SET dining_table_id = @tid, tab_label = @lbl WHERE outlet_id = @oid AND tab_id = @bid AND status = 'OPEN' RETURNING order_id;",
            conn, tx))
        {
            upd.Parameters.AddWithValue("tid", diningTableId);
            upd.Parameters.AddWithValue("lbl", newTabLabel.Trim());
            upd.Parameters.AddWithValue("oid", outletId);
            upd.Parameters.AddWithValue("bid", tabId);
            var oidObj = await upd.ExecuteScalarAsync(ct);
            if (oidObj is not Guid oid) throw new InvalidOperationException("OPEN_TAB_NOT_FOUND");
            orderId = oid;
        }

        await using (var uo = new NpgsqlCommand("UPDATE public.pos_orders SET table_id = @tid WHERE order_id = @oid;", conn, tx))
        {
            uo.Parameters.AddWithValue("tid", diningTableId);
            uo.Parameters.AddWithValue("oid", orderId);
            await uo.ExecuteNonQueryAsync(ct);
        }

        var snap = await LoadTabSnapshotInTxAsync(conn, tx, outletId, tabId, ct);
        await tx.CommitAsync(ct);
        return snap;
    }

    public async Task<PartialSplitBarTabResult> PartialSplitSettleBarTabAsync(
        PartialSplitBarTabRequest req,
        CancellationToken ct = default)
    {
        if (req.OrderLineIdsToSettle is null || req.OrderLineIdsToSettle.Count == 0)
        {
            throw new ArgumentException("Select at least one order line to settle.", nameof(req));
        }

        var now = req.OccurredAtUtc ?? DateTimeOffset.UtcNow;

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
                        var cached = JsonSerializer.Deserialize<PartialSplitBarTabResult>(cachedJson)!;
                        return cached with { ReplayedFromIdempotency = true };
                    }
                }

                var snap = await LoadTabSnapshotInTxAsync(conn, tx, req.OutletId, req.TabId, ct);
                if (snap.Status != "OPEN") throw new InvalidOperationException("BAR_TAB_ALREADY_CLOSED");

                var wantedIds = req.OrderLineIdsToSettle.ToHashSet();
                var selectedItems = snap.Items.Where(i => wantedIds.Contains(i.OrderLineId)).ToList();
                if (selectedItems.Count != wantedIds.Count)
                {
                    throw new InvalidOperationException("INVALID_TAB_LINE_SELECTION: Some selected items do not belong to this tab.");
                }
                if (selectedItems.Any(i => i.IsSettled))
                {
                    throw new InvalidOperationException("LINE_ALREADY_SETTLED: Cannot settle an already paid split line.");
                }

                var taxInputs = new List<TaxCalculationLineInput>(selectedItems.Count);
                long foodSub = 0, foodTax = 0, foodGross = 0;
                long liqSub = 0, liqTax = 0, liqGross = 0;

                foreach (var item in selectedItems)
                {
                    var isLiquor = string.Equals(item.TaxProfile, "LIQUOR_VAT", StringComparison.OrdinalIgnoreCase);
                    TaxRuleGroup tg = isLiquor
                        ? new TaxRuleGroup($"LIQUOR-VAT-{item.TaxRateBps}", false, [new("LIQUOR_VAT", $"State Liquor VAT {item.TaxRateBps / 100.0m:0.##}%", item.TaxRateBps)])
                        : new TaxRuleGroup($"FOOD-GST-{item.TaxRateBps}", false, [
                            new("CGST", "CGST", item.TaxRateBps / 2),
                            new("SGST", "SGST", item.TaxRateBps - (item.TaxRateBps / 2))
                        ]);

                    var ti = new TaxCalculationLineInput(item.ItemName, isLiquor ? "2208" : "996331", item.Quantity, item.UnitPriceMinor, 0, false, tg);
                    var comp = JurisdictionTaxEngine.ComputeLine(ti);
                    taxInputs.Add(ti);

                    if (isLiquor)
                    {
                        liqSub += comp.TaxableMinor;
                        liqTax += comp.TaxTotalMinor;
                        liqGross += comp.LineGrossTotalMinor;
                    }
                    else
                    {
                        foodSub += comp.TaxableMinor;
                        foodTax += comp.TaxTotalMinor;
                        foodGross += comp.LineGrossTotalMinor;
                    }
                }

                var combinedGrand = checked(foodGross + liqGross);
                var tendersSum = (req.Tenders ?? Array.Empty<SplitTenderAllocation>()).Sum(t => t.AmountMinor);
                if (tendersSum != combinedGrand)
                {
                    throw new InvalidOperationException($"TENDER_MISMATCH: Selected split total {combinedGrand} != tenders {tendersSum}.");
                }

                var invoice = await _invoiceLedger.IssueClosedInvoiceWithinTxAsync(
                    conn, tx,
                    new IssueInvoiceRequest(req.TenantId, req.OutletId, snap.OrderId, req.ShiftId, req.ActorUserId, req.ActorDeviceId, req.SeriesPrefix, req.JurisdictionPackId, req.CurrencyCode, taxInputs),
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

                foreach (var item in selectedItems)
                {
                    await using var setCmd = new NpgsqlCommand(
                        "INSERT INTO public.bar_tab_line_settlements (order_line_id, tab_id, invoice_id, settled_at_utc) VALUES (@lid, @tid, @iid, @now);",
                        conn, tx);
                    setCmd.Parameters.AddWithValue("lid", item.OrderLineId);
                    setCmd.Parameters.AddWithValue("tid", req.TabId);
                    setCmd.Parameters.AddWithValue("iid", invoice.InvoiceId);
                    setCmd.Parameters.AddWithValue("now", now);
                    await setCmd.ExecuteNonQueryAsync(ct);
                }

                var updatedSnap = await LoadTabSnapshotInTxAsync(conn, tx, req.OutletId, req.TabId, ct);
                if (updatedSnap.Items.All(i => i.IsSettled))
                {
                    await using (var closeTab = new NpgsqlCommand(
                        "UPDATE public.bar_open_tabs SET status = 'CLOSED', closed_at_utc = @now WHERE tab_id = @tid;", conn, tx))
                    {
                        closeTab.Parameters.AddWithValue("now", now);
                        closeTab.Parameters.AddWithValue("tid", req.TabId);
                        await closeTab.ExecuteNonQueryAsync(ct);
                    }
                    await using (var closeOrd = new NpgsqlCommand(
                        "UPDATE public.pos_orders SET status = 'CLOSED' WHERE order_id = @oid;", conn, tx))
                    {
                        closeOrd.Parameters.AddWithValue("oid", snap.OrderId);
                        await closeOrd.ExecuteNonQueryAsync(ct);
                    }
                    updatedSnap = updatedSnap with { Status = "CLOSED" };
                }

                var foodBlock = new DualTaxBlockSummary("FOOD_GST", foodSub, foodTax, foodGross,
                    $"[FOOD GST BLOCK] Sub: {foodSub} | GST: {foodTax} | Total: {foodGross}");
                var liqBlock = new DualTaxBlockSummary("LIQUOR_VAT", liqSub, liqTax, liqGross,
                    $"[LIQUOR VAT BLOCK] Sub: {liqSub} | Excise VAT: {liqTax} | Total: {liqGross}");

                var result = new PartialSplitBarTabResult(updatedSnap, invoice, foodBlock, liqBlock, combinedGrand, false);
                await SaveIdempotencyAsync(conn, tx, req.IdempotencyKey, "BAR_TAB_PARTIAL_SPLIT", invoice.InvoiceId, result, ct);
                await tx.CommitAsync(ct);
                return result;
            }
            catch (PostgresException ex) when (ex.SqlState is "40001" or "40P01" && attempt < maxRetries)
            {
                await tx.RollbackAsync(ct);
            }
        }
    }

    public async Task<IReadOnlyList<BarTabSnapshot>> ListOpenTabsWarningForShiftCloseAsync(Guid outletId, CancellationToken ct = default)
    {
        var openIds = new List<Guid>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var cmd = new NpgsqlCommand(
            "SELECT tab_id FROM public.bar_open_tabs WHERE outlet_id = @oid AND status = 'OPEN' ORDER BY opened_at_utc;", conn, tx))
        {
            cmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) openIds.Add(r.GetGuid(0));
        }

        var list = new List<BarTabSnapshot>(openIds.Count);
        foreach (var id in openIds) list.Add(await LoadTabSnapshotInTxAsync(conn, tx, outletId, id, ct));
        await tx.CommitAsync(ct);
        return list;
    }

    // ==================== 3. CATERING EVENTS, MILESTONES & CYCLE-SCOPED MESS PLANS ====================

    public async Task<Guid> CreateCateringEventAsync(CreateCateringEventRequest req, CancellationToken ct = default)
    {
        if (req.Headcount <= 0) throw new ArgumentOutOfRangeException(nameof(req.Headcount));
        var eventId = UuidV7.NewGuid();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var ins = new NpgsqlCommand(
            "INSERT INTO public.catering_events (event_id, outlet_id, customer_id, event_name, event_date_utc, headcount, quoted_total_minor, status) VALUES (@eid, @oid, @cid, @nm, @dt, @hc, @qt, 'CONFIRMED');",
            conn, tx))
        {
            ins.Parameters.AddWithValue("eid", eventId);
            ins.Parameters.AddWithValue("oid", req.OutletId);
            ins.Parameters.AddWithValue("cid", (object?)req.CustomerId ?? DBNull.Value);
            ins.Parameters.AddWithValue("nm", req.EventName.Trim());
            ins.Parameters.AddWithValue("dt", req.EventDateUtc);
            ins.Parameters.AddWithValue("hc", req.Headcount);
            ins.Parameters.AddWithValue("qt", req.QuotedTotalMinor);
            await ins.ExecuteNonQueryAsync(ct);
        }

        foreach (var dish in req.Dishes ?? Array.Empty<CateringDishSpecInput>())
        {
            await using var insLine = new NpgsqlCommand(
                "INSERT INTO public.catering_event_items (line_id, event_id, outlet_id, menu_item_id, per_guest_qty) VALUES (@lid, @eid, @oid, @mid, @pgq);",
                conn, tx);
            insLine.Parameters.AddWithValue("lid", UuidV7.NewGuid());
            insLine.Parameters.AddWithValue("eid", eventId);
            insLine.Parameters.AddWithValue("oid", req.OutletId);
            insLine.Parameters.AddWithValue("mid", dish.MenuItemId);
            insLine.Parameters.AddWithValue("pgq", dish.PerGuestQty);
            await insLine.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return eventId;
    }

    public async Task<IReadOnlyList<CateringIngredientDemandRow>> PreviewCateringIngredientDemandAsync(
        Guid outletId, Guid eventId, CancellationToken ct = default)
    {
        var list = new List<CateringIngredientDemandRow>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            SELECT si.stock_item_id, si.sku, si.name, si.base_unit,
                   SUM(ce.headcount * cei.per_guest_qty * b.quantity_base_units) AS required_qty,
                   si.current_qty
            FROM public.catering_events ce
            JOIN public.catering_event_items cei ON cei.event_id = ce.event_id
            JOIN public.menu_boms b ON b.menu_item_id = cei.menu_item_id AND b.outlet_id = ce.outlet_id
            JOIN public.stock_items si ON si.stock_item_id = b.stock_item_id AND si.outlet_id = ce.outlet_id
            WHERE ce.outlet_id = @oid AND ce.event_id = @eid
            GROUP BY si.stock_item_id, si.sku, si.name, si.base_unit, si.current_qty
            ORDER BY si.name;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("eid", eventId);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var reqQty = r.GetDecimal(4);
            var curQty = r.GetDecimal(5);
            list.Add(new CateringIngredientDemandRow(
                r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3),
                reqQty, curQty, Math.Max(0m, reqQty - curQty)));
        }
        return list;
    }

    public async Task<CateringEventMilestoneResult> RecordCateringMilestonePaymentAsync(
        Guid idempotencyKey,
        Guid outletId,
        Guid eventId,
        Guid shiftId,
        string milestoneLabel,
        long amountMinor,
        string tenderMode = "CASH",
        DateTimeOffset? occurredAtUtc = null,
        CancellationToken ct = default)
    {
        if (amountMinor <= 0) throw new ArgumentOutOfRangeException(nameof(amountMinor));
        var now = occurredAtUtc ?? DateTimeOffset.UtcNow;
        var mode = tenderMode.Trim().ToUpperInvariant();

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var chk = new NpgsqlCommand("SELECT response_json FROM public.idempotency_ledger WHERE idempotency_key = @k;", conn, tx))
        {
            chk.Parameters.AddWithValue("k", idempotencyKey);
            if (await chk.ExecuteScalarAsync(ct) is string cachedJson)
            {
                var cached = JsonSerializer.Deserialize<CateringEventMilestoneResult>(cachedJson)!;
                return cached with { ReplayedFromIdempotency = true };
            }
        }

        await using (var ens = new NpgsqlCommand("INSERT INTO public.catering_receipt_sequences (outlet_id, series_prefix, last_sequence_no) VALUES (@oid, 'CAT', 0) ON CONFLICT DO NOTHING;", conn, tx))
        {
            ens.Parameters.AddWithValue("oid", outletId);
            await ens.ExecuteNonQueryAsync(ct);
        }

        long seq;
        await using (var nxt = new NpgsqlCommand("UPDATE public.catering_receipt_sequences SET last_sequence_no = last_sequence_no + 1 WHERE outlet_id = @oid RETURNING last_sequence_no;", conn, tx))
        {
            nxt.Parameters.AddWithValue("oid", outletId);
            seq = Convert.ToInt64(await nxt.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
        }

        var receiptNumber = $"CAT-{seq:D6}";
        var milestoneId = UuidV7.NewGuid();

        await using (var ins = new NpgsqlCommand(
            "INSERT INTO public.catering_milestones (milestone_id, event_id, outlet_id, milestone_label, receipt_number, amount_minor, tender_mode, shift_id, idempotency_key, paid_at_utc) VALUES (@mid, @eid, @oid, @lbl, @rn, @amt, @tm, @sid, @ik, @now);",
            conn, tx))
        {
            ins.Parameters.AddWithValue("mid", milestoneId);
            ins.Parameters.AddWithValue("eid", eventId);
            ins.Parameters.AddWithValue("oid", outletId);
            ins.Parameters.AddWithValue("lbl", milestoneLabel.Trim());
            ins.Parameters.AddWithValue("rn", receiptNumber);
            ins.Parameters.AddWithValue("amt", amountMinor);
            ins.Parameters.AddWithValue("tm", mode);
            ins.Parameters.AddWithValue("sid", shiftId);
            ins.Parameters.AddWithValue("ik", idempotencyKey);
            ins.Parameters.AddWithValue("now", now);
            await ins.ExecuteNonQueryAsync(ct);
        }

        await using (var def = new NpgsqlCommand(
            "INSERT INTO public.deferred_revenue_ledger (entry_id, outlet_id, instrument_type, instrument_id, invoice_id, entry_type, amount_minor, idempotency_key, occurred_at_utc, shift_id, tender_mode) VALUES (@eid, @oid, 'CATERING_EVENT', @evid, NULL, 'DEFERRED_ISSUED', @amt, @ik, @now, @sid, @tm);",
            conn, tx))
        {
            def.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            def.Parameters.AddWithValue("oid", outletId);
            def.Parameters.AddWithValue("evid", eventId);
            def.Parameters.AddWithValue("amt", amountMinor);
            def.Parameters.AddWithValue("ik", DeriveKey(idempotencyKey, "CAT-DEF"));
            def.Parameters.AddWithValue("now", now);
            def.Parameters.AddWithValue("sid", shiftId);
            def.Parameters.AddWithValue("tm", mode);
            await def.ExecuteNonQueryAsync(ct);
        }

        long newTotalAdv;
        await using (var upd = new NpgsqlCommand(
            "UPDATE public.catering_events SET advance_collected_minor = advance_collected_minor + @amt WHERE outlet_id = @oid AND event_id = @eid RETURNING advance_collected_minor;",
            conn, tx))
        {
            upd.Parameters.AddWithValue("amt", amountMinor);
            upd.Parameters.AddWithValue("oid", outletId);
            upd.Parameters.AddWithValue("eid", eventId);
            newTotalAdv = Convert.ToInt64(await upd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
        }

        var res = new CateringEventMilestoneResult(milestoneId, eventId, receiptNumber, amountMinor, newTotalAdv, false);
        await SaveIdempotencyAsync(conn, tx, idempotencyKey, "CATERING_MILESTONE", milestoneId, res, ct);
        await tx.CommitAsync(ct);
        return res;
    }

    public async Task<CompleteCateringEventResult> CompleteCateringEventAsync(
        Guid idempotencyKey,
        Guid tenantId,
        Guid outletId,
        Guid eventId,
        Guid shiftId,
        Guid actorUserId,
        Guid actorDeviceId,
        IReadOnlyList<SplitTenderAllocation> balanceTenders,
        int taxRateBps = 500,
        DateTimeOffset? occurredAtUtc = null,
        CancellationToken ct = default)
    {
        var now = occurredAtUtc ?? DateTimeOffset.UtcNow;

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var chk = new NpgsqlCommand("SELECT response_json FROM public.idempotency_ledger WHERE idempotency_key = @k;", conn, tx))
        {
            chk.Parameters.AddWithValue("k", idempotencyKey);
            if (await chk.ExecuteScalarAsync(ct) is string cachedJson)
            {
                var cached = JsonSerializer.Deserialize<CompleteCateringEventResult>(cachedJson)!;
                return cached with { ReplayedFromIdempotency = true };
            }
        }

        string eventName, status;
        long quotedTotal, advCollected;
        await using (var sel = new NpgsqlCommand(
            "SELECT event_name, quoted_total_minor, advance_collected_minor, status FROM public.catering_events WHERE outlet_id = @oid AND event_id = @eid FOR UPDATE;",
            conn, tx))
        {
            sel.Parameters.AddWithValue("oid", outletId);
            sel.Parameters.AddWithValue("eid", eventId);
            await using var r = await sel.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new KeyNotFoundException($"Catering event {eventId} not found.");
            eventName = r.GetString(0);
            quotedTotal = r.GetInt64(1);
            advCollected = r.GetInt64(2);
            status = r.GetString(3);
        }

        if (status == "COMPLETED" || status == "CANCELLED")
            throw new InvalidOperationException($"CATERING_EVENT_TERMINAL: Status is {status}.");

        var tg = taxRateBps == 0
            ? new TaxRuleGroup("ZERO", false, Array.Empty<TaxComponentRule>())
            : new TaxRuleGroup($"GST-{taxRateBps}", false, [new("CGST", "CGST", taxRateBps / 2), new("SGST", "SGST", taxRateBps - (taxRateBps / 2))]);
        var taxInputs = new[] { new TaxCalculationLineInput($"Catering Package: {eventName}", "996331", 1, quotedTotal, 0, true, tg) };
        var computed = JurisdictionTaxEngine.ComputeLine(taxInputs[0]);

        var balanceDue = checked(computed.LineGrossTotalMinor - Math.Min(advCollected, computed.LineGrossTotalMinor));
        var balanceSum = (balanceTenders ?? Array.Empty<SplitTenderAllocation>()).Sum(t => t.AmountMinor);
        if (balanceSum != balanceDue)
            throw new InvalidOperationException($"CATERING_BALANCE_MISMATCH: Expected {balanceDue}, tenders summed {balanceSum}.");

        var orderId = UuidV7.NewGuid();
        await using (var insOrd = new NpgsqlCommand(
            "INSERT INTO public.pos_orders (order_id, outlet_id, order_number, table_id, channel, status, subtotal_minor, tax_total_minor, grand_total_minor) VALUES (@oid, @out, @num, NULL, 'CATERING_EVENT', 'CLOSED', @sub, @tax, @grand);",
            conn, tx))
        {
            insOrd.Parameters.AddWithValue("oid", orderId);
            insOrd.Parameters.AddWithValue("out", outletId);
            insOrd.Parameters.AddWithValue("num", $"EV-{now:yyyyMMdd}-{orderId.ToString("N")[..5].ToUpperInvariant()}");
            insOrd.Parameters.AddWithValue("sub", computed.TaxableMinor);
            insOrd.Parameters.AddWithValue("tax", computed.TaxTotalMinor);
            insOrd.Parameters.AddWithValue("grand", computed.LineGrossTotalMinor);
            await insOrd.ExecuteNonQueryAsync(ct);
        }

        var invoice = await _invoiceLedger.IssueClosedInvoiceWithinTxAsync(
            conn, tx,
            new IssueInvoiceRequest(tenantId, outletId, orderId, shiftId, actorUserId, actorDeviceId, "INV", "IN-GST-DPDP", "INR", taxInputs),
            ct);

        if (advCollected > 0)
        {
            await using (var ap = new NpgsqlCommand(
                "INSERT INTO public.payments (payment_id, outlet_id, invoice_id, shift_id, tender_mode, amount_minor, gateway_reference, masked_last4) VALUES (@pid, @oid, @iid, @sid, 'CATERING_ADVANCE_APPLIED', @amt, 'MILESTONES', NULL);",
                conn, tx))
            {
                ap.Parameters.AddWithValue("pid", UuidV7.NewGuid());
                ap.Parameters.AddWithValue("oid", outletId);
                ap.Parameters.AddWithValue("iid", invoice.InvoiceId);
                ap.Parameters.AddWithValue("sid", shiftId);
                ap.Parameters.AddWithValue("amt", Math.Min(advCollected, computed.LineGrossTotalMinor));
                await ap.ExecuteNonQueryAsync(ct);
            }

            await using (var real = new NpgsqlCommand(
                "INSERT INTO public.deferred_revenue_ledger (entry_id, outlet_id, instrument_type, instrument_id, invoice_id, entry_type, amount_minor, idempotency_key, occurred_at_utc, shift_id, tender_mode) VALUES (@eid, @oid, 'CATERING_EVENT', @evid, @iid, 'REALIZED_REDEEMED', @amt, @ik, @now, @sid, 'CASH');",
                conn, tx))
            {
                real.Parameters.AddWithValue("eid", UuidV7.NewGuid());
                real.Parameters.AddWithValue("oid", outletId);
                real.Parameters.AddWithValue("evid", eventId);
                real.Parameters.AddWithValue("iid", invoice.InvoiceId);
                real.Parameters.AddWithValue("amt", advCollected);
                real.Parameters.AddWithValue("ik", DeriveKey(idempotencyKey, "CAT-REAL"));
                real.Parameters.AddWithValue("now", now);
                real.Parameters.AddWithValue("sid", shiftId);
                await real.ExecuteNonQueryAsync(ct);
            }
        }

        foreach (var bt in balanceTenders ?? Array.Empty<SplitTenderAllocation>())
        {
            if (bt.AmountMinor <= 0) continue;
            await using var p = new NpgsqlCommand(
                "INSERT INTO public.payments (payment_id, outlet_id, invoice_id, shift_id, tender_mode, amount_minor, gateway_reference, masked_last4) VALUES (@pid, @oid, @iid, @sid, @m, @a, @g, @l4);",
                conn, tx);
            p.Parameters.AddWithValue("pid", UuidV7.NewGuid());
            p.Parameters.AddWithValue("oid", outletId);
            p.Parameters.AddWithValue("iid", invoice.InvoiceId);
            p.Parameters.AddWithValue("sid", shiftId);
            p.Parameters.AddWithValue("m", bt.TenderMode.Trim().ToUpperInvariant());
            p.Parameters.AddWithValue("a", bt.AmountMinor);
            p.Parameters.AddWithValue("g", bt.GatewayRef ?? string.Empty);
            p.Parameters.AddWithValue("l4", (object?)bt.MaskedLast4 ?? DBNull.Value);
            await p.ExecuteNonQueryAsync(ct);
        }

        await using (var updEv = new NpgsqlCommand(
            "UPDATE public.catering_events SET status = 'COMPLETED', final_invoice_id = @iid WHERE event_id = @eid;", conn, tx))
        {
            updEv.Parameters.AddWithValue("iid", invoice.InvoiceId);
            updEv.Parameters.AddWithValue("eid", eventId);
            await updEv.ExecuteNonQueryAsync(ct);
        }

        var result = new CompleteCateringEventResult(eventId, invoice, advCollected, balanceSum, false);
        await SaveIdempotencyAsync(conn, tx, idempotencyKey, "CATERING_EVENT_COMPLETE", eventId, result, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<MealPackState> IssueMessCyclePlanAsync(
        Guid idempotencyKey,
        Guid outletId,
        string packCode,
        string packName,
        int totalMeals,
        long purchasePriceMinor,
        int validDaysCycle = 45,
        Guid? customerId = null,
        string? customerPhoneRaw = null,
        Guid? shiftId = null,
        string tenderMode = "CASH",
        CancellationToken ct = default)
    {
        if (validDaysCycle <= 0) throw new ArgumentOutOfRangeException(nameof(validDaysCycle));
        var direct = new DirectOrderingAndPrepaidService(_connectionString);
        var pack = await direct.IssueMealPackAsync(idempotencyKey, outletId, packCode, packName, totalMeals, purchasePriceMinor, customerId, ct, shiftId, tenderMode);

        var validUntil = DateTimeOffset.UtcNow.AddDays(validDaysCycle);
        var phoneHash = string.IsNullOrWhiteSpace(customerPhoneRaw) ? null : ComputePhoneSha256(customerPhoneRaw);

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var uPack = new NpgsqlCommand(
            "UPDATE public.prepaid_meal_packs SET valid_until_utc = @vu, phone_hash_sha256 = @ph WHERE pack_id = @pid;", conn);
        uPack.Parameters.AddWithValue("vu", validUntil);
        uPack.Parameters.Add(new NpgsqlParameter("ph", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)phoneHash ?? DBNull.Value });
        uPack.Parameters.AddWithValue("pid", pack.PackId);
        await uPack.ExecuteNonQueryAsync(ct);

        return pack;
    }

    public async Task<MessSubscriptionCheckInResult> CheckInMessPlanByQrOrPhoneAsync(
        Guid idempotencyKey,
        Guid outletId,
        string? qrPackCode,
        string? customerPhoneRaw,
        DateTimeOffset? checkInUtc = null,
        CancellationToken ct = default)
    {
        var now = checkInUtc ?? DateTimeOffset.UtcNow;
        var checkedByPhone = false;
        string resolvedPackCode;
        DateTimeOffset? validUntil;

        await using (var conn = new NpgsqlConnection(_connectionString))
        {
            await conn.OpenAsync(ct);
            NpgsqlCommand findCmd;
            if (!string.IsNullOrWhiteSpace(qrPackCode))
            {
                findCmd = new NpgsqlCommand(
                    "SELECT pack_code, valid_until_utc FROM public.prepaid_meal_packs WHERE outlet_id = @oid AND pack_code = @pc AND status = 'ACTIVE' LIMIT 1;",
                    conn);
                findCmd.Parameters.AddWithValue("oid", outletId);
                findCmd.Parameters.AddWithValue("pc", qrPackCode.Trim().ToUpperInvariant());
            }
            else if (!string.IsNullOrWhiteSpace(customerPhoneRaw))
            {
                checkedByPhone = true;
                var hash = ComputePhoneSha256(customerPhoneRaw);
                findCmd = new NpgsqlCommand(
                    "SELECT pack_code, valid_until_utc FROM public.prepaid_meal_packs WHERE outlet_id = @oid AND phone_hash_sha256 = @ph AND status = 'ACTIVE' ORDER BY issued_at_utc DESC LIMIT 1;",
                    conn);
                findCmd.Parameters.AddWithValue("oid", outletId);
                findCmd.Parameters.AddWithValue("ph", hash);
            }
            else
            {
                throw new ArgumentException("Provide either QR packCode or customerPhoneRaw to check in.");
            }

            await using (findCmd)
            await using (var r = await findCmd.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) throw new InvalidOperationException("MEAL_PLAN_NOT_FOUND_OR_DEPLETED");
                resolvedPackCode = r.GetString(0);
                validUntil = r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1);
            }
        }

        if (validUntil.HasValue && now > validUntil.Value)
        {
            throw new InvalidOperationException($"MEAL_PLAN_EXPIRED: Subscription '{resolvedPackCode}' expired on {validUntil.Value:yyyy-MM-dd}.");
        }

        var direct = new DirectOrderingAndPrepaidService(_connectionString);
        var updated = await direct.RedeemMealPackMealsAsync(idempotencyKey, outletId, resolvedPackCode, 1, null, ct);
        return new MessSubscriptionCheckInResult(updated.PackId, updated.PackCode, updated.PackName, updated.RemainingMeals, validUntil, checkedByPhone);
    }

    // ==================== PRIVATE HELPERS ====================

    private static async Task DeductLiquorRecipesInTxAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid outletId, Guid orderId,
        Guid menuItemId, int itemQty, Guid rootKey, DateTimeOffset now, CancellationToken ct)
    {
        var recipes = new List<(Guid StockItemId, int TotalMlNeeded)>();
        await using (var recCmd = new NpgsqlCommand(
            "SELECT stock_item_id, pour_ml FROM public.menu_item_liquor_recipes WHERE outlet_id = @oid AND menu_item_id = @mid;",
            conn, tx))
        {
            recCmd.Parameters.AddWithValue("oid", outletId);
            recCmd.Parameters.AddWithValue("mid", menuItemId);
            await using var r = await recCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) recipes.Add((r.GetGuid(0), checked(r.GetInt32(1) * itemQty)));
        }

        foreach (var (stockItemId, mlNeededTotal) in recipes)
        {
            var remainingToDeduct = mlNeededTotal;
            var candidates = new List<(Guid BottleId, int RemainingMl, string State)>();
            await using (var bCmd = new NpgsqlCommand(
                """
                SELECT bottle_id, remaining_ml, bottle_state
                FROM public.liquor_bottles
                WHERE outlet_id = @oid AND stock_item_id = @sid AND bottle_state IN ('OPEN', 'SEALED') AND remaining_ml > 0
                ORDER BY CASE bottle_state WHEN 'OPEN' THEN 0 ELSE 1 END,
                         expires_at_utc ASC NULLS LAST, received_at_utc ASC
                FOR UPDATE;
                """,
                conn, tx))
            {
                bCmd.Parameters.AddWithValue("oid", outletId);
                bCmd.Parameters.AddWithValue("sid", stockItemId);
                await using var br = await bCmd.ExecuteReaderAsync(ct);
                while (await br.ReadAsync(ct)) candidates.Add((br.GetGuid(0), br.GetInt32(1), br.GetString(2)));
            }

            foreach (var b in candidates)
            {
                if (remainingToDeduct <= 0) break;
                var take = Math.Min(remainingToDeduct, b.RemainingMl);
                var afterMl = b.RemainingMl - take;
                var nextState = afterMl == 0 ? "EMPTY" : "OPEN";

                await using (var uCmd = new NpgsqlCommand(
                    """
                    UPDATE public.liquor_bottles
                    SET remaining_ml = @after,
                        bottle_state = @st,
                        opened_at_utc = COALESCE(opened_at_utc, @now),
                        emptied_at_utc = CASE WHEN @after = 0 THEN @now ELSE NULL END
                    WHERE bottle_id = @bid;
                    """,
                    conn, tx))
                {
                    uCmd.Parameters.AddWithValue("after", afterMl);
                    uCmd.Parameters.AddWithValue("st", nextState);
                    uCmd.Parameters.AddWithValue("now", now);
                    uCmd.Parameters.AddWithValue("bid", b.BottleId);
                    await uCmd.ExecuteNonQueryAsync(ct);
                }

                await using (var mCmd = new NpgsqlCommand(
                    "INSERT INTO public.liquor_pour_movements (movement_id, outlet_id, bottle_id, order_id, pour_type, delta_ml, balance_after_ml, reason, idempotency_key, occurred_at_utc) VALUES (@mid, @oid, @bid, @ord, 'PEG_SALE', @dlt, @bal, 'BAR_TAB_POUR', @ik, @now);",
                    conn, tx))
                {
                    mCmd.Parameters.AddWithValue("mid", UuidV7.NewGuid());
                    mCmd.Parameters.AddWithValue("oid", outletId);
                    mCmd.Parameters.AddWithValue("bid", b.BottleId);
                    mCmd.Parameters.AddWithValue("ord", orderId);
                    mCmd.Parameters.AddWithValue("dlt", -take);
                    mCmd.Parameters.AddWithValue("bal", afterMl);
                    mCmd.Parameters.AddWithValue("ik", rootKey);
                    mCmd.Parameters.AddWithValue("now", now);
                    await mCmd.ExecuteNonQueryAsync(ct);
                }

                remainingToDeduct -= take;
            }

            if (remainingToDeduct > 0)
            {
                throw new InvalidOperationException($"INSUFFICIENT_LIQUOR_STOCK: Needed {mlNeededTotal}ml for stock {stockItemId}, short by {remainingToDeduct}ml.");
            }
        }
    }

    private static async Task<BarTabSnapshot> LoadTabSnapshotInTxAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid outletId, Guid tabId, CancellationToken ct)
    {
        Guid orderId;
        Guid? tableId;
        string label, status;
        string? guestName;
        await using (var hdr = new NpgsqlCommand(
            "SELECT tab_label, guest_name, dining_table_id, order_id, status FROM public.bar_open_tabs WHERE outlet_id = @oid AND tab_id = @tid;",
            conn, tx))
        {
            hdr.Parameters.AddWithValue("oid", outletId);
            hdr.Parameters.AddWithValue("tid", tabId);
            await using var hr = await hdr.ExecuteReaderAsync(ct);
            if (!await hr.ReadAsync(ct)) throw new KeyNotFoundException($"Bar tab {tabId} not found.");
            label = hr.GetString(0);
            guestName = hr.IsDBNull(1) ? null : hr.GetString(1);
            tableId = hr.IsDBNull(2) ? null : hr.GetGuid(2);
            orderId = hr.GetGuid(3);
            status = hr.GetString(4);
        }

        var items = new List<BarTabItemSnapshot>();
        await using (var lCmd = new NpgsqlCommand(
            """
            SELECT l.order_line_id, l.item_id, l.item_name_snapshot, l.quantity, l.unit_price_minor, l.tax_rate_bps,
                   COALESCE(l.modifier_snapshot_json->>'taxProfile', 'FOOD_GST'),
                   EXISTS (SELECT 1 FROM public.bar_tab_line_settlements s WHERE s.order_line_id = l.order_line_id)
            FROM public.pos_order_lines l
            WHERE l.order_id = @oid
            ORDER BY l.order_line_id;
            """,
            conn, tx))
        {
            lCmd.Parameters.AddWithValue("oid", orderId);
            await using var lr = await lCmd.ExecuteReaderAsync(ct);
            while (await lr.ReadAsync(ct))
            {
                items.Add(new BarTabItemSnapshot(
                    lr.GetGuid(0), lr.GetGuid(1), lr.GetString(2), lr.GetInt32(3),
                    lr.GetInt64(4), lr.GetInt32(5), lr.GetString(6), lr.GetBoolean(7)));
            }
        }

        return new BarTabSnapshot(tabId, outletId, label, guestName, tableId, orderId, status, items);
    }

    private static string ComputePhoneSha256(string phoneRaw)
    {
        var norm = new string((phoneRaw ?? string.Empty).Where(char.IsDigit).ToArray());
        if (norm.Length > 10) norm = norm[^10..];
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(norm)));
    }

    private static async Task InsertAuditAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid tenantId, Guid outletId, Guid userId, Guid deviceId,
        string action, string resourceId, object details, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO public.audit_events (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json) VALUES (@eid, @tid, @oid, @uid, @did, @act, 'BarLiquor', @rid, @det::jsonb);",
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
