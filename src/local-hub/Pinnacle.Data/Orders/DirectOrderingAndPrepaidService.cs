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
using Pinnacle.Hal.Contracts;
using Pinnacle.Hal.EscPos;
using Pinnacle.Security.Privacy;

namespace Pinnacle.Data.Orders;

public interface IHyperlocalRiderProvider
{
    string ProviderId { get; }
    Task<string> DispatchRiderTaskAsync(string orderNumber, string pickupOutletCode, string maskedDestination, CancellationToken ct = default);
}

public sealed class SimulatedHyperlocalRiderAdapter : IHyperlocalRiderProvider
{
    public string ProviderId { get; }
    public SimulatedHyperlocalRiderAdapter(string providerId) => ProviderId = providerId;

    public Task<string> DispatchRiderTaskAsync(string orderNumber, string pickupOutletCode, string maskedDestination, CancellationToken ct = default)
    {
        var taskId = $"{ProviderId}-TSK-{UuidV7.NewGuid():N}"[..20];
        return Task.FromResult(taskId);
    }
}

public sealed record DirectStorefrontItem(
    Guid ItemId,
    string Sku,
    string Name,
    string Category,
    long EffectivePriceMinor,
    int TaxRateBps,
    string HsnSacCode,
    string KitchenStation);

public sealed record DirectWebOrderLineInput(Guid ItemId, int Quantity);

public sealed record DirectWebOrderPlaceRequest(
    Guid IdempotencyKey,
    Guid OutletId,
    string FulfillmentMode,
    string CustomerPhone,
    string? DeliveryAddress,
    string RiderProvider,
    IReadOnlyList<DirectWebOrderLineInput> Lines);

public sealed record DirectWebOrderResult(
    Guid DirectOrderId,
    Guid PosOrderId,
    string OrderNumber,
    string FulfillmentMode,
    string RiderProvider,
    string? ExternalRiderTaskId,
    string RiderStatus,
    long GrandTotalMinor,
    bool ReplayedFromIdempotency);

public sealed record GiftCardState(
    Guid CardId,
    string CardCode,
    long InitialValueMinor,
    long RemainingBalanceMinor,
    string Status);

public sealed record MealPackState(
    Guid PackId,
    string PackCode,
    string PackName,
    int TotalMeals,
    int RemainingMeals,
    long PurchasePriceMinor,
    string Status);

public sealed record DeferredRevenueReconciliation(
    long TotalDeferredIssuedMinor,
    long TotalRealizedRedeemedMinor,
    long UnredeemedLiabilityRemainingMinor);

public sealed record SandboxTrainingOrderLine(string ItemName, int Quantity, long UnitPriceMinor, int TaxRateBps = 500);

public sealed record SandboxTrainingOrderResult(
    Guid SandboxOrderId,
    int KotNumber,
    string TableLabel,
    long SubtotalMinor,
    long TaxMinor,
    long GrandTotalMinor,
    string ReceiptBanner,
    string EscPosPreviewText);

public sealed record EffectiveModuleState(
    string ModuleKey,
    bool AdminApproved,
    bool ManagerEnabledLocally,
    bool EffectiveEnabled);

/// <summary>
/// Phase 3 (#17, #19, #20, #21): Commission-Free Direct Ordering &amp; Hyperlocal Rider Dispatch,
/// Gift Cards &amp; Meal Packs (Deferred vs Realized Revenue), Isolated Staff Training Sandbox,
/// and Admin-Scoped Manager Local Feature Self-Toggles.
/// </summary>
public sealed class DirectOrderingAndPrepaidService
{
    private readonly string _connectionString;
    private readonly Dictionary<string, IHyperlocalRiderProvider> _riders;

    public DirectOrderingAndPrepaidService(string connectionString, IEnumerable<IHyperlocalRiderProvider>? riderProviders = null)
    {
        _connectionString = connectionString;
        _riders = new Dictionary<string, IHyperlocalRiderProvider>(StringComparer.OrdinalIgnoreCase);
        foreach (var rp in riderProviders ?? new IHyperlocalRiderProvider[]
        {
            new SimulatedHyperlocalRiderAdapter("PORTER"),
            new SimulatedHyperlocalRiderAdapter("SHADOWFAX"),
            new SimulatedHyperlocalRiderAdapter("ONDC_LOGISTICS"),
            new SimulatedHyperlocalRiderAdapter("SELF")
        })
        {
            _riders[rp.ProviderId] = rp;
        }
    }

    public async Task<IReadOnlyList<DirectStorefrontItem>> GetDirectStorefrontMenuAsync(
        Guid outletId,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        var list = new List<DirectStorefrontItem>();
        await using var cmd = new NpgsqlCommand(
            """
            SELECT m.item_id, m.sku, m.name_guest_lang, COALESCE(c.name_guest_lang, 'Mains'),
                   COALESCE(cp.price_minor, m.base_price_minor) AS effective_price,
                   m.tax_group_id, m.hsn_sac_code, m.kitchen_station_id
            FROM public.menu_items m
            LEFT JOIN public.menu_categories c ON c.category_id = m.category_id
            LEFT JOIN public.menu_channel_prices cp
                   ON cp.item_id = m.item_id AND cp.outlet_id = m.outlet_id AND cp.channel_code = 'DIRECT_WEB'
            WHERE m.outlet_id = @oid
              AND m.is_available = TRUE
              AND COALESCE(cp.is_available, TRUE) = TRUE
            ORDER BY 4, m.name_guest_lang;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var taxGroup = r.GetString(5);
            var taxBps = taxGroup.Contains("18", StringComparison.Ordinal) ? 1800
                : taxGroup.Contains("12", StringComparison.Ordinal) ? 1200
                : 500;
            list.Add(new DirectStorefrontItem(
                r.GetGuid(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.GetInt64(4),
                taxBps,
                r.GetString(6),
                r.GetString(7)));
        }
        return list;
    }

    public async Task<DirectWebOrderResult> PlaceDirectWebOrderAsync(
        DirectWebOrderPlaceRequest req,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using (var dup = new NpgsqlCommand(
            """
            SELECT direct_order_id, pos_order_id, order_number, fulfillment_mode, rider_provider, external_rider_task_id, rider_status, grand_total_minor
            FROM public.direct_web_orders
            WHERE idempotency_key = @ik;
            """,
            conn))
        {
            dup.Parameters.AddWithValue("ik", req.IdempotencyKey);
            await using var dr = await dup.ExecuteReaderAsync(ct);
            if (await dr.ReadAsync(ct))
            {
                return new DirectWebOrderResult(
                    dr.GetGuid(0),
                    dr.GetGuid(1),
                    dr.GetString(2),
                    dr.GetString(3),
                    dr.GetString(4),
                    dr.IsDBNull(5) ? null : dr.GetString(5),
                    dr.GetString(6),
                    dr.GetInt64(7),
                    true);
            }
        }

        var available = (await GetDirectStorefrontMenuAsync(req.OutletId, ct)).ToDictionary(i => i.ItemId);
        var computed = new List<(DirectStorefrontItem Item, int Qty, long LineTaxable, long LineTax, long LineTotal)>();
        foreach (var l in req.Lines)
        {
            if (l.Quantity <= 0) throw new InvalidOperationException("INVALID_DIRECT_ORDER_QTY");
            if (!available.TryGetValue(l.ItemId, out var item))
            {
                throw new InvalidOperationException($"ITEM_AUTO_86_UNAVAILABLE: Item {l.ItemId} is unavailable or out of stock.");
            }
            var taxRule = new TaxRuleGroup("GST", false, new[]
            {
                new TaxComponentRule("CGST", "CGST", item.TaxRateBps / 2),
                new TaxComponentRule("SGST", "SGST", item.TaxRateBps - (item.TaxRateBps / 2))
            });
            var calc = JurisdictionTaxEngine.ComputeLine(new TaxCalculationLineInput(item.Name, item.HsnSacCode, l.Quantity, item.EffectivePriceMinor, 0, false, taxRule));
            computed.Add((item, l.Quantity, calc.TaxableMinor, calc.TaxTotalMinor, calc.LineGrossTotalMinor));
        }

        var sub = computed.Sum(c => c.LineTaxable);
        var tax = computed.Sum(c => c.LineTax);
        var grand = computed.Sum(c => c.LineTotal);
        var posOrderId = UuidV7.NewGuid();
        var directId = UuidV7.NewGuid();
        var orderNumber = $"DIR-{DateTimeOffset.UtcNow:yyyyMMdd}-{posOrderId.ToString("N")[..6].ToUpperInvariant()}";

        var maskedPhone = PiiMasker.MaskPhone(req.CustomerPhone);
        var maskedAddr = string.IsNullOrWhiteSpace(req.DeliveryAddress)
            ? null
            : PiiMasker.MaskName(req.DeliveryAddress);
        var providerKey = string.IsNullOrWhiteSpace(req.RiderProvider) ? "SELF" : req.RiderProvider.ToUpperInvariant();
        string? riderTaskId = null;
        var riderStatus = "PENDING_ASSIGNMENT";
        if (string.Equals(req.FulfillmentMode, "DELIVERY", StringComparison.OrdinalIgnoreCase) &&
            _riders.TryGetValue(providerKey, out var riderAdapter))
        {
            riderTaskId = await riderAdapter.DispatchRiderTaskAsync(orderNumber, req.OutletId.ToString("N")[..6], maskedAddr ?? maskedPhone, ct);
            riderStatus = providerKey == "SELF" ? "SELF_COURIER_ASSIGNED" : "RIDER_DISPATCHED";
        }

        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await using (var pCmd = new NpgsqlCommand(
            """
            INSERT INTO public.pos_orders (order_id, outlet_id, order_number, table_id, channel, status, subtotal_minor, tax_total_minor, grand_total_minor)
            VALUES (@oid, @out, @num, NULL, 'DIRECT_WEB', 'OPEN', @sub, @tax, @gt);
            """,
            conn,
            tx))
        {
            pCmd.Parameters.AddWithValue("oid", posOrderId);
            pCmd.Parameters.AddWithValue("out", req.OutletId);
            pCmd.Parameters.AddWithValue("num", orderNumber);
            pCmd.Parameters.AddWithValue("sub", sub);
            pCmd.Parameters.AddWithValue("tax", tax);
            pCmd.Parameters.AddWithValue("gt", grand);
            await pCmd.ExecuteNonQueryAsync(ct);
        }

        foreach (var c in computed)
        {
            await using var lCmd = new NpgsqlCommand(
                """
                INSERT INTO public.pos_order_lines (
                    order_line_id, order_id, item_id, item_name_snapshot, quantity, unit_price_minor, tax_rate_bps,
                    hsn_sac_code, modifier_snapshot_json, kitchen_station_id, kot_fired)
                VALUES (@lid, @oid, @iid, @name, @qty, @pr, @rate, @hsn, '[]'::jsonb, @st, FALSE);
                """,
                conn,
                tx);
            lCmd.Parameters.AddWithValue("lid", UuidV7.NewGuid());
            lCmd.Parameters.AddWithValue("oid", posOrderId);
            lCmd.Parameters.AddWithValue("iid", c.Item.ItemId);
            lCmd.Parameters.AddWithValue("name", c.Item.Name);
            lCmd.Parameters.AddWithValue("qty", c.Qty);
            lCmd.Parameters.AddWithValue("pr", c.Item.EffectivePriceMinor);
            lCmd.Parameters.AddWithValue("rate", c.Item.TaxRateBps);
            lCmd.Parameters.AddWithValue("hsn", c.Item.HsnSacCode);
            lCmd.Parameters.AddWithValue("st", c.Item.KitchenStation);
            await lCmd.ExecuteNonQueryAsync(ct);
        }

        await using (var dCmd = new NpgsqlCommand(
            """
            INSERT INTO public.direct_web_orders (
                direct_order_id, outlet_id, pos_order_id, order_number, fulfillment_mode, customer_phone_masked,
                delivery_address_masked, rider_provider, external_rider_task_id, rider_status, grand_total_minor, idempotency_key)
            VALUES (@did, @out, @poid, @num, @fm, @ph, @addr, @rp, @rtid, @rst, @gt, @ik);
            """,
            conn,
            tx))
        {
            dCmd.Parameters.AddWithValue("did", directId);
            dCmd.Parameters.AddWithValue("out", req.OutletId);
            dCmd.Parameters.AddWithValue("poid", posOrderId);
            dCmd.Parameters.AddWithValue("num", orderNumber);
            dCmd.Parameters.AddWithValue("fm", req.FulfillmentMode.ToUpperInvariant());
            dCmd.Parameters.AddWithValue("ph", maskedPhone);
            dCmd.Parameters.AddWithValue("addr", (object?)maskedAddr ?? DBNull.Value);
            dCmd.Parameters.AddWithValue("rp", providerKey);
            dCmd.Parameters.AddWithValue("rtid", (object?)riderTaskId ?? DBNull.Value);
            dCmd.Parameters.AddWithValue("rst", riderStatus);
            dCmd.Parameters.AddWithValue("gt", grand);
            dCmd.Parameters.AddWithValue("ik", req.IdempotencyKey);
            await dCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new DirectWebOrderResult(directId, posOrderId, orderNumber, req.FulfillmentMode.ToUpperInvariant(), providerKey, riderTaskId, riderStatus, grand, false);
    }

    public async Task<GiftCardState> IssueGiftCardAsync(
        Guid idempotencyKey,
        Guid outletId,
        string cardCode,
        long initialValueMinor,
        Guid? customerId = null,
        CancellationToken ct = default)
    {
        if (initialValueMinor <= 0) throw new InvalidOperationException("GIFT_CARD_VALUE_INVALID");
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        var cardId = UuidV7.NewGuid();
        await using (var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.gift_cards (card_id, outlet_id, card_code, customer_id, initial_value_minor, remaining_balance_minor, status)
            VALUES (@id, @oid, @code, @cid, @val, @val, 'ACTIVE');
            """,
            conn,
            tx))
        {
            cmd.Parameters.AddWithValue("id", cardId);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("code", cardCode.ToUpperInvariant());
            cmd.Parameters.AddWithValue("cid", (object?)customerId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("val", initialValueMinor);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await using (var def = new NpgsqlCommand(
            """
            INSERT INTO public.deferred_revenue_ledger (
                entry_id, outlet_id, instrument_type, instrument_id, invoice_id, entry_type, amount_minor, idempotency_key)
            VALUES (@eid, @oid, 'GIFT_CARD', @cid, NULL, 'DEFERRED_ISSUED', @amt, @ik);
            """,
            conn,
            tx))
        {
            def.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            def.Parameters.AddWithValue("oid", outletId);
            def.Parameters.AddWithValue("cid", cardId);
            def.Parameters.AddWithValue("amt", initialValueMinor);
            def.Parameters.AddWithValue("ik", idempotencyKey);
            await def.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new GiftCardState(cardId, cardCode.ToUpperInvariant(), initialValueMinor, initialValueMinor, "ACTIVE");
    }

    public async Task<GiftCardState> RedeemGiftCardAsync(
        Guid idempotencyKey,
        Guid outletId,
        string cardCode,
        long redeemAmountMinor,
        Guid? invoiceId = null,
        CancellationToken ct = default)
    {
        if (redeemAmountMinor <= 0) throw new InvalidOperationException("GIFT_CARD_REDEEM_AMOUNT_INVALID");
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        Guid cardId;
        long initVal;
        long remVal;
        await using (var sel = new NpgsqlCommand(
            """
            SELECT card_id, initial_value_minor, remaining_balance_minor
            FROM public.gift_cards
            WHERE outlet_id = @oid AND card_code = @code AND status = 'ACTIVE'
            FOR UPDATE;
            """,
            conn,
            tx))
        {
            sel.Parameters.AddWithValue("oid", outletId);
            sel.Parameters.AddWithValue("code", cardCode.ToUpperInvariant());
            await using var r = await sel.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
            {
                await tx.RollbackAsync(ct);
                throw new InvalidOperationException("GIFT_CARD_NOT_FOUND_OR_INACTIVE");
            }
            cardId = r.GetGuid(0);
            initVal = r.GetInt64(1);
            remVal = r.GetInt64(2);
        }

        if (remVal < redeemAmountMinor)
        {
            await tx.RollbackAsync(ct);
            throw new InvalidOperationException($"GIFT_CARD_INSUFFICIENT_BALANCE: Remaining {remVal} < {redeemAmountMinor}.");
        }

        var nextRem = remVal - redeemAmountMinor;
        var nextStatus = nextRem == 0 ? "DEPLETED" : "ACTIVE";
        await using (var up = new NpgsqlCommand(
            "UPDATE public.gift_cards SET remaining_balance_minor = @rem, status = @st WHERE card_id = @cid;",
            conn,
            tx))
        {
            up.Parameters.AddWithValue("rem", nextRem);
            up.Parameters.AddWithValue("st", nextStatus);
            up.Parameters.AddWithValue("cid", cardId);
            await up.ExecuteNonQueryAsync(ct);
        }

        await using (var def = new NpgsqlCommand(
            """
            INSERT INTO public.deferred_revenue_ledger (
                entry_id, outlet_id, instrument_type, instrument_id, invoice_id, entry_type, amount_minor, idempotency_key)
            VALUES (@eid, @oid, 'GIFT_CARD', @cid, @iid, 'REALIZED_REDEEMED', @amt, @ik);
            """,
            conn,
            tx))
        {
            def.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            def.Parameters.AddWithValue("oid", outletId);
            def.Parameters.AddWithValue("cid", cardId);
            def.Parameters.AddWithValue("iid", (object?)invoiceId ?? DBNull.Value);
            def.Parameters.AddWithValue("amt", redeemAmountMinor);
            def.Parameters.AddWithValue("ik", idempotencyKey);
            await def.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new GiftCardState(cardId, cardCode.ToUpperInvariant(), initVal, nextRem, nextStatus);
    }

    public async Task<MealPackState> IssueMealPackAsync(
        Guid idempotencyKey,
        Guid outletId,
        string packCode,
        string packName,
        int totalMeals,
        long purchasePriceMinor,
        Guid? customerId = null,
        CancellationToken ct = default,
        Guid? shiftId = null,
        string tenderMode = "CASH")
    {
        if (totalMeals <= 0 || purchasePriceMinor <= 0) throw new InvalidOperationException("MEAL_PACK_PARAMS_INVALID");
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        var packId = UuidV7.NewGuid();
        await using (var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.prepaid_meal_packs (
                pack_id, outlet_id, pack_code, customer_id, pack_name, total_meals, remaining_meals, purchase_price_minor, status)
            VALUES (@id, @oid, @code, @cid, @name, @tot, @tot, @pr, 'ACTIVE');
            """,
            conn,
            tx))
        {
            cmd.Parameters.AddWithValue("id", packId);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("code", packCode.ToUpperInvariant());
            cmd.Parameters.AddWithValue("cid", (object?)customerId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("name", packName);
            cmd.Parameters.AddWithValue("tot", totalMeals);
            cmd.Parameters.AddWithValue("pr", purchasePriceMinor);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await using (var def = new NpgsqlCommand(
            """
            INSERT INTO public.deferred_revenue_ledger (
                entry_id, outlet_id, instrument_type, instrument_id, invoice_id, entry_type, amount_minor, idempotency_key, shift_id, tender_mode)
            VALUES (@eid, @oid, 'MEAL_PACK', @pid, NULL, 'DEFERRED_ISSUED', @amt, @ik, @sid, @tm);
            """,
            conn,
            tx))
        {
            def.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            def.Parameters.AddWithValue("oid", outletId);
            def.Parameters.AddWithValue("pid", packId);
            def.Parameters.AddWithValue("amt", purchasePriceMinor);
            def.Parameters.AddWithValue("ik", idempotencyKey);
            def.Parameters.Add(new NpgsqlParameter("sid", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)shiftId ?? DBNull.Value });
            def.Parameters.AddWithValue("tm", string.IsNullOrWhiteSpace(tenderMode) ? "CASH" : tenderMode.Trim().ToUpperInvariant());
            await def.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new MealPackState(packId, packCode.ToUpperInvariant(), packName, totalMeals, totalMeals, purchasePriceMinor, "ACTIVE");
    }

    public async Task<MealPackState> RedeemMealPackMealsAsync(
        Guid idempotencyKey,
        Guid outletId,
        string packCode,
        int mealsToConsume,
        Guid? invoiceId = null,
        CancellationToken ct = default)
    {
        if (mealsToConsume <= 0) throw new InvalidOperationException("MEAL_CONSUME_INVALID");
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        Guid packId;
        string packName;
        int totalMeals;
        int remMeals;
        long priceMinor;
        await using (var sel = new NpgsqlCommand(
            """
            SELECT pack_id, pack_name, total_meals, remaining_meals, purchase_price_minor
            FROM public.prepaid_meal_packs
            WHERE outlet_id = @oid AND pack_code = @code AND status = 'ACTIVE'
            FOR UPDATE;
            """,
            conn,
            tx))
        {
            sel.Parameters.AddWithValue("oid", outletId);
            sel.Parameters.AddWithValue("code", packCode.ToUpperInvariant());
            await using var r = await sel.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
            {
                await tx.RollbackAsync(ct);
                throw new InvalidOperationException("MEAL_PACK_NOT_FOUND_OR_DEPLETED");
            }
            packId = r.GetGuid(0);
            packName = r.GetString(1);
            totalMeals = r.GetInt32(2);
            remMeals = r.GetInt32(3);
            priceMinor = r.GetInt64(4);
        }

        if (remMeals < mealsToConsume)
        {
            await tx.RollbackAsync(ct);
            throw new InvalidOperationException($"MEAL_PACK_INSUFFICIENT_MEALS: Remaining {remMeals} < {mealsToConsume}.");
        }

        var nextRem = remMeals - mealsToConsume;
        var nextStatus = nextRem == 0 ? "DEPLETED" : "ACTIVE";
        // Allocate exact realized minor ensuring final redemption closes out any integer rounding remainder
        long alreadyRealized = 0;
        await using (var sumCmd = new NpgsqlCommand(
            "SELECT COALESCE(SUM(amount_minor), 0)::bigint FROM public.deferred_revenue_ledger WHERE instrument_id = @pid AND entry_type = 'REALIZED_REDEEMED';",
            conn,
            tx))
        {
            sumCmd.Parameters.AddWithValue("pid", packId);
            alreadyRealized = Convert.ToInt64(await sumCmd.ExecuteScalarAsync(ct));
        }

        var realizedMinor = nextRem == 0
            ? Math.Max(0, priceMinor - alreadyRealized)
            : (priceMinor * mealsToConsume) / totalMeals;

        await using (var up = new NpgsqlCommand(
            "UPDATE public.prepaid_meal_packs SET remaining_meals = @rem, status = @st WHERE pack_id = @pid;",
            conn,
            tx))
        {
            up.Parameters.AddWithValue("rem", nextRem);
            up.Parameters.AddWithValue("st", nextStatus);
            up.Parameters.AddWithValue("pid", packId);
            await up.ExecuteNonQueryAsync(ct);
        }

        await using (var def = new NpgsqlCommand(
            """
            INSERT INTO public.deferred_revenue_ledger (
                entry_id, outlet_id, instrument_type, instrument_id, invoice_id, entry_type, amount_minor, idempotency_key)
            VALUES (@eid, @oid, 'MEAL_PACK', @pid, @iid, 'REALIZED_REDEEMED', @amt, @ik);
            """,
            conn,
            tx))
        {
            def.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            def.Parameters.AddWithValue("oid", outletId);
            def.Parameters.AddWithValue("pid", packId);
            def.Parameters.AddWithValue("iid", (object?)invoiceId ?? DBNull.Value);
            def.Parameters.AddWithValue("amt", realizedMinor);
            def.Parameters.AddWithValue("ik", idempotencyKey);
            await def.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new MealPackState(packId, packCode.ToUpperInvariant(), packName, totalMeals, nextRem, priceMinor, nextStatus);
    }

    public async Task<DeferredRevenueReconciliation> GetDeferredRevenueReconciliationAsync(
        Guid outletId,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            SELECT
                COALESCE(SUM(CASE WHEN entry_type = 'DEFERRED_ISSUED' THEN amount_minor ELSE 0 END), 0)::bigint,
                COALESCE(SUM(CASE WHEN entry_type = 'REALIZED_REDEEMED' THEN amount_minor ELSE 0 END), 0)::bigint
            FROM public.deferred_revenue_ledger
            WHERE outlet_id = @oid;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        var issued = r.GetInt64(0);
        var redeemed = r.GetInt64(1);
        return new DeferredRevenueReconciliation(issued, redeemed, issued - redeemed);
    }

    public async Task<SandboxTrainingOrderResult> CreateSandboxTrainingOrderAsync(
        Guid outletId,
        Guid operatorUserId,
        string tableLabel,
        IReadOnlyList<SandboxTrainingOrderLine> lines,
        CancellationToken ct = default)
    {
        if (lines.Count == 0) throw new InvalidOperationException("SANDBOX_LINES_REQUIRED");

        long sub = 0;
        long tax = 0;
        var escLines = new List<PrintLineItem>();
        foreach (var l in lines)
        {
            var taxRule = new TaxRuleGroup("GST", false, new[]
            {
                new TaxComponentRule("CGST", "CGST", l.TaxRateBps / 2),
                new TaxComponentRule("SGST", "SGST", l.TaxRateBps - (l.TaxRateBps / 2))
            });
            var calc = JurisdictionTaxEngine.ComputeLine(new TaxCalculationLineInput(l.ItemName, "996331", l.Quantity, l.UnitPriceMinor, 0, false, taxRule));
            sub += calc.TaxableMinor;
            tax += calc.TaxTotalMinor;
            escLines.Add(new PrintLineItem(l.ItemName, l.ItemName, l.Quantity, $"{calc.LineGrossTotalMinor / 100m:F2}", Array.Empty<string>()));
        }

        var grand = sub + tax;
        const string banner = "TRAINING - NOT A TAX INVOICE";

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        int nextKot = 1;
        await using (var kCmd = new NpgsqlCommand("SELECT COALESCE(MAX(kot_number), 0) + 1 FROM public.sandbox_training_orders WHERE outlet_id = @oid;", conn))
        {
            kCmd.Parameters.AddWithValue("oid", outletId);
            nextKot = Convert.ToInt32(await kCmd.ExecuteScalarAsync(ct));
        }

        var sbId = UuidV7.NewGuid();
        await using (var ins = new NpgsqlCommand(
            """
            INSERT INTO public.sandbox_training_orders (
                sandbox_order_id, outlet_id, operator_user_id, table_label, kot_number, subtotal_minor, tax_minor, grand_total_minor, lines_json, receipt_banner)
            VALUES (@id, @oid, @uid, @lbl, @kot, @sub, @tax, @gt, @lines::jsonb, @ban);
            """,
            conn))
        {
            ins.Parameters.AddWithValue("id", sbId);
            ins.Parameters.AddWithValue("oid", outletId);
            ins.Parameters.AddWithValue("uid", operatorUserId);
            ins.Parameters.AddWithValue("lbl", tableLabel);
            ins.Parameters.AddWithValue("kot", nextKot);
            ins.Parameters.AddWithValue("sub", sub);
            ins.Parameters.AddWithValue("tax", tax);
            ins.Parameters.AddWithValue("gt", grand);
            ins.Parameters.AddWithValue("lines", JsonSerializer.Serialize(lines));
            ins.Parameters.AddWithValue("ban", banner);
            await ins.ExecuteNonQueryAsync(ct);
        }

        var escBytes = EscPosCommandBuilder.BuildReceipt(new ReceiptPrintDocument(
            sbId,
            banner,
            "TRAINING SANDBOX",
            "NON-FISCAL TRAINING DRILL",
            $"TRAIN-{nextKot:D4}",
            "EN",
            escLines,
            $"{sub / 100m:F2}",
            $"{tax / 100m:F2}",
            $"{grand / 100m:F2}",
            "https://pinnacle-hub.local/training-mode"));

        var escPreview = System.Text.Encoding.ASCII.GetString(escBytes.Where(b => b == 10 || (b >= 32 && b <= 126)).ToArray());
        return new SandboxTrainingOrderResult(sbId, nextKot, tableLabel, sub, tax, grand, banner, escPreview);
    }

    public async Task<EffectiveModuleState> SetManagerLocalModuleToggleAsync(
        Guid tenantId,
        Guid outletId,
        Guid actorUserId,
        Guid actorDeviceId,
        IReadOnlySet<string> adminApprovedModules,
        string moduleKey,
        bool enableLocally,
        CancellationToken ct = default)
    {
        var adminApproved = adminApprovedModules.Contains(moduleKey);
        if (enableLocally && !adminApproved)
        {
            throw new InvalidOperationException($"ADMIN_ENTITLEMENT_REQUIRED: Feature '{moduleKey}' is disabled in Admin Portal (:5500) and cannot be enabled locally.");
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var up = new NpgsqlCommand(
            """
            INSERT INTO public.outlet_manager_module_overrides (outlet_id, module_key, is_enabled_locally, updated_by_user_id, updated_at_utc)
            VALUES (@oid, @mk, @en, @uid, NOW())
            ON CONFLICT (outlet_id, module_key) DO UPDATE
            SET is_enabled_locally = EXCLUDED.is_enabled_locally,
                updated_by_user_id = EXCLUDED.updated_by_user_id,
                updated_at_utc = NOW();
            """,
            conn,
            tx))
        {
            up.Parameters.AddWithValue("oid", outletId);
            up.Parameters.AddWithValue("mk", moduleKey);
            up.Parameters.AddWithValue("en", enableLocally);
            up.Parameters.AddWithValue("uid", actorUserId);
            await up.ExecuteNonQueryAsync(ct);
        }

        await using (var aud = new NpgsqlCommand(
            """
            INSERT INTO public.audit_events (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json)
            VALUES (@eid, @tid, @oid, @uid, @did, 'MANAGER_MODULE_SELF_TOGGLE', 'MODULE_FLAG', @mk, @det::jsonb);
            """,
            conn,
            tx))
        {
            aud.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            aud.Parameters.AddWithValue("tid", tenantId);
            aud.Parameters.AddWithValue("oid", outletId);
            aud.Parameters.AddWithValue("uid", actorUserId);
            aud.Parameters.AddWithValue("did", actorDeviceId);
            aud.Parameters.AddWithValue("mk", moduleKey);
            aud.Parameters.AddWithValue("det", JsonSerializer.Serialize(new { enableLocally, adminApproved }));
            await aud.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new EffectiveModuleState(moduleKey, adminApproved, enableLocally, adminApproved && enableLocally);
    }

    public async Task<IReadOnlyList<EffectiveModuleState>> GetEffectiveModulesAsync(
        Guid outletId,
        IReadOnlySet<string> adminApprovedModules,
        IReadOnlyCollection<string> allKnownModuleKeys,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        var overrides = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        await using (var cmd = new NpgsqlCommand(
            "SELECT module_key, is_enabled_locally FROM public.outlet_manager_module_overrides WHERE outlet_id = @oid;",
            conn))
        {
            cmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                overrides[r.GetString(0)] = r.GetBoolean(1);
            }
        }

        return allKnownModuleKeys
            .Union(adminApprovedModules, StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k)
            .Select(k =>
            {
                var adm = adminApprovedModules.Contains(k);
                var mgr = overrides.TryGetValue(k, out var loc) ? loc : true;
                return new EffectiveModuleState(k, adm, mgr, adm && mgr);
            })
            .ToList();
    }
}
