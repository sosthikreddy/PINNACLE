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

namespace Pinnacle.Domain.Analytics;

public sealed record DailyItemSalesAggregate(string ItemName, DateOnly Date, decimal QuantitySold, int CoversCount);

public sealed record IngredientBomRatio(string ItemName, string IngredientName, string Unit, decimal QtyPerDish, decimal OnHandQty);

public sealed record DailyPrepForecast(string ItemName, DateOnly ForecastDate, decimal PredictedUnits);

public sealed record SuggestedPoItem(string IngredientName, string Unit, decimal Predicted7DayNeed, decimal OnHandQty, decimal SuggestedOrderQty);

public sealed record DailyStaffingForecast(DateOnly ForecastDate, int PredictedCovers, int RecommendedFloorStaff, int RecommendedKitchenStaff);

public sealed record Offline7DayForecastReport(
    DateOnly GeneratedFromDate,
    bool ExecutedCompletelyOfflineZeroPii,
    IReadOnlyList<DailyPrepForecast> PrepPlan,
    IReadOnlyList<SuggestedPoItem> SuggestedPurchaseOrders,
    IReadOnlyList<DailyStaffingForecast> StaffingPlan);

/// <summary>
/// Step 5.3 On-Premise Zero-PII 7-Day Forecasting Engine (seasonal day-of-week + EWMA smoothing; zero external network or PII).
/// </summary>
public static class OfflineForecastingEngine
{
    public static Offline7DayForecastReport Generate7DayForecast(
        DateOnly asOfDate,
        IReadOnlyList<DailyItemSalesAggregate> anonymizedHistory,
        IReadOnlyList<IngredientBomRatio> bomRatios)
    {
        var items = anonymizedHistory.Select(h => h.ItemName).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var prepPlan = new List<DailyPrepForecast>();
        var totalItemDemand = new Dictionary<string, decimal>(StringComparer.Ordinal);

        foreach (var item in items)
        {
            var itemRows = anonymizedHistory.Where(h => h.ItemName == item).OrderBy(h => h.Date).ToList();
            decimal overallAvg = itemRows.Count > 0 ? itemRows.Average(r => r.QuantitySold) : 0m;
            if (overallAvg <= 0m) continue;

            // Day-of-week seasonal index (Sun..Sat) combined with recency-weighted exponential average
            var dowFactors = new Dictionary<DayOfWeek, decimal>();
            foreach (DayOfWeek dow in Enum.GetValues<DayOfWeek>())
            {
                var matching = itemRows.Where(r => r.Date.DayOfWeek == dow).ToList();
                dowFactors[dow] = matching.Count > 0 ? matching.Average(m => m.QuantitySold) / overallAvg : 1.0m;
            }

            decimal ewmaLevel = itemRows[0].QuantitySold;
            const decimal alpha = 0.35m;
            foreach (var row in itemRows)
            {
                var deseasonalized = row.QuantitySold / Math.Max(0.25m, dowFactors[row.Date.DayOfWeek]);
                ewmaLevel = alpha * deseasonalized + (1m - alpha) * ewmaLevel;
            }

            decimal sum7Day = 0m;
            for (int d = 1; d <= 7; d++)
            {
                var forecastDate = asOfDate.AddDays(d);
                var predicted = Math.Round(ewmaLevel * dowFactors[forecastDate.DayOfWeek], 2, MidpointRounding.AwayFromZero);
                prepPlan.Add(new DailyPrepForecast(item, forecastDate, predicted));
                sum7Day += predicted;
            }
            totalItemDemand[item] = sum7Day;
        }

        // Suggested PO calculation net of current stock on hand
        var poList = new List<SuggestedPoItem>();
        foreach (var ingGroup in bomRatios.GroupBy(b => (b.IngredientName, b.Unit, b.OnHandQty)))
        {
            decimal need = 0m;
            foreach (var b in ingGroup)
            {
                if (totalItemDemand.TryGetValue(b.ItemName, out var dishForecast))
                {
                    need += dishForecast * b.QtyPerDish;
                }
            }
            need = Math.Round(need, 3, MidpointRounding.AwayFromZero);
            decimal orderQty = Math.Max(0m, Math.Round(need - ingGroup.Key.OnHandQty, 3, MidpointRounding.AwayFromZero));
            poList.Add(new SuggestedPoItem(ingGroup.Key.IngredientName, ingGroup.Key.Unit, need, ingGroup.Key.OnHandQty, orderQty));
        }

        // Daily staffing plan by predicted cover volume
        var coversByDate = anonymizedHistory
            .GroupBy(h => h.Date)
            .Select(g => new { Date = g.Key, Covers = g.Max(x => x.CoversCount) })
            .OrderBy(x => x.Date)
            .ToList();
        double avgCovers = coversByDate.Count > 0 ? coversByDate.Average(c => (double)c.Covers) : 0;

        var staffing = new List<DailyStaffingForecast>();
        for (int d = 1; d <= 7; d++)
        {
            var dt = asOfDate.AddDays(d);
            var dowMatch = coversByDate.Where(c => c.Date.DayOfWeek == dt.DayOfWeek).ToList();
            int predictedCovers = (int)Math.Round(dowMatch.Count > 0 ? dowMatch.Average(c => (double)c.Covers) : avgCovers);
            int floorStaff = Math.Max(1, (int)Math.Ceiling(predictedCovers / 25.0));
            int kitchenStaff = Math.Max(1, (int)Math.Ceiling(predictedCovers / 30.0));
            staffing.Add(new DailyStaffingForecast(dt, predictedCovers, floorStaff, kitchenStaff));
        }

        return new Offline7DayForecastReport(asOfDate, true, prepPlan, poList, staffing);
    }
}
