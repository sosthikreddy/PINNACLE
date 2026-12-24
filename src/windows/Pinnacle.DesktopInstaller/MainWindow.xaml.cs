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

public partial class MainWindow : Window
{
    private readonly InstallerCliOptions _cli;
    private bool _finished;

    public MainWindow(InstallerCliOptions cli)
    {
        InitializeComponent();
        _cli = cli;

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dataDir = DesktopLauncherConfig.ResolveDefaultDataDirectory(localAppData);
        var cfg = DesktopLauncherConfig.LoadOrDefault(DesktopLauncherConfig.ResolveDefaultConfigFile(localAppData), dataDir);
        var initialPin = DesktopLauncherConfig.ReadOrInitializeOwnerPin(dataDir, cli.OwnerPin);

        TxtInstallDir.Text = cli.InstallDir;
        TxtCloudUrl.Text = string.IsNullOrWhiteSpace(cli.CloudUrl) ? cfg.CloudControlPlaneUrl : cli.CloudUrl;
        TxtOwnerPin.Text = initialPin;

        if (cli.UninstallMode)
        {
            PanelInstall.Visibility = Visibility.Collapsed;
            PanelUninstall.Visibility = Visibility.Visible;
            TxtHeaderTitle.Text = "Uninstall PINNACLE Desktop";
            TxtHeaderSubtitle.Text = "Removes application binaries and shortcuts while keeping your restaurant data safe unless selected.";
            TxtUninstallDir.Text = $"Target: {cli.InstallDir}";
            BtnAction.Content = "Uninstall PINNACLE Desktop";
            BtnAction.Background = System.Windows.Media.Brushes.IndianRed;
            BtnAction.Foreground = System.Windows.Media.Brushes.White;
        }
    }

    private async void Action_Click(object sender, RoutedEventArgs e)
    {
        if (_finished)
        {
            Close();
            return;
        }

        BtnAction.IsEnabled = false;
        try
        {
            if (_cli.UninstallMode)
            {
                var progress = new Progress<(int Percent, string Message)>(p =>
                {
                    UninstallProgress.Value = p.Percent;
                    TxtUninstallStatus.Text = p.Message;
                });

                await InstallerEngine.UninstallAsync(
                    _cli.InstallDir,
                    ChkRemoveData.IsChecked == true,
                    progress);

                _finished = true;
                BtnAction.Content = "Done";
                BtnAction.IsEnabled = true;
                return;
            }

            if (!DesktopLauncherConfig.ValidatePin(TxtOwnerPin.Text, out var pinErr))
            {
                TxtProgressStatus.Text = pinErr;
                BtnAction.IsEnabled = true;
                return;
            }

            var installProgress = new Progress<(int Percent, string Message)>(p =>
            {
                InstallProgress.Value = p.Percent;
                TxtPercent.Text = $"{p.Percent}%";
                TxtProgressStatus.Text = p.Message;
            });

            var opts = new InstallOptions(
                InstallDir: TxtInstallDir.Text.Trim(),
                CloudUrl: TxtCloudUrl.Text.Trim(),
                OwnerPin: TxtOwnerPin.Text.Trim(),
                CreateDesktopShortcut: ChkDesktopShortcut.IsChecked == true,
                CreateStartMenuShortcut: ChkStartMenuShortcut.IsChecked == true,
                LaunchAfterInstall: ChkLaunchAfter.IsChecked == true,
                PayloadZipOverride: _cli.PayloadPath);

            await InstallerEngine.InstallAsync(opts, installProgress);
            _finished = true;
            BtnAction.Content = "Finish & Close";
            BtnAction.IsEnabled = true;
        }
        catch (Exception ex)
        {
            TxtProgressStatus.Text = $"Setup failed: {ex.Message}";
            TxtUninstallStatus.Text = $"Uninstall failed: {ex.Message}";
            BtnAction.IsEnabled = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
