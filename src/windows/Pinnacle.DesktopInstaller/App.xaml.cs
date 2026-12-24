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
using Pinnacle.Ui.ViewModels;

namespace Pinnacle.DesktopInstaller;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var opts = InstallerCliOptions.Parse(e.Args);
        if (opts.Silent)
        {
            try
            {
                if (opts.UninstallMode)
                {
                    await InstallerEngine.UninstallAsync(opts.InstallDir, opts.RemoveData, new Progress<(int, string)>());
                }
                else
                {
                    var installOpts = new InstallOptions(
                        opts.InstallDir,
                        opts.CloudUrl,
                        opts.OwnerPin,
                        CreateDesktopShortcut: true,
                        CreateStartMenuShortcut: true,
                        LaunchAfterInstall: !opts.NoLaunch,
                        PayloadZipOverride: opts.PayloadPath);
                    await InstallerEngine.InstallAsync(installOpts, new Progress<(int, string)>());
                }
                Shutdown(0);
            }
            catch
            {
                Shutdown(1);
            }
            return;
        }

        var win = new MainWindow(opts);
        MainWindow = win;
        win.Show();
    }
}

public sealed record InstallerCliOptions(
    bool Silent,
    bool UninstallMode,
    bool RemoveData,
    bool NoLaunch,
    string InstallDir,
    string CloudUrl,
    string? OwnerPin,
    string? PayloadPath)
{
    public static InstallerCliOptions Parse(string[] args)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var installDir = DesktopLauncherConfig.ResolveDefaultInstallDirectory(localAppData);
        var cloudUrl = "http://127.0.0.1:5000";
        string? pin = null;
        string? payload = null;
        bool silent = false;
        bool uninstall = false;
        bool removeData = false;
        bool noLaunch = false;

        foreach (var raw in args)
        {
            if (raw.Equals("--silent", StringComparison.OrdinalIgnoreCase)) silent = true;
            else if (raw.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)) uninstall = true;
            else if (raw.Equals("--remove-data", StringComparison.OrdinalIgnoreCase)) removeData = true;
            else if (raw.Equals("--no-launch", StringComparison.OrdinalIgnoreCase)) noLaunch = true;
            else if (raw.StartsWith("--install-dir=", StringComparison.OrdinalIgnoreCase)) installDir = raw["--install-dir=".Length..].Trim().Trim('"');
            else if (raw.StartsWith("--cloud-url=", StringComparison.OrdinalIgnoreCase)) cloudUrl = raw["--cloud-url=".Length..].Trim().Trim('"');
            else if (raw.StartsWith("--pin=", StringComparison.OrdinalIgnoreCase)) pin = raw["--pin=".Length..].Trim().Trim('"');
            else if (raw.StartsWith("--payload=", StringComparison.OrdinalIgnoreCase)) payload = raw["--payload=".Length..].Trim().Trim('"');
        }

        return new InstallerCliOptions(silent, uninstall, removeData, noLaunch, installDir, DesktopLauncherConfig.NormalizeCloudUrl(cloudUrl), pin, payload);
    }
}
