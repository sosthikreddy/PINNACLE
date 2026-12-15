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

using Pinnacle.Domain.Pos;

namespace Pinnacle.Domain.Analytics;

public enum ReportDataSource
{
    LOCAL_LIVE = 0,
    SYNCED_CLOUD = 1,
    PARTIAL_SYNC = 2
}

public sealed record OutletFreshnessStatus(Guid OutletId, DateTimeOffset LastSyncedUtc, bool IsStale);

public enum MenuQuadrant
{
    Star = 0,
    Plowhorse = 1,
    Puzzle = 2,
    Dog = 3
}

public sealed record MenuItemSalesInput(string ItemName, int UnitsSold, long UnitSellPriceMinor, long UnitFoodCostMinor, int ModifierAttachedUnits);

public sealed record MenuEngineeringClassification(
    string ItemName,
    int UnitsSold,
    long UnitContributionMinor,
    long TotalContributionMinor,
    decimal ModifierAttachRate,
    MenuQuadrant Quadrant,
    long SimulatedMarginLiftMinor);

public sealed record MarketBasketPair(string ItemA, string ItemB, int CoOccurrences, decimal Confidence, decimal Lift);

public sealed record StationSlaStats(string StationId, int SampleCount, int P50Seconds, int P90Seconds);

public sealed record RfmCohortMetric(string CohortLabel, int CustomerCount, double AvgRecencyDays, long TotalSpendMinor);

public sealed record ProfitRecoveryOpportunity(string Category, string Description, long EstimatedWeeklyImpactMinor);

public sealed record TipParticipantWeight(Guid EmployeeUserId, long WeightUnits);

public sealed record TipShareResult(Guid EmployeeUserId, long AmountMinor);

public sealed record LossPreventionAnomalyAlert(string AnomalyType, string Severity, Guid? ActorUserId, string Summary);

/// <summary>
/// Section 10.3 Deterministic Zero-PII Business Optimization, Tip Pooling, SLA &amp; Loss-Prevention Analytics Engine.
/// </summary>
public static class BusinessOptimizationEngine
{
    public static IReadOnlyList<MenuEngineeringClassification> AnalyzeMenuEngineering(
        IReadOnlyList<MenuItemSalesInput> items,
        long simulatedPriceIncreaseMinor = 1000)
    {
        if (items.Count == 0) return Array.Empty<MenuEngineeringClassification>();

        var avgPopularity = items.Average(i => (double)i.UnitsSold);
        var avgContribution = items.Average(i => (double)(i.UnitSellPriceMinor - i.UnitFoodCostMinor));

        return items.Select(i =>
        {
            var contrib = i.UnitSellPriceMinor - i.UnitFoodCostMinor;
            var highPop = i.UnitsSold >= avgPopularity;
            var highMargin = contrib >= avgContribution;
            var quadrant = (highPop, highMargin) switch
            {
                (true, true) => MenuQuadrant.Star,
                (true, false) => MenuQuadrant.Plowhorse,
                (false, true) => MenuQuadrant.Puzzle,
                (false, false) => MenuQuadrant.Dog
            };
            var attachRate = i.UnitsSold > 0 ? Math.Round((decimal)i.ModifierAttachedUnits / i.UnitsSold, 4) : 0m;
            var lift = checked(i.UnitsSold * simulatedPriceIncreaseMinor);
            return new MenuEngineeringClassification(i.ItemName, i.UnitsSold, contrib, checked(contrib * i.UnitsSold), attachRate, quadrant, lift);
        }).ToArray();
    }

    public static IReadOnlyList<MarketBasketPair> ComputeMarketBasketAffinity(IReadOnlyList<IReadOnlyList<string>> orderBaskets)
    {
        var n = orderBaskets.Count;
        if (n == 0) return Array.Empty<MarketBasketPair>();

        var itemCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var pairCounts = new Dictionary<(string A, string B), int>();

        foreach (var basket in orderBaskets)
        {
            var distinct = basket.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            foreach (var item in distinct)
            {
                itemCounts[item] = itemCounts.GetValueOrDefault(item) + 1;
            }
            for (var i = 0; i < distinct.Length; i++)
            {
                for (var j = i + 1; j < distinct.Length; j++)
                {
                    var key = (distinct[i], distinct[j]);
                    pairCounts[key] = pairCounts.GetValueOrDefault(key) + 1;
                }
            }
        }

        return pairCounts
            .Select(kv =>
            {
                var countA = itemCounts[kv.Key.A];
                var countB = itemCounts[kv.Key.B];
                var conf = Math.Round((decimal)kv.Value / countA, 4);
                var probB = (decimal)countB / n;
                var lift = probB > 0m ? Math.Round(conf / probB, 4) : 0m;
                return new MarketBasketPair(kv.Key.A, kv.Key.B, kv.Value, conf, lift);
            })
            .OrderByDescending(p => p.Lift)
            .ThenByDescending(p => p.CoOccurrences)
            .ToArray();
    }

    public static decimal ComputeRevPash(long dineInNetRevenueMinor, int totalAvailableSeats, decimal operatingHours)
    {
        if (totalAvailableSeats <= 0 || operatingHours <= 0m) return 0m;
        return Math.Round((dineInNetRevenueMinor / 100m) / (totalAvailableSeats * operatingHours), 2);
    }

    public static decimal ComputeSplh(long netRevenueMinor, decimal totalLaborHours)
    {
        if (totalLaborHours <= 0m) return 0m;
        return Math.Round((netRevenueMinor / 100m) / totalLaborHours, 2);
    }

    public static StationSlaStats ComputeStationPercentiles(string stationId, IReadOnlyList<int> prepDurationsSeconds)
    {
        if (prepDurationsSeconds.Count == 0) return new StationSlaStats(stationId, 0, 0, 0);
        var sorted = prepDurationsSeconds.OrderBy(x => x).ToArray();
        var p50 = sorted[(int)Math.Ceiling(sorted.Length * 0.50) - 1];
        var p90 = sorted[(int)Math.Ceiling(sorted.Length * 0.90) - 1];
        return new StationSlaStats(stationId, sorted.Length, p50, p90);
    }

    /// <summary>
    /// Reuses largest-remainder exact integer distribution (Section 10.3: pooled tips ALWAYS sum to exactly 100%).
    /// </summary>
    public static IReadOnlyList<TipShareResult> DistributeTipPoolExact(long totalTipPoolMinor, IReadOnlyList<TipParticipantWeight> participants)
    {
        if (participants.Count == 0) return Array.Empty<TipShareResult>();
        var weights = participants.Select(p => p.WeightUnits).ToArray();
        var shares = BillSplitAllocator.SplitByLongWeights(totalTipPoolMinor, weights);
        return participants.Select((p, idx) => new TipShareResult(p.EmployeeUserId, shares[idx])).ToArray();
    }

    public static IReadOnlyList<ProfitRecoveryOpportunity> RankTopFiveOpportunities(IReadOnlyList<ProfitRecoveryOpportunity> candidates) =>
        candidates.OrderByDescending(c => c.EstimatedWeeklyImpactMinor).Take(5).ToArray();
}
