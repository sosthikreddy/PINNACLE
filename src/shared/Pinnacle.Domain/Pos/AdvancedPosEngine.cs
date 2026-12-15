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

namespace Pinnacle.Domain.Pos;

public enum FractionalPricingMode
{
    None = 0,
    HighestHalf = 1,
    AverageHalf = 2
}

public sealed record ComboComponentSpec(string ComponentId, long StandalonePriceMinor, string TaxGroupId);

public sealed record AllocatedComboComponent(string ComponentId, long AllocatedPriceMinor, string TaxGroupId);

public sealed record MenuScheduleRule(
    Guid ScheduleId,
    string Name,
    TimeOnly StartLocalTime,
    TimeOnly EndLocalTime,
    IReadOnlySet<DayOfWeek> ActiveDays,
    int PriorityOrder);

public sealed record TableLayoutNode(
    Guid TableId,
    string TableCode,
    string FloorZone,
    int SeatCapacity,
    int CanvasX,
    int CanvasY,
    int WidthPx,
    int HeightPx,
    string Shape,
    int TargetTurnMinutes);

public sealed record TableHeatmapStatus(
    Guid TableId,
    string TableCode,
    string OccupancyStatus,
    int DwellMinutes,
    int TargetTurnMinutes,
    string SeverityColorHex,
    string ShapeGlyph,
    string Label);

/// <summary>
/// Deterministic integer minor-unit pricing for fractional half-and-half items, timed items, combos, splits & floor heatmaps.
/// </summary>
public static class AdvancedPricingEngine
{
    public static long ComputeHalfAndHalfPriceMinor(long leftHalfPriceMinor, long rightHalfPriceMinor, FractionalPricingMode mode)
    {
        if (leftHalfPriceMinor < 0 || rightHalfPriceMinor < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(leftHalfPriceMinor), "Prices cannot be negative.");
        }

        return mode switch
        {
            FractionalPricingMode.HighestHalf => Math.Max(leftHalfPriceMinor, rightHalfPriceMinor),
            FractionalPricingMode.AverageHalf => (leftHalfPriceMinor + rightHalfPriceMinor + 1) / 2,
            FractionalPricingMode.None => throw new InvalidOperationException("Item does not permit half-and-half fractional pricing."),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
    }

    public static long ComputeTimeBasedChargeMinor(
        DateTimeOffset startedUtc,
        DateTimeOffset stoppedUtc,
        long ratePerBlockMinor,
        int blockMinutes = 15,
        int graceMinutes = 0)
    {
        if (stoppedUtc <= startedUtc || ratePerBlockMinor < 0 || blockMinutes <= 0)
        {
            return 0;
        }

        var elapsedMinutes = (int)Math.Ceiling((stoppedUtc - startedUtc).TotalMinutes) - Math.Max(0, graceMinutes);
        if (elapsedMinutes <= 0)
        {
            return 0;
        }

        var billableBlocks = (elapsedMinutes + blockMinutes - 1) / blockMinutes;
        return checked(billableBlocks * ratePerBlockMinor);
    }

    public static IReadOnlyList<AllocatedComboComponent> AllocateComboPricesMinor(
        long comboSellPriceMinor,
        IReadOnlyList<ComboComponentSpec> components)
    {
        if (comboSellPriceMinor < 0) throw new ArgumentOutOfRangeException(nameof(comboSellPriceMinor));
        if (components.Count == 0) throw new ArgumentException("Combo requires at least one component.", nameof(components));

        var totalStandalone = components.Sum(c => c.StandalonePriceMinor);
        if (totalStandalone <= 0)
        {
            var evenShares = BillSplitAllocator.SplitEqual(comboSellPriceMinor, components.Count);
            return components.Select((c, i) => new AllocatedComboComponent(c.ComponentId, evenShares[i], c.TaxGroupId)).ToArray();
        }

        var weights = components.Select(c => c.StandalonePriceMinor).ToArray();
        var shares = BillSplitAllocator.SplitByLongWeights(comboSellPriceMinor, weights);
        return components.Select((c, i) => new AllocatedComboComponent(c.ComponentId, shares[i], c.TaxGroupId)).ToArray();
    }
}

public static class BillSplitAllocator
{
    public static IReadOnlyList<long> SplitEqual(long totalMinor, int parts)
    {
        if (parts <= 0) throw new ArgumentOutOfRangeException(nameof(parts), "Split count must be positive.");
        if (totalMinor < 0) throw new ArgumentOutOfRangeException(nameof(totalMinor), "Total cannot be negative.");

        var baseShare = totalMinor / parts;
        var remainder = (int)(totalMinor % parts);
        var result = new long[parts];
        for (var i = 0; i < parts; i++)
        {
            result[i] = baseShare + (i < remainder ? 1L : 0L);
        }
        return result;
    }

    public static IReadOnlyList<long> SplitByLongWeights(long totalMinor, IReadOnlyList<long> weights)
    {
        if (weights.Count == 0) throw new ArgumentException("At least one split weight is required.", nameof(weights));
        if (totalMinor < 0) throw new ArgumentOutOfRangeException(nameof(totalMinor));
        if (weights.Any(w => w <= 0)) throw new ArgumentOutOfRangeException(nameof(weights), "All split weights must be positive.");

        var totalWeight = weights.Sum();
        var shares = new long[weights.Count];
        var remainders = new (int Index, long Mod)[weights.Count];
        long allocated = 0;

        for (var i = 0; i < weights.Count; i++)
        {
            var numerator = (System.Int128)totalMinor * weights[i];
            shares[i] = (long)(numerator / totalWeight);
            remainders[i] = (i, (long)(numerator % totalWeight));
            allocated += shares[i];
        }

        var leftover = (int)(totalMinor - allocated);
        foreach (var item in remainders.OrderByDescending(r => r.Mod).ThenBy(r => r.Index).Take(leftover))
        {
            shares[item.Index] += 1L;
        }

        return shares;
    }

    public static void ValidateItemGroupSplit(long invoiceGrandTotalMinor, IReadOnlyList<long> groupTotalsMinor)
    {
        if (groupTotalsMinor.Sum() != invoiceGrandTotalMinor)
        {
            throw new InvalidOperationException($"SPLIT_CONSERVATION_ERROR: Split groups sum {groupTotalsMinor.Sum()} != invoice total {invoiceGrandTotalMinor}.");
        }
    }
}

public static class MenuScheduleResolver
{
    public static IReadOnlyList<MenuScheduleRule> ResolveActiveSchedules(
        IReadOnlyList<MenuScheduleRule> rules,
        TimeOnly outletLocalTime,
        DayOfWeek dayOfWeek)
    {
        return rules
            .Where(r => r.ActiveDays.Contains(dayOfWeek) && IsTimeWithinWindow(outletLocalTime, r.StartLocalTime, r.EndLocalTime))
            .OrderBy(r => r.PriorityOrder)
            .ToArray();
    }

    private static bool IsTimeWithinWindow(TimeOnly t, TimeOnly start, TimeOnly end) =>
        start <= end
            ? (t >= start && t <= end)
            : (t >= start || t <= end); // handles overnight happy hour windows cleanly
}

public static class TableDwellHeatmapCalculator
{
    public static TableHeatmapStatus Evaluate(
        Guid tableId,
        string tableCode,
        string occupancyStatus,
        DateTimeOffset? occupiedSinceUtc,
        int targetTurnMinutes,
        DateTimeOffset utcNow)
    {
        var safeTarget = Math.Max(15, targetTurnMinutes);
        if (!string.Equals(occupancyStatus, "OCCUPIED", StringComparison.OrdinalIgnoreCase) || occupiedSinceUtc is null)
        {
            return new TableHeatmapStatus(tableId, tableCode, occupancyStatus, 0, safeTarget, "#94A3B8", "CIRCLE", occupancyStatus);
        }

        var dwellMinutes = Math.Max(0, (int)Math.Floor((utcNow - occupiedSinceUtc.Value).TotalMinutes));
        if (dwellMinutes >= safeTarget)
        {
            return new TableHeatmapStatus(tableId, tableCode, "OCCUPIED", dwellMinutes, safeTarget, "#EF4444", "DIAMOND", $"OVERDUE ({dwellMinutes}m)");
        }

        if (dwellMinutes >= (safeTarget * 3) / 4)
        {
            return new TableHeatmapStatus(tableId, tableCode, "OCCUPIED", dwellMinutes, safeTarget, "#F59E0B", "TRIANGLE", $"CHECK TURN ({dwellMinutes}m)");
        }

        return new TableHeatmapStatus(tableId, tableCode, "OCCUPIED", dwellMinutes, safeTarget, "#22C55E", "CIRCLE", $"ACTIVE ({dwellMinutes}m)");
    }
}
