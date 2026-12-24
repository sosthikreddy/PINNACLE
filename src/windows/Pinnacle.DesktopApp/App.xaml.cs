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

using System.Windows;
using System.Windows.Threading;
using Pinnacle.Ui.ViewModels;

namespace Pinnacle.DesktopApp;

public partial class App : Application
{
    public static DesktopWorkspace InitialWorkspace { get; private set; } = DesktopWorkspace.CounterPos;
    public static string? OverrideDataDir { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        foreach (var arg in e.Args)
        {
            if (arg.StartsWith("--workspace=", StringComparison.OrdinalIgnoreCase))
            {
                var raw = arg["--workspace=".Length..].Trim().ToLowerInvariant();
                InitialWorkspace = raw switch
                {
                    "token" or "token-display" => DesktopWorkspace.TokenDisplay,
                    "studio" or "menu-studio" => DesktopWorkspace.MenuStudio,
                    "guest" => DesktopWorkspace.GuestQr,
                    "apps" => DesktopWorkspace.AndroidApps,
                    "portal" => DesktopWorkspace.OwnerPortal,
                    _ => DesktopWorkspace.CounterPos
                };
            }
            else if (arg.StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
            {
                var dir = arg["--data-dir=".Length..].Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    OverrideDataDir = dir;
                }
            }
        }

        base.OnStartup(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            $"PINNACLE Desktop encountered an unexpected error:\n\n{e.Exception.Message}",
            "PINNACLE Desktop",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }
}
