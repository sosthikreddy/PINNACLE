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

using System.Text.Json;
using Npgsql;
using Pinnacle.Data.Ledger;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;

namespace Pinnacle.Data.Pos;

public sealed record CatalogAvailabilityChange(
    Guid OutletId,
    Guid ItemId,
    bool IsAvailable,
    DateTimeOffset OccurredAtUtc);

public sealed record OrderLineAddInput(
    Guid ItemId,
    int Quantity,
    IReadOnlyList<Guid> SelectedModifierOptionIds);

public sealed record OrderMutationResult(Guid OrderId, string OrderNumber, long SubtotalMinor, long TaxTotalMinor, long GrandTotalMinor, bool ReplayedFromIdempotency);

public sealed record KotFireResult(IReadOnlyList<Guid> KotIds, bool ReplayedFromIdempotency);

public sealed record ShiftCloseReport(Guid ShiftId, long OpeningFloatMinor, long CashSalesMinor, long ExpectedCashMinor, long CountedCashMinor, long VarianceMinor);

/// <summary>
/// Authoritative local POS menu, modifier validation, 86 broadcast, order/KOT lifecycle, and blind shift close engine.
/// </summary>
public sealed class PosOrderLifecycleService
{
    private readonly string _connectionString;
    private readonly InvoiceLedgerService _invoiceLedger;

    public event Action<CatalogAvailabilityChange>? AvailabilityChanged;

    public PosOrderLifecycleService(string connectionString, InvoiceLedgerService invoiceLedger)
    {
        _connectionString = connectionString;
        _invoiceLedger = invoiceLedger;
    }

    public async Task ApplyCoreAndPosMigrationsAsync(string migrationsDir, CancellationToken ct = default)
    {
        var files = new[] { "001_OutletCoreSchema.sql", "002_MenuAndOrdersSchema.sql" };
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        foreach (var file in files)
        {
            var sql = await File.ReadAllTextAsync(Path.Combine(migrationsDir, file), ct);
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    public async Task UpsertMenuItemAsync(
        Guid outletId,
        Guid categoryId,
        string categoryName,
        Guid itemId,
        string shortCode,
        string sku,
        string nameGuest,
        string nameKitchen,
        string dietaryType,
        string hsnSacCode,
        string taxGroupId,
        string stationId,
        long basePriceMinor,
        bool isTaxInclusive,
        Guid? primaryMediaId,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using (var catCmd = new NpgsqlCommand(
            @"INSERT INTO public.menu_categories (category_id, outlet_id, name_guest_lang, name_kitchen_lang)
              VALUES (@cid, @oid, @ng, @nk)
              ON CONFLICT (category_id) DO UPDATE SET name_guest_lang = EXCLUDED.name_guest_lang;",
            conn))
        {
            catCmd.Parameters.AddWithValue("cid", categoryId);
            catCmd.Parameters.AddWithValue("oid", outletId);
            catCmd.Parameters.AddWithValue("ng", categoryName);
            catCmd.Parameters.AddWithValue("nk", categoryName);
            await catCmd.ExecuteNonQueryAsync(ct);
        }

        await using var itemCmd = new NpgsqlCommand(
            @"INSERT INTO public.menu_items
              (item_id, outlet_id, category_id, short_code, sku, primary_media_id, name_guest_lang, name_kitchen_lang,
               dietary_type, tax_group_id, hsn_sac_code, kitchen_station_id, base_price_minor, is_tax_inclusive)
              VALUES
              (@iid, @oid, @cid, @sc, @sku, @mid, @ng, @nk, @diet, @tg, @hsn, @st, @price, @incl)
              ON CONFLICT (item_id) DO UPDATE SET
                base_price_minor = EXCLUDED.base_price_minor,
                primary_media_id = EXCLUDED.primary_media_id,
                name_guest_lang = EXCLUDED.name_guest_lang;",
            conn);
        itemCmd.Parameters.AddWithValue("iid", itemId);
        itemCmd.Parameters.AddWithValue("oid", outletId);
        itemCmd.Parameters.AddWithValue("cid", categoryId);
        itemCmd.Parameters.AddWithValue("sc", shortCode);
        itemCmd.Parameters.AddWithValue("sku", sku);
        itemCmd.Parameters.AddWithValue("mid", (object?)primaryMediaId ?? DBNull.Value);
        itemCmd.Parameters.AddWithValue("ng", nameGuest);
        itemCmd.Parameters.AddWithValue("nk", nameKitchen);
        itemCmd.Parameters.AddWithValue("diet", dietaryType);
        itemCmd.Parameters.AddWithValue("tg", taxGroupId);
        itemCmd.Parameters.AddWithValue("hsn", hsnSacCode);
        itemCmd.Parameters.AddWithValue("st", stationId);
        itemCmd.Parameters.AddWithValue("price", basePriceMinor);
        itemCmd.Parameters.AddWithValue("incl", isTaxInclusive);
        await itemCmd.ExecuteNonQueryAsync(ct);
    }

    public async Task AddModifierGroupAsync(
        Guid groupId,
        Guid itemId,
        string groupName,
        int minSelections,
        int maxSelections,
        IReadOnlyList<(Guid OptionId, string Name, long PriceDeltaMinor)> options,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using (var grp = new NpgsqlCommand(
            "INSERT INTO public.modifier_groups (modifier_group_id, item_id, name, min_selections, max_selections) VALUES (@gid, @iid, @name, @min, @max) ON CONFLICT DO NOTHING;",
            conn))
        {
            grp.Parameters.AddWithValue("gid", groupId);
            grp.Parameters.AddWithValue("iid", itemId);
            grp.Parameters.AddWithValue("name", groupName);
            grp.Parameters.AddWithValue("min", minSelections);
            grp.Parameters.AddWithValue("max", maxSelections);
            await grp.ExecuteNonQueryAsync(ct);
        }

        foreach (var (optId, name, delta) in options)
        {
            await using var opt = new NpgsqlCommand(
                "INSERT INTO public.modifier_options (modifier_option_id, modifier_group_id, name, price_delta_minor) VALUES (@oid, @gid, @name, @delta) ON CONFLICT DO NOTHING;",
                conn);
            opt.Parameters.AddWithValue("oid", optId);
            opt.Parameters.AddWithValue("gid", groupId);
            opt.Parameters.AddWithValue("name", name);
            opt.Parameters.AddWithValue("delta", delta);
            await opt.ExecuteNonQueryAsync(ct);
        }
    }

    public async Task ToggleItemAvailabilityAsync(Guid outletId, Guid itemId, bool isAvailable, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "UPDATE public.menu_items SET is_available = @av WHERE outlet_id = @oid AND item_id = @iid;",
            conn);
        cmd.Parameters.AddWithValue("av", isAvailable);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("iid", itemId);
        await cmd.ExecuteNonQueryAsync(ct);

        AvailabilityChanged?.Invoke(new CatalogAvailabilityChange(outletId, itemId, isAvailable, DateTimeOffset.UtcNow));
    }

    public async Task CreateTableAsync(Guid outletId, Guid tableId, string tableCode, string floorZone, int seats, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO public.dining_tables (table_id, outlet_id, table_code, floor_zone, seat_capacity) VALUES (@tid, @oid, @code, @zone, @seats) ON CONFLICT DO NOTHING;",
            conn);
        cmd.Parameters.AddWithValue("tid", tableId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("code", tableCode);
        cmd.Parameters.AddWithValue("zone", floorZone);
        cmd.Parameters.AddWithValue("seats", seats);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<Guid> OpenShiftAsync(Guid outletId, Guid terminalId, Guid userId, long openingFloatMinor, CancellationToken ct = default)
    {
        var shiftId = UuidV7.NewGuid();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO public.register_shifts (shift_id, outlet_id, terminal_id, opened_by_user_id, opening_float_minor) VALUES (@sid, @oid, @tid, @uid, @flt);",
            conn);
        cmd.Parameters.AddWithValue("sid", shiftId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("tid", terminalId);
        cmd.Parameters.AddWithValue("uid", userId);
        cmd.Parameters.AddWithValue("flt", openingFloatMinor);
        await cmd.ExecuteNonQueryAsync(ct);
        return shiftId;
    }

    public async Task<OrderMutationResult> CreateOrderWithLinesAsync(
        Guid idempotencyKey,
        Guid outletId,
        Guid? tableId,
        string channel,
        IReadOnlyList<OrderLineAddInput> lines,
        TaxRuleGroup taxGroup,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // Idempotency replay check
        await using (var checkIdemp = new NpgsqlCommand("SELECT response_json FROM public.idempotency_ledger WHERE idempotency_key = @k;", conn, tx))
        {
            checkIdemp.Parameters.AddWithValue("k", idempotencyKey);
            if (await checkIdemp.ExecuteScalarAsync(ct) is string cachedJson)
            {
                var cached = JsonSerializer.Deserialize<OrderMutationResult>(cachedJson)!;
                return cached with { ReplayedFromIdempotency = true };
            }
        }

        var orderId = UuidV7.NewGuid();
        var orderNumber = $"ORD-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % 1_000_000:D6}";
        long subtotalSum = 0;
        long taxSum = 0;
        long grandSum = 0;

        await using (var insOrd = new NpgsqlCommand(
            "INSERT INTO public.pos_orders (order_id, outlet_id, order_number, table_id, channel) VALUES (@oid, @out, @num, @tbl, @ch);",
            conn,
            tx))
        {
            insOrd.Parameters.AddWithValue("oid", orderId);
            insOrd.Parameters.AddWithValue("out", outletId);
            insOrd.Parameters.AddWithValue("num", orderNumber);
            insOrd.Parameters.AddWithValue("tbl", (object?)tableId ?? DBNull.Value);
            insOrd.Parameters.AddWithValue("ch", channel);
            await insOrd.ExecuteNonQueryAsync(ct);
        }

        foreach (var inputLine in lines)
        {
            string itemName, hsn, station;
            long basePrice;
            bool isAvailable, isTaxInclusive;

            await using (var itemCmd = new NpgsqlCommand(
                "SELECT name_guest_lang, hsn_sac_code, kitchen_station_id, base_price_minor, is_available, is_tax_inclusive FROM public.menu_items WHERE outlet_id = @out AND item_id = @iid;",
                conn,
                tx))
            {
                itemCmd.Parameters.AddWithValue("out", outletId);
                itemCmd.Parameters.AddWithValue("iid", inputLine.ItemId);
                await using var r = await itemCmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                {
                    throw new InvalidOperationException($"Menu item {inputLine.ItemId} not found.");
                }
                itemName = r.GetString(0);
                hsn = r.GetString(1);
                station = r.GetString(2);
                basePrice = r.GetInt64(3);
                isAvailable = r.GetBoolean(4);
                isTaxInclusive = r.GetBoolean(5);
            }

            if (!isAvailable)
            {
                throw new InvalidOperationException($"ITEM_86_UNAVAILABLE: '{itemName}' is currently 86/out of stock.");
            }

            // Validate modifier min/max forced selections
            var modifierGroups = new List<(Guid GroupId, string Name, int Min, int Max)>();
            await using (var grpCmd = new NpgsqlCommand(
                "SELECT modifier_group_id, name, min_selections, max_selections FROM public.modifier_groups WHERE item_id = @iid;",
                conn,
                tx))
            {
                grpCmd.Parameters.AddWithValue("iid", inputLine.ItemId);
                await using var gr = await grpCmd.ExecuteReaderAsync(ct);
                while (await gr.ReadAsync(ct))
                {
                    modifierGroups.Add((gr.GetGuid(0), gr.GetString(1), gr.GetInt32(2), gr.GetInt32(3)));
                }
            }

            long modifierPriceDelta = 0;
            var modSnapshots = new List<object>();
            var selectedSet = inputLine.SelectedModifierOptionIds.ToHashSet();

            foreach (var grp in modifierGroups)
            {
                var matchedCount = 0;
                await using var optCmd = new NpgsqlCommand(
                    "SELECT modifier_option_id, name, price_delta_minor FROM public.modifier_options WHERE modifier_group_id = @gid;",
                    conn,
                    tx);
                optCmd.Parameters.AddWithValue("gid", grp.GroupId);
                await using var or = await optCmd.ExecuteReaderAsync(ct);
                while (await or.ReadAsync(ct))
                {
                    var optId = or.GetGuid(0);
                    if (selectedSet.Contains(optId))
                    {
                        matchedCount++;
                        var optPrice = or.GetInt64(2);
                        modifierPriceDelta += optPrice;
                        modSnapshots.Add(new { optionId = optId, name = or.GetString(1), priceDeltaMinor = optPrice });
                    }
                }

                if (matchedCount < grp.Min || matchedCount > grp.Max)
                {
                    throw new InvalidOperationException($"MODIFIER_SELECTION_INVALID: Group '{grp.Name}' requires {grp.Min}..{grp.Max} selections, got {matchedCount}.");
                }
            }

            var frozenUnitPrice = basePrice + modifierPriceDelta;
            var computed = JurisdictionTaxEngine.ComputeLine(new TaxCalculationLineInput(
                itemName,
                hsn,
                inputLine.Quantity,
                frozenUnitPrice,
                0,
                isTaxInclusive,
                taxGroup));

            subtotalSum += computed.TaxableMinor;
            taxSum += computed.TaxTotalMinor;
            grandSum += computed.LineGrossTotalMinor;

            var totalBps = taxGroup.Components.Sum(c => c.RateBps);
            await using var insLine = new NpgsqlCommand(
                @"INSERT INTO public.pos_order_lines
                  (order_line_id, order_id, item_id, item_name_snapshot, quantity, unit_price_minor, tax_rate_bps, hsn_sac_code, modifier_snapshot_json, kitchen_station_id)
                  VALUES (@lid, @oid, @iid, @name, @qty, @price, @bps, @hsn, @mods::jsonb, @st);",
                conn,
                tx);
            insLine.Parameters.AddWithValue("lid", UuidV7.NewGuid());
            insLine.Parameters.AddWithValue("oid", orderId);
            insLine.Parameters.AddWithValue("iid", inputLine.ItemId);
            insLine.Parameters.AddWithValue("name", itemName);
            insLine.Parameters.AddWithValue("qty", inputLine.Quantity);
            insLine.Parameters.AddWithValue("price", frozenUnitPrice);
            insLine.Parameters.AddWithValue("bps", totalBps);
            insLine.Parameters.AddWithValue("hsn", hsn);
            insLine.Parameters.AddWithValue("mods", JsonSerializer.Serialize(modSnapshots));
            insLine.Parameters.AddWithValue("st", station);
            await insLine.ExecuteNonQueryAsync(ct);
        }

        await using (var updOrd = new NpgsqlCommand(
            "UPDATE public.pos_orders SET subtotal_minor = @sub, tax_total_minor = @tax, grand_total_minor = @grand WHERE order_id = @oid;",
            conn,
            tx))
        {
            updOrd.Parameters.AddWithValue("sub", subtotalSum);
            updOrd.Parameters.AddWithValue("tax", taxSum);
            updOrd.Parameters.AddWithValue("grand", grandSum);
            updOrd.Parameters.AddWithValue("oid", orderId);
            await updOrd.ExecuteNonQueryAsync(ct);
        }

        var result = new OrderMutationResult(orderId, orderNumber, subtotalSum, taxSum, grandSum, ReplayedFromIdempotency: false);
        await RecordIdempotencyAsync(conn, tx, idempotencyKey, "CREATE_ORDER", orderId, result, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<KotFireResult> FireOrderKotIdempotentAsync(Guid idempotencyKey, Guid outletId, Guid orderId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var checkIdemp = new NpgsqlCommand("SELECT response_json FROM public.idempotency_ledger WHERE idempotency_key = @k;", conn, tx))
        {
            checkIdemp.Parameters.AddWithValue("k", idempotencyKey);
            if (await checkIdemp.ExecuteScalarAsync(ct) is string cachedJson)
            {
                var cached = JsonSerializer.Deserialize<KotFireResult>(cachedJson)!;
                return cached with { ReplayedFromIdempotency = true };
            }
        }

        var unfired = new List<(Guid LineId, string ItemName, int Qty, string Station)>();
        await using (var selCmd = new NpgsqlCommand(
            "SELECT order_line_id, item_name_snapshot, quantity, kitchen_station_id FROM public.pos_order_lines WHERE order_id = @oid AND kot_fired = FALSE;",
            conn,
            tx))
        {
            selCmd.Parameters.AddWithValue("oid", orderId);
            await using var r = await selCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                unfired.Add((r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetString(3)));
            }
        }

        var kotIds = new List<Guid>();
        var kotCounter = 1;
        foreach (var grp in unfired.GroupBy(l => l.Station))
        {
            var kotId = UuidV7.NewGuid();
            kotIds.Add(kotId);
            var snapshot = JsonSerializer.Serialize(grp.Select(x => new { x.LineId, x.ItemName, x.Qty }));

            await using var insKot = new NpgsqlCommand(
                "INSERT INTO public.kitchen_tickets (kot_id, outlet_id, order_id, station_id, kot_number, lines_snapshot_json) VALUES (@kid, @out, @oid, @st, @num, @json::jsonb);",
                conn,
                tx);
            insKot.Parameters.AddWithValue("kid", kotId);
            insKot.Parameters.AddWithValue("out", outletId);
            insKot.Parameters.AddWithValue("oid", orderId);
            insKot.Parameters.AddWithValue("st", grp.Key);
            insKot.Parameters.AddWithValue("num", kotCounter++);
            insKot.Parameters.AddWithValue("json", snapshot);
            await insKot.ExecuteNonQueryAsync(ct);
        }

        await using (var markFired = new NpgsqlCommand("UPDATE public.pos_order_lines SET kot_fired = TRUE WHERE order_id = @oid AND kot_fired = FALSE;", conn, tx))
        {
            markFired.Parameters.AddWithValue("oid", orderId);
            await markFired.ExecuteNonQueryAsync(ct);
        }

        var res = new KotFireResult(kotIds, ReplayedFromIdempotency: false);
        await RecordIdempotencyAsync(conn, tx, idempotencyKey, "FIRE_KOT", orderId, res, ct);
        await tx.CommitAsync(ct);
        return res;
    }

    public async Task<IssuedInvoiceRecord> CloseOrderAndRecordPaymentsAsync(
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
        TaxRuleGroup taxGroup,
        IReadOnlyList<(string TenderMode, long AmountMinor, string GatewayRef, string? MaskedLast4)> tenders,
        CancellationToken ct = default)
    {
        // Load frozen line snapshots from order
        var taxLines = new List<TaxCalculationLineInput>();
        await using (var conn = new NpgsqlConnection(_connectionString))
        {
            await conn.OpenAsync(ct);

            await using (var checkIdemp = new NpgsqlCommand("SELECT response_json FROM public.idempotency_ledger WHERE idempotency_key = @k;", conn))
            {
                checkIdemp.Parameters.AddWithValue("k", idempotencyKey);
                if (await checkIdemp.ExecuteScalarAsync(ct) is string cachedJson)
                {
                    return JsonSerializer.Deserialize<IssuedInvoiceRecord>(cachedJson)!;
                }
            }

            await using var lineCmd = new NpgsqlCommand(
                @"SELECT l.item_name_snapshot, l.hsn_sac_code, l.quantity, l.unit_price_minor, m.is_tax_inclusive
                  FROM public.pos_order_lines l
                  JOIN public.menu_items m ON m.item_id = l.item_id
                  WHERE l.order_id = @oid;",
                conn);
            lineCmd.Parameters.AddWithValue("oid", orderId);
            await using var r = await lineCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                taxLines.Add(new TaxCalculationLineInput(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt64(3), 0, r.GetBoolean(4), taxGroup));
            }
        }

        var invoice = await _invoiceLedger.IssueClosedInvoiceAsync(
            new IssueInvoiceRequest(tenantId, outletId, orderId, shiftId, actorUserId, actorDeviceId, seriesPrefix, jurisdictionPackId, currencyCode, taxLines),
            ct);

        var tenderSum = tenders.Sum(t => t.AmountMinor);
        if (tenderSum != invoice.GrandTotalMinor)
        {
            throw new InvalidOperationException($"PAYMENT_MISMATCH: Tenders {tenderSum} != Invoice GrandTotal {invoice.GrandTotalMinor}.");
        }

        await using var pConn = new NpgsqlConnection(_connectionString);
        await pConn.OpenAsync(ct);
        await using var tx = await pConn.BeginTransactionAsync(ct);

        foreach (var (mode, amt, gwRef, last4) in tenders)
        {
            await using var payCmd = new NpgsqlCommand(
                @"INSERT INTO public.payments (payment_id, outlet_id, invoice_id, shift_id, tender_mode, amount_minor, gateway_reference, masked_last4)
                  VALUES (@pid, @out, @iid, @sid, @mode, @amt, @gw, @l4);",
                pConn,
                tx);
            payCmd.Parameters.AddWithValue("pid", UuidV7.NewGuid());
            payCmd.Parameters.AddWithValue("out", outletId);
            payCmd.Parameters.AddWithValue("iid", invoice.InvoiceId);
            payCmd.Parameters.AddWithValue("sid", shiftId);
            payCmd.Parameters.AddWithValue("mode", mode);
            payCmd.Parameters.AddWithValue("amt", amt);
            payCmd.Parameters.AddWithValue("gw", gwRef);
            payCmd.Parameters.AddWithValue("l4", (object?)last4 ?? DBNull.Value);
            await payCmd.ExecuteNonQueryAsync(ct);
        }

        await using (var closeOrd = new NpgsqlCommand("UPDATE public.pos_orders SET status = 'CLOSED' WHERE order_id = @oid;", pConn, tx))
        {
            closeOrd.Parameters.AddWithValue("oid", orderId);
            await closeOrd.ExecuteNonQueryAsync(ct);
        }

        await RecordIdempotencyAsync(pConn, tx, idempotencyKey, "SETTLE_ORDER", invoice.InvoiceId, invoice, ct);
        await tx.CommitAsync(ct);
        return invoice;
    }

    public async Task<ShiftCloseReport> BlindCloseShiftAsync(Guid shiftId, long countedCashMinor, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        long openingFloat;
        await using (var shfCmd = new NpgsqlCommand("SELECT opening_float_minor FROM public.register_shifts WHERE shift_id = @sid;", conn))
        {
            shfCmd.Parameters.AddWithValue("sid", shiftId);
            openingFloat = (long)(await shfCmd.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("Shift not found."));
        }

        long cashSales;
        await using (var payCmd = new NpgsqlCommand("SELECT COALESCE(SUM(amount_minor), 0)::bigint FROM public.payments WHERE shift_id = @sid AND tender_mode = 'CASH';", conn))
        {
            payCmd.Parameters.AddWithValue("sid", shiftId);
            cashSales = (long)(await payCmd.ExecuteScalarAsync(ct) ?? 0L);
        }

        var expectedCash = openingFloat + cashSales;
        var variance = countedCashMinor - expectedCash;

        await using (var upd = new NpgsqlCommand(
            @"UPDATE public.register_shifts
              SET counted_cash_minor = @cnt, expected_cash_minor = @exp, variance_minor = @var, status = 'CLOSED', closed_at_utc = NOW()
              WHERE shift_id = @sid;",
            conn))
        {
            upd.Parameters.AddWithValue("cnt", countedCashMinor);
            upd.Parameters.AddWithValue("exp", expectedCash);
            upd.Parameters.AddWithValue("var", variance);
            upd.Parameters.AddWithValue("sid", shiftId);
            await upd.ExecuteNonQueryAsync(ct);
        }

        return new ShiftCloseReport(shiftId, openingFloat, cashSales, expectedCash, countedCashMinor, variance);
    }

    private static async Task RecordIdempotencyAsync<T>(NpgsqlConnection conn, NpgsqlTransaction tx, Guid key, string opType, Guid resId, T payload, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO public.idempotency_ledger (idempotency_key, operation_type, resource_id, response_json) VALUES (@k, @op, @rid, @json::jsonb) ON CONFLICT DO NOTHING;",
            conn,
            tx);
        cmd.Parameters.AddWithValue("k", key);
        cmd.Parameters.AddWithValue("op", opType);
        cmd.Parameters.AddWithValue("rid", resId);
        cmd.Parameters.AddWithValue("json", JsonSerializer.Serialize(payload));
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
