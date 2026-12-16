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
using Pinnacle.Data.Inventory;
using Pinnacle.Domain.Security;
using Pinnacle.Hal.Contracts;

namespace Pinnacle.Data.Pos;

public sealed record ComboGroupInput(
    string GroupName,
    int MinSelect,
    int MaxSelect,
    IReadOnlyList<(Guid ItemId, long ExtraPriceMinor)> Options);

public sealed record ResolvedMenuPrice(
    Guid ItemId,
    string ChannelCode,
    long BaseChannelPriceMinor,
    long EffectiveUnitPriceMinor,
    long ComputedLineTotalMinor,
    decimal QuantityOrWeight,
    string? AppliedScheduleName,
    int AppliedPromoDiscountBps,
    bool UsedScaleWeight,
    bool UsedOpenPrice);

/// <summary>
/// Phase 2 #6: Combo/Thali builders with per-selection BOM deduction, Happy-Hour schedules,
/// multi-channel pricing (Dine-In, Takeaway, Swiggy, Zomato, ONDC, UberEats, DoorDash),
/// live weighing-scale integration &amp; audited open-price specials.
/// </summary>
public sealed class MenuPricingDepthService
{
    private readonly string _connectionString;
    private readonly IWeighingScale? _scale;

    public MenuPricingDepthService(string connectionString, IWeighingScale? scale = null)
    {
        _connectionString = connectionString;
        _scale = scale;
    }

    public async Task<Guid> CreateComboWithGroupsAsync(
        Guid outletId,
        string comboName,
        long sellPriceMinor,
        IReadOnlyList<ComboGroupInput> groups,
        CancellationToken ct = default)
    {
        if (sellPriceMinor < 0) throw new ArgumentOutOfRangeException(nameof(sellPriceMinor));
        if (groups is null || groups.Count == 0) throw new ArgumentException("Combo requires at least one selection group.", nameof(groups));

        var comboId = UuidV7.NewGuid();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var insCombo = new NpgsqlCommand(
            "INSERT INTO public.combo_definitions (combo_id, outlet_id, name, sell_price_minor, is_active) VALUES (@cid, @oid, @nm, @pr, TRUE);",
            conn, tx))
        {
            insCombo.Parameters.AddWithValue("cid", comboId);
            insCombo.Parameters.AddWithValue("oid", outletId);
            insCombo.Parameters.AddWithValue("nm", comboName.Trim());
            insCombo.Parameters.AddWithValue("pr", sellPriceMinor);
            await insCombo.ExecuteNonQueryAsync(ct);
        }

        foreach (var grp in groups)
        {
            var gid = UuidV7.NewGuid();
            await using (var insGrp = new NpgsqlCommand(
                @"INSERT INTO public.combo_groups (combo_group_id, combo_id, outlet_id, group_name, min_select, max_select)
                  VALUES (@gid, @cid, @oid, @gn, @min, @max);",
                conn, tx))
            {
                insGrp.Parameters.AddWithValue("gid", gid);
                insGrp.Parameters.AddWithValue("cid", comboId);
                insGrp.Parameters.AddWithValue("oid", outletId);
                insGrp.Parameters.AddWithValue("gn", grp.GroupName.Trim());
                insGrp.Parameters.AddWithValue("min", grp.MinSelect);
                insGrp.Parameters.AddWithValue("max", grp.MaxSelect);
                await insGrp.ExecuteNonQueryAsync(ct);
            }

            foreach (var (itemId, extraMinor) in grp.Options)
            {
                await using var insOpt = new NpgsqlCommand(
                    "INSERT INTO public.combo_group_options (option_id, combo_group_id, item_id, extra_price_minor) VALUES (@opid, @gid, @iid, @ex);",
                    conn, tx);
                insOpt.Parameters.AddWithValue("opid", UuidV7.NewGuid());
                insOpt.Parameters.AddWithValue("gid", gid);
                insOpt.Parameters.AddWithValue("iid", itemId);
                insOpt.Parameters.AddWithValue("ex", extraMinor);
                await insOpt.ExecuteNonQueryAsync(ct);
            }
        }

        await tx.CommitAsync(ct);
        return comboId;
    }

    public async Task<long> FulfillComboSelectionAndDeductBomsAsync(
        Guid rootIdempotencyKey,
        Guid outletId,
        Guid orderId,
        Guid comboId,
        IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> selectedItemsByGroupId,
        string channel,
        InventoryBomService bomService,
        DateTimeOffset occurredAtUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        long sellPrice;
        await using (var qCombo = new NpgsqlCommand(
            "SELECT sell_price_minor FROM public.combo_definitions WHERE combo_id = @cid AND outlet_id = @oid AND is_active = TRUE;",
            conn))
        {
            qCombo.Parameters.AddWithValue("cid", comboId);
            qCombo.Parameters.AddWithValue("oid", outletId);
            sellPrice = (long)(await qCombo.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("COMBO_NOT_FOUND"));
        }

        var groups = new List<(Guid GroupId, string Name, int Min, int Max)>();
        await using (var qGrp = new NpgsqlCommand(
            "SELECT combo_group_id, group_name, min_select, max_select FROM public.combo_groups WHERE combo_id = @cid;",
            conn))
        {
            qGrp.Parameters.AddWithValue("cid", comboId);
            await using var r = await qGrp.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                groups.Add((r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3)));
        }

        long extraSum = 0;
        var itemsToDeduct = new List<Guid>();
        foreach (var (gid, gName, min, max) in groups)
        {
            selectedItemsByGroupId.TryGetValue(gid, out var chosen);
            var list = chosen ?? Array.Empty<Guid>();
            if (list.Count < min || list.Count > max)
                throw new InvalidOperationException($"COMBO_SELECTION_INVALID: Group '{gName}' requires {min}..{max} items, received {list.Count}.");

            foreach (var itemId in list)
            {
                await using var qOpt = new NpgsqlCommand(
                    "SELECT extra_price_minor FROM public.combo_group_options WHERE combo_group_id = @gid AND item_id = @iid;",
                    conn);
                qOpt.Parameters.AddWithValue("gid", gid);
                qOpt.Parameters.AddWithValue("iid", itemId);
                var exObj = await qOpt.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException($"Item '{itemId}' is not allowed in combo group '{gName}'.");
                extraSum += (long)exObj;
                itemsToDeduct.Add(itemId);
            }
        }

        var idx = 0;
        foreach (var subItemId in itemsToDeduct)
        {
            var subKey = DeriveItemIdempKey(rootIdempotencyKey, subItemId, idx++);
            var ded = await bomService.DeductSaleBomAtomicAsync(subKey, outletId, orderId, subItemId, 1, channel, occurredAtUtc, ct);
            if (!ded.Succeeded)
                throw new InvalidOperationException($"COMBO_COMPONENT_OUT_OF_STOCK: Ingredient shortage for item '{subItemId}'.");
        }

        return sellPrice + extraSum;
    }

    public async Task UpsertChannelPriceAsync(
        Guid outletId,
        Guid itemId,
        string channelCode,
        long priceMinor,
        bool isAvailable = true,
        CancellationToken ct = default)
    {
        if (priceMinor < 0) throw new ArgumentOutOfRangeException(nameof(priceMinor));
        var normCh = channelCode.Trim().ToUpperInvariant();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO public.menu_channel_prices (outlet_id, item_id, channel_code, price_minor, is_available, updated_at_utc)
              VALUES (@oid, @iid, @ch, @pr, @av, NOW())
              ON CONFLICT (outlet_id, item_id, channel_code) DO UPDATE SET
                price_minor = EXCLUDED.price_minor, is_available = EXCLUDED.is_available, updated_at_utc = NOW();",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("iid", itemId);
        cmd.Parameters.AddWithValue("ch", normCh);
        cmd.Parameters.AddWithValue("pr", priceMinor);
        cmd.Parameters.AddWithValue("av", isAvailable);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<Guid> UpsertMenuScheduleAsync(
        Guid outletId,
        string name,
        TimeSpan startLocalTime,
        TimeSpan endLocalTime,
        int activeDaysMask,
        int promoDiscountBps,
        Guid[]? targetItemIds,
        int priorityOrder = 10,
        CancellationToken ct = default)
    {
        var sid = UuidV7.NewGuid();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO public.menu_schedules
              (schedule_id, outlet_id, name, start_local_time, end_local_time, active_days_mask, priority_order, is_active, promo_discount_bps, target_item_ids)
              VALUES (@sid, @oid, @nm, @st, @et, @mask, @pri, TRUE, @disc, @tids);",
            conn);
        cmd.Parameters.AddWithValue("sid", sid);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("nm", name.Trim());
        cmd.Parameters.AddWithValue("st", startLocalTime);
        cmd.Parameters.AddWithValue("et", endLocalTime);
        cmd.Parameters.AddWithValue("mask", activeDaysMask);
        cmd.Parameters.AddWithValue("pri", priorityOrder);
        cmd.Parameters.AddWithValue("disc", promoDiscountBps);
        cmd.Parameters.AddWithValue("tids", (object?)targetItemIds ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
        return sid;
    }

    public async Task ConfigureWeightOrOpenPriceAsync(
        Guid outletId,
        Guid itemId,
        bool isWeightBased,
        string weightUnit,
        bool isOpenPrice,
        int targetMarginBps = 6500,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"UPDATE public.menu_items
              SET is_weight_based = @wb, weight_unit = @wu, is_open_price = @op, target_margin_bps = @tm
              WHERE outlet_id = @oid AND item_id = @iid;",
            conn);
        cmd.Parameters.AddWithValue("wb", isWeightBased);
        cmd.Parameters.AddWithValue("wu", string.IsNullOrWhiteSpace(weightUnit) ? "KG" : weightUnit.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("op", isOpenPrice);
        cmd.Parameters.AddWithValue("tm", targetMarginBps);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("iid", itemId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<ResolvedMenuPrice> ResolveEffectivePriceAsync(
        Guid tenantId,
        Guid outletId,
        Guid itemId,
        string channelCode,
        DateTimeOffset localOutletTime,
        decimal quantityOrWeight = 1m,
        bool readFromScale = false,
        long? openPriceOverrideMinor = null,
        AuthorizationSubject? actorForOpenPrice = null,
        string? openPriceReason = null,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        long basePrice;
        bool isWeight, isOpen;
        await using (var itemCmd = new NpgsqlCommand(
            "SELECT base_price_minor, is_weight_based, is_open_price FROM public.menu_items WHERE outlet_id = @oid AND item_id = @iid;",
            conn))
        {
            itemCmd.Parameters.AddWithValue("oid", outletId);
            itemCmd.Parameters.AddWithValue("iid", itemId);
            await using var r = await itemCmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("MENU_ITEM_NOT_FOUND");
            basePrice = r.GetInt64(0);
            isWeight = r.GetBoolean(1);
            isOpen = r.GetBoolean(2);
        }

        var ch = channelCode.Trim().ToUpperInvariant();
        await using (var chCmd = new NpgsqlCommand(
            "SELECT price_minor, is_available FROM public.menu_channel_prices WHERE outlet_id = @oid AND item_id = @iid AND channel_code = @ch;",
            conn))
        {
            chCmd.Parameters.AddWithValue("oid", outletId);
            chCmd.Parameters.AddWithValue("iid", itemId);
            chCmd.Parameters.AddWithValue("ch", ch);
            await using var cr = await chCmd.ExecuteReaderAsync(ct);
            if (await cr.ReadAsync(ct))
            {
                if (!cr.GetBoolean(1))
                    throw new InvalidOperationException($"CHANNEL_ITEM_UNAVAILABLE: Item unavailable on channel '{ch}'.");
                basePrice = cr.GetInt64(0);
            }
        }

        var effectiveQty = quantityOrWeight;
        var usedScale = false;
        if (isWeight && readFromScale && _scale is not null)
        {
            var reading = await _scale.ReadWeightGramsAsync(ct);
            effectiveQty = reading / 1000m; // kg
            usedScale = true;
        }

        var usedOpenPrice = false;
        long effectiveUnitPrice = basePrice;
        if (openPriceOverrideMinor.HasValue)
        {
            if (!isOpen)
                throw new InvalidOperationException("OPEN_PRICE_NOT_ALLOWED: Item does not allow open-price entry.");
            if (actorForOpenPrice is null || string.IsNullOrWhiteSpace(openPriceReason))
                throw new UnauthorizedAccessException("OPEN_PRICE_AUDIT_REQUIRED: Actor and audit reason required for open-price entry.");
            if (openPriceOverrideMinor.Value < 0)
                throw new ArgumentOutOfRangeException(nameof(openPriceOverrideMinor));

            effectiveUnitPrice = openPriceOverrideMinor.Value;
            usedOpenPrice = true;

            await using var aud = new NpgsqlCommand(
                @"INSERT INTO public.audit_events
                  (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json)
                  VALUES (@eid, @tid, @oid, @uid, @did, 'OPEN_PRICE_OVERRIDE', 'MenuItem', @rid, @det::jsonb);",
                conn);
            aud.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            aud.Parameters.AddWithValue("tid", tenantId);
            aud.Parameters.AddWithValue("oid", outletId);
            aud.Parameters.AddWithValue("uid", actorForOpenPrice.UserId);
            aud.Parameters.AddWithValue("did", actorForOpenPrice.TerminalId ?? outletId);
            aud.Parameters.AddWithValue("rid", itemId.ToString("D"));
            aud.Parameters.AddWithValue("det", JsonSerializer.Serialize(new { originalPriceMinor = basePrice, openPriceMinor = effectiveUnitPrice, reason = openPriceReason.Trim() }));
            await aud.ExecuteNonQueryAsync(ct);
        }

        string? appliedSchedule = null;
        var promoDiscBps = 0;
        if (!usedOpenPrice)
        {
            var dayBit = 1 << (int)localOutletTime.DayOfWeek;
            var timeOnly = localOutletTime.TimeOfDay;
            await using var schCmd = new NpgsqlCommand(
                @"SELECT name, promo_discount_bps, target_item_ids
                  FROM public.menu_schedules
                  WHERE outlet_id = @oid AND is_active = TRUE
                    AND (active_days_mask & @dbit) <> 0
                    AND start_local_time <= @tm AND end_local_time >= @tm
                  ORDER BY priority_order DESC;",
                conn);
            schCmd.Parameters.AddWithValue("oid", outletId);
            schCmd.Parameters.AddWithValue("dbit", dayBit);
            schCmd.Parameters.AddWithValue("tm", timeOnly);
            await using var sr = await schCmd.ExecuteReaderAsync(ct);
            while (await sr.ReadAsync(ct))
            {
                var tids = sr.IsDBNull(2) ? null : sr.GetFieldValue<Guid[]>(2);
                if (tids is null || tids.Length == 0 || tids.Contains(itemId))
                {
                    appliedSchedule = sr.GetString(0);
                    promoDiscBps = sr.GetInt32(1);
                    break;
                }
            }

            if (promoDiscBps > 0)
            {
                effectiveUnitPrice = effectiveUnitPrice - (long)Math.Round(effectiveUnitPrice * (promoDiscBps / 10_000m), MidpointRounding.AwayFromZero);
            }
        }

        var lineTotal = (long)Math.Round(effectiveUnitPrice * effectiveQty, MidpointRounding.AwayFromZero);
        return new ResolvedMenuPrice(itemId, ch, basePrice, effectiveUnitPrice, lineTotal, effectiveQty, appliedSchedule, promoDiscBps, usedScale, usedOpenPrice);
    }

    private static Guid DeriveItemIdempKey(Guid root, Guid itemId, int index)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{root:N}:{itemId:N}:{index}"));
        Span<byte> b = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(b);
        b[6] = (byte)((b[6] & 0x0F) | 0x40);
        b[8] = (byte)((b[8] & 0x3F) | 0x80);
        return new Guid(b);
    }
}
