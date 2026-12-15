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

namespace Pinnacle.Ui.ViewModels;

/// <summary>
/// Shared WCAG 2.1 AA touch ergonomics and Obsidian Slate / Warm Gold brand tokens for Windows WinUI 3 apps.
/// </summary>
public static class WinUiDesignTokens
{
    public const double MinTouchTargetDip = 48.0;
    public const string ObsidianSlateHex = "#0F172A";
    public const string MidnightNavyHex = "#1E293B";
    public const string WarmGoldHex = "#D4AF37";
    public const string ChampagneGoldHex = "#F3D37A";
    public const string CrispIvoryHex = "#F8FAFC";
}

public enum SlaVisualSeverity
{
    OnTime = 0,
    Warning = 1,
    Breach = 2
}

/// <summary>
/// Color-blind-safe status indicator pairing Color + Shape + Text across KDS and Floor Heatmaps.
/// </summary>
public sealed record AccessibleStatusBadge(string ColorHex, string ShapeGlyph, string Label);

public static class AccessibleSlaFormatter
{
    public static AccessibleStatusBadge FormatPrepSla(TimeSpan elapsed, TimeSpan targetSla)
    {
        if (elapsed >= targetSla)
        {
            return new AccessibleStatusBadge("#EF4444", "DIAMOND", $"OVERDUE ({(int)elapsed.TotalMinutes}m)");
        }

        if (elapsed >= TimeSpan.FromTicks((long)(targetSla.Ticks * 0.75)))
        {
            return new AccessibleStatusBadge("#F59E0B", "TRIANGLE", $"WARN ({(int)elapsed.TotalMinutes}m)");
        }

        return new AccessibleStatusBadge("#22C55E", "CIRCLE", $"ON TIME ({(int)elapsed.TotalMinutes}m)");
    }
}
