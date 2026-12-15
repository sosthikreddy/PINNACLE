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

using Pinnacle.Domain.Analytics;
using Pinnacle.Domain.Enums;

namespace Pinnacle.Ui.ViewModels;

public sealed record ConsentTierCard(
    DataBoundaryMode Mode,
    string Title,
    string ScopeExplanation,
    bool IsSelected);

/// <summary>
/// Step 4.3 Owner Studio &amp; Remote Mobile Reporting Consent Gate, Pause Toggle, Cloud Purge &amp; Freshness ViewModel.
/// </summary>
public sealed class SyncConsentAndFreshnessViewModel
{
    public DataBoundaryMode ActiveMode { get; private set; } = DataBoundaryMode.ModeA_StrictLocalOnly;
    public bool IsPaused { get; private set; }
    public ReportDataSource ProvenanceBadge { get; private set; } = ReportDataSource.LOCAL_LIVE;
    public string FreshnessBanner { get; private set; } = "Strict Local-Only (Mode A): 0 bytes leave the outlet LAN.";
    public IReadOnlyList<OutletFreshnessStatus> OutletFreshness { get; private set; } = Array.Empty<OutletFreshnessStatus>();

    public IReadOnlyList<ConsentTierCard> GetTierCards() =>
    [
        new(DataBoundaryMode.ModeA_StrictLocalOnly, "Mode A: Strict Local-Only (Default)", "100% of operational data, bills, CRM, and media remain strictly on the outlet LAN Hub.", ActiveMode == DataBoundaryMode.ModeA_StrictLocalOnly),
        new(DataBoundaryMode.ModeB_ZeroKnowledgeCloudDr, "Mode B: Zero-Knowledge Encrypted DR", "Encrypted AES-256-GCM snapshots held in cloud; Cloud Platform cannot decrypt.", ActiveMode == DataBoundaryMode.ModeB_ZeroKnowledgeCloudDr),
        new(DataBoundaryMode.ModeC_OptInAggregatedSync, "Mode C: Zero-PII Cloud Financial Summaries", "Enables Owner multi-outlet mobile financial reporting with strictly zero customer PII.", ActiveMode == DataBoundaryMode.ModeC_OptInAggregatedSync),
        new(DataBoundaryMode.ModeD_OptInFullAndLoyaltySync, "Mode D: Multi-Outlet Opt-In CRM & Loyalty", "Shares opt-in multi-outlet customer loyalty wallets across consented outlets.", ActiveMode == DataBoundaryMode.ModeD_OptInFullAndLoyaltySync)
    ];

    public void ApplySyncState(DataBoundaryMode mode, bool paused, ReportDataSource badge, IReadOnlyList<OutletFreshnessStatus> freshness)
    {
        ActiveMode = mode;
        IsPaused = paused;
        ProvenanceBadge = badge;
        OutletFreshness = freshness;
        FreshnessBanner = paused
            ? "Cloud Sync PAUSED by Owner. Local POS & Attendance remain 100% operational."
            : badge switch
            {
                ReportDataSource.PARTIAL_SYNC => "PARTIAL_SYNC: Some outlets are stale or offline — check per-outlet timestamps.",
                ReportDataSource.SYNCED_CLOUD => $"SYNCED_CLOUD: All consented outlets reporting live ({freshness.Count} outlets).",
                _ => "LOCAL_LIVE: Connected directly to authoritative outlet Hub."
            };
    }
}
