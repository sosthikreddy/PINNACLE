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

namespace Pinnacle.Ui.ViewModels;

public sealed record PickupOrderTile(
    Guid OrderId,
    string OrderNumber,
    string Status,
    Guid? HeroMediaId);

/// <summary>
/// Shared WinUI 3 ViewModel driving Visual Floor Plan Editor coordinates, dwell heatmaps, split bill previews &amp; hero_1080 pickup display.
/// </summary>
public sealed class FloorPlanAndSplitViewModel
{
    public IReadOnlyList<TableHeatmapStatus> EvaluateFloorHeatmap(
        IReadOnlyList<(TableLayoutNode Node, string OccupancyStatus, DateTimeOffset? OccupiedSinceUtc)> tables,
        DateTimeOffset utcNow) =>
        tables
            .Select(t => TableDwellHeatmapCalculator.Evaluate(t.Node.TableId, t.Node.TableCode, t.OccupancyStatus, t.OccupiedSinceUtc, t.Node.TargetTurnMinutes, utcNow))
            .ToArray();

    public IReadOnlyList<long> CalculateEqualSplit(long grandTotalMinor, int seatCount) =>
        BillSplitAllocator.SplitEqual(grandTotalMinor, seatCount);

    public IReadOnlyList<long> CalculateRatioSplit(long grandTotalMinor, IReadOnlyList<long> weights) =>
        BillSplitAllocator.SplitByLongWeights(grandTotalMinor, weights);

    public string CounterDisplayProfileKey => "hero_1080";

    public int ComputeFastItemHoldSeconds(int longestItemPrepSeconds, int fastItemHoldWindowSeconds) =>
        Math.Max(0, longestItemPrepSeconds - fastItemHoldWindowSeconds);
}
