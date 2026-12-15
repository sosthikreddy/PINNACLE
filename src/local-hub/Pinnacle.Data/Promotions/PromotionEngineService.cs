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
using System.Text.Json;
using Npgsql;
using Pinnacle.Domain.Security;

namespace Pinnacle.Data.Promotions;

public sealed record PromotionRuleDefinition(
    Guid PromotionId,
    string Name,
    string TriggerType,
    string? CouponCode,
    int DiscountBps,
    long FlatDiscountMinor,
    long MinBillSubtotalMinor,
    long MaxDiscountCapMinor,
    IReadOnlyList<string> ValidChannels,
    IReadOnlyList<Guid> ExcludedCategoryIds,
    bool Stackable,
    int PriorityOrder);

public sealed record PromotionOrderLineContext(Guid CategoryId, long LineNetMinor, bool AllowDiscount = true);

public sealed record PromotionEvaluationResult(
    long TotalDiscountMinor,
    IReadOnlyList<Guid> AppliedPromotionIds,
    bool PhoneFarmingAlertTriggered,
    int CustomerDailyBillCount);

/// <summary>
/// Section 10.7 Promotion &amp; Repeat-Customer Discount Engine with annual caps, channel/category exclusions, and Phone-Farming Loss Prevention.
/// </summary>
public sealed class PromotionEngineService
{
    private readonly string _connectionString;

    public PromotionEngineService(string connectionString) => _connectionString = connectionString;

    public async Task ApplyPromoEBillFeedbackMigrationsAsync(string migrationsDir, CancellationToken ct = default)
    {
        var files = new[]
        {
            "001_OutletCoreSchema.sql",
            "002_MenuAndOrdersSchema.sql",
            "005_CrmLoyaltyAndCustomerAuth.sql",
            "007_PromotionsEBillFeedback.sql"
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

    public async Task UpsertPromotionRuleAsync(Guid outletId, PromotionRuleDefinition rule, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO public.promotion_rules
              (promotion_id, outlet_id, name, trigger_type, coupon_code, discount_bps, flat_discount_minor,
               min_bill_subtotal_minor, max_discount_cap_minor, valid_channels, excluded_category_ids, stackable, priority_order)
              VALUES (@pid, @oid, @nm, @tr, @cp, @bps, @flt, @min, @cap, @ch, @ex, @stk, @pri)
              ON CONFLICT (promotion_id) DO UPDATE SET
                discount_bps = EXCLUDED.discount_bps, max_discount_cap_minor = EXCLUDED.max_discount_cap_minor, is_active = TRUE;",
            conn);
        cmd.Parameters.AddWithValue("pid", rule.PromotionId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("nm", rule.Name);
        cmd.Parameters.AddWithValue("tr", rule.TriggerType);
        cmd.Parameters.AddWithValue("cp", (object?)rule.CouponCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("bps", rule.DiscountBps);
        cmd.Parameters.AddWithValue("flt", rule.FlatDiscountMinor);
        cmd.Parameters.AddWithValue("min", rule.MinBillSubtotalMinor);
        cmd.Parameters.AddWithValue("cap", rule.MaxDiscountCapMinor);
        cmd.Parameters.AddWithValue("ch", rule.ValidChannels.ToArray());
        cmd.Parameters.AddWithValue("ex", rule.ExcludedCategoryIds.ToArray());
        cmd.Parameters.AddWithValue("stk", rule.Stackable);
        cmd.Parameters.AddWithValue("pri", rule.PriorityOrder);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<PromotionEvaluationResult> EvaluateAndRecordAsync(
        Guid tenantId,
        Guid outletId,
        Guid orderId,
        Guid customerId,
        string channel,
        IReadOnlyList<PromotionOrderLineContext> lines,
        string? couponCode,
        DateTimeOffset utcNow,
        DateTimeOffset? lastVisitBeforeOrderUtc = null,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        // 1. Track daily phone-attachment velocity -> >3 bills/day triggers Loss-Prevention Phone-Farming alert!
        var billDate = DateOnly.FromDateTime(utcNow.UtcDateTime);
        await using (var linkCmd = new NpgsqlCommand(
            @"INSERT INTO public.customer_daily_bill_links (outlet_id, customer_id, bill_date, order_id)
              VALUES (@oid, @cid, @bd, @ord) ON CONFLICT DO NOTHING;",
            conn, tx))
        {
            linkCmd.Parameters.AddWithValue("oid", outletId);
            linkCmd.Parameters.AddWithValue("cid", customerId);
            linkCmd.Parameters.AddWithValue("bd", billDate);
            linkCmd.Parameters.AddWithValue("ord", orderId);
            await linkCmd.ExecuteNonQueryAsync(ct);
        }

        int dailyBillCount;
        await using (var cntCmd = new NpgsqlCommand(
            "SELECT COUNT(*)::int FROM public.customer_daily_bill_links WHERE outlet_id = @oid AND customer_id = @cid AND bill_date = @bd;",
            conn, tx))
        {
            cntCmd.Parameters.AddWithValue("oid", outletId);
            cntCmd.Parameters.AddWithValue("cid", customerId);
            cntCmd.Parameters.AddWithValue("bd", billDate);
            dailyBillCount = (int)(await cntCmd.ExecuteScalarAsync(ct))!;
        }

        var phoneFarmingTriggered = dailyBillCount > 3;
        if (phoneFarmingTriggered)
        {
            await using var lpAudit = new NpgsqlCommand(
                @"INSERT INTO public.audit_events (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json)
                  VALUES (@eid, @tid, @oid, @cid, @cid, 'LOSS_PREVENTION_PHONE_FARMING_ALERT', 'CUSTOMER', @cidText, @det::jsonb);",
                conn, tx);
            lpAudit.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            lpAudit.Parameters.AddWithValue("tid", tenantId);
            lpAudit.Parameters.AddWithValue("oid", outletId);
            lpAudit.Parameters.AddWithValue("cid", customerId);
            lpAudit.Parameters.AddWithValue("cidText", customerId.ToString());
            lpAudit.Parameters.AddWithValue("det", JsonSerializer.Serialize(new { dailyBillCount, billDate = utcNow.UtcDateTime.Date.ToString("yyyy-MM-dd") }));
            await lpAudit.ExecuteNonQueryAsync(ct);
        }

        // 2. Load customer attributes for trigger eligibility
        int visitCount;
        long lifetimeSpend;
        string? dobMd, annMd;
        await using (var custCmd = new NpgsqlCommand(
            "SELECT visit_count, lifetime_spend_minor, dob_month_day, anniversary_month_day FROM public.customers WHERE outlet_id = @oid AND customer_id = @cid;",
            conn, tx))
        {
            custCmd.Parameters.AddWithValue("oid", outletId);
            custCmd.Parameters.AddWithValue("cid", customerId);
            await using var r = await custCmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("Customer not found.");
            visitCount = r.GetInt32(0);
            lifetimeSpend = r.GetInt64(1);
            dobMd = r.IsDBNull(2) ? null : r.GetString(2);
            annMd = r.IsDBNull(3) ? null : r.GetString(3);
        }

        // 3. Load active rules sorted by priority_order
        var rules = new List<PromotionRuleDefinition>();
        await using (var rulesCmd = new NpgsqlCommand(
            @"SELECT promotion_id, name, trigger_type, coupon_code, discount_bps, flat_discount_minor,
                     min_bill_subtotal_minor, max_discount_cap_minor, valid_channels, excluded_category_ids, stackable, priority_order
              FROM public.promotion_rules WHERE outlet_id = @oid AND is_active = TRUE ORDER BY priority_order ASC;",
            conn, tx))
        {
            rulesCmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await rulesCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                rules.Add(new PromotionRuleDefinition(
                    r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
                    r.GetInt32(4), r.GetInt64(5), r.GetInt64(6), r.GetInt64(7),
                    (string[])r[8], (Guid[])r[9], r.GetBoolean(10), r.GetInt32(11)));
            }
        }

        long totalDiscount = 0;
        var appliedIds = new List<Guid>();
        var totalBillSubtotal = lines.Sum(l => l.LineNetMinor);

        foreach (var rule in rules)
        {
            if (!rule.ValidChannels.Contains(channel, StringComparer.OrdinalIgnoreCase)) continue;
            if (totalBillSubtotal < rule.MinBillSubtotalMinor) continue;

            if (!await IsTriggerEligibleAsync(conn, tx, outletId, customerId, rule, visitCount, lifetimeSpend, dobMd, annMd, couponCode, utcNow, lastVisitBeforeOrderUtc, ct))
            {
                continue;
            }

            var eligibleSubtotal = lines
                .Where(l => l.AllowDiscount && !rule.ExcludedCategoryIds.Contains(l.CategoryId))
                .Sum(l => l.LineNetMinor);
            if (eligibleSubtotal <= 0) continue;

            var pctDiscount = (eligibleSubtotal * rule.DiscountBps + 5000) / 10000;
            var candidate = Math.Min(eligibleSubtotal - totalDiscount, Math.Min(rule.MaxDiscountCapMinor, pctDiscount + rule.FlatDiscountMinor));
            if (candidate <= 0) continue;

            totalDiscount += candidate;
            appliedIds.Add(rule.PromotionId);

            await using var insRed = new NpgsqlCommand(
                @"INSERT INTO public.customer_promotion_redemptions
                  (redemption_id, outlet_id, promotion_id, customer_id, order_id, calendar_year, discount_minor, redeemed_at_utc)
                  VALUES (@rid, @oid, @pid, @cid, @ord, @yr, @dm, @now);",
                conn, tx);
            insRed.Parameters.AddWithValue("rid", UuidV7.NewGuid());
            insRed.Parameters.AddWithValue("oid", outletId);
            insRed.Parameters.AddWithValue("pid", rule.PromotionId);
            insRed.Parameters.AddWithValue("cid", customerId);
            insRed.Parameters.AddWithValue("ord", orderId);
            insRed.Parameters.AddWithValue("yr", utcNow.Year);
            insRed.Parameters.AddWithValue("dm", candidate);
            insRed.Parameters.AddWithValue("now", utcNow);
            await insRed.ExecuteNonQueryAsync(ct);

            if (!rule.Stackable) break;
        }

        await tx.CommitAsync(ct);
        return new PromotionEvaluationResult(totalDiscount, appliedIds, phoneFarmingTriggered, dailyBillCount);
    }

    private static async Task<bool> IsTriggerEligibleAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid outletId,
        Guid customerId,
        PromotionRuleDefinition rule,
        int visitCount,
        long lifetimeSpend,
        string? dobMd,
        string? annMd,
        string? couponCode,
        DateTimeOffset utcNow,
        DateTimeOffset? lastVisitUtc,
        CancellationToken ct)
    {
        switch (rule.TriggerType)
        {
            case "VISIT_FREQUENCY":
                return visitCount >= 3;
            case "SPEND_MILESTONE":
                return lifetimeSpend >= 100_000;
            case "WIN_BACK_LAPSED":
                return visitCount >= 3 && lastVisitUtc.HasValue && (utcNow - lastVisitUtc.Value).TotalDays >= 45;
            case "TARGETED_COUPON":
                return !string.IsNullOrWhiteSpace(couponCode) && string.Equals(couponCode, rule.CouponCode, StringComparison.OrdinalIgnoreCase);
            case "MILESTONE_DATE":
                if (!IsWithinThreeDays(dobMd, utcNow) && !IsWithinThreeDays(annMd, utcNow)) return false;
                // Strictly enforce max 1 milestone discount per calendar year!
                await using (var chk = new NpgsqlCommand(
                    @"SELECT COUNT(*)::int FROM public.customer_promotion_redemptions
                      WHERE outlet_id = @oid AND promotion_id = @pid AND customer_id = @cid AND calendar_year = @yr;",
                    conn, tx))
                {
                    chk.Parameters.AddWithValue("oid", outletId);
                    chk.Parameters.AddWithValue("pid", rule.PromotionId);
                    chk.Parameters.AddWithValue("cid", customerId);
                    chk.Parameters.AddWithValue("yr", utcNow.Year);
                    return (int)(await chk.ExecuteScalarAsync(ct))! == 0;
                }
            default:
                return false;
        }
    }

    private static bool IsWithinThreeDays(string? monthDay, DateTimeOffset utcNow)
    {
        if (string.IsNullOrWhiteSpace(monthDay)) return false;
        if (!DateTime.TryParseExact($"{utcNow.Year}-{monthDay}", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateThisYear))
        {
            return false;
        }
        var diff = Math.Abs((utcNow.UtcDateTime.Date - dateThisYear.Date).TotalDays);
        return diff <= 3;
    }
}
