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

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Pinnacle.Ui.ViewModels;

namespace Pinnacle.DesktopApp;

public partial class MainWindow : Window
{
    private readonly LocalHubRuntimeManager _hub;
    private readonly DispatcherTimer _pollTimer;
    private TokenDisplayWindow? _tokenWindow;
    private bool _webViewReady;
    private string _currentWorkspacePath = "/local-pos/";

    public MainWindow()
    {
        InitializeComponent();
        _hub = new LocalHubRuntimeManager(App.OverrideDataDir);
        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _pollTimer.Tick += async (_, _) => ApplySnapshot(await _hub.FetchStatusAsync());
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        PopulateSettingsInputs();
        _currentWorkspacePath = App.InitialWorkspace switch
        {
            DesktopWorkspace.MenuStudio => "/menu-studio/",
            DesktopWorkspace.GuestQr => "/guest/",
            _ => "/local-pos/"
        };

        var snap = await _hub.EnsureStartedAsync();
        ApplySnapshot(snap);

        if (!snap.Online)
        {
            TxtBootTitle.Text = "Local Outlet Hub Failed to Start";
            TxtBootSubtitle.Text = snap.ErrorMessage ?? "Check Hub & LAN Settings or open logs.";
            BtnFallbackBrowser.Visibility = Visibility.Visible;
            AlertStrip.Visibility = Visibility.Visible;
            TxtAlertStrip.Text = TxtBootSubtitle.Text;
            _pollTimer.Start();
            return;
        }

        if (App.InitialWorkspace == DesktopWorkspace.TokenDisplay)
        {
            OpenTokenDisplayWindow();
        }

        await InitializeWebViewAndNavigateAsync(_currentWorkspacePath);
        _pollTimer.Start();
    }

    private async Task InitializeWebViewAndNavigateAsync(string workspacePath)
    {
        _currentWorkspacePath = workspacePath;
        var targetUrl = _hub.BuildDesktopPosUrl(workspacePath, includeDesktopPin: true);

        try
        {
            if (!_webViewReady)
            {
                var userDataDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PINNACLE",
                    "WebView2Cache");
                Directory.CreateDirectory(userDataDir);

                var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
                await PosWebView.EnsureCoreWebView2Async(env);
                PosWebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                PosWebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                PosWebView.CoreWebView2.NewWindowRequested += (_, args) =>
                {
                    args.Handled = true;
                    Process.Start(new ProcessStartInfo(args.Uri) { UseShellExecute = true });
                };
                PosWebView.NavigationCompleted += (_, navArgs) =>
                {
                    if (navArgs.IsSuccess)
                    {
                        BootOverlay.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        TxtBootTitle.Text = "Could Not Render Counter Screen";
                        TxtBootSubtitle.Text = $"WebView2 status: {navArgs.WebErrorStatus}. Use the button below to launch in browser.";
                        BtnFallbackBrowser.Visibility = Visibility.Visible;
                    }
                };
                _webViewReady = true;
            }

            PosWebView.Source = new Uri(targetUrl);
        }
        catch (Exception ex)
        {
            TxtBootTitle.Text = "WebView2 Runtime Unavailable";
            TxtBootSubtitle.Text = $"Embedded POS browser could not start ({ex.Message}). You can open PINNACLE POS in Chrome/Edge below.";
            BtnFallbackBrowser.Visibility = Visibility.Visible;
            AlertStrip.Visibility = Visibility.Visible;
            TxtAlertStrip.Text = TxtBootSubtitle.Text;
        }
    }

    private void PopulateSettingsInputs()
    {
        TxtCfgCloudUrl.Text = _hub.Settings.CloudControlPlaneUrl;
        TxtCfgOwnerPin.Text = _hub.OwnerPin;
        TxtCfgPort.Text = _hub.Settings.LocalPosPort.ToString();
        TxtCfgDataDir.Text = _hub.Settings.OutletDataDir;

        var lan = _hub.GetPrimaryLanUrl();
        FooterLanText.Text = $"LAN Pair: {lan}";
        TxtAndroidLanPair.Text = lan;
    }

    private void ApplySnapshot(HubStatusSnapshot snap)
    {
        StatusDot.Fill = snap.Online
            ? new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81))
            : new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
        StatusText.Text = snap.Online
            ? $"{snap.HubStateLabel} • {snap.MenuCount} Menu Items • {snap.TodayOrdersCount} Orders"
            : snap.HubStateLabel;

        var outletSuffix = string.IsNullOrWhiteSpace(snap.OutletName) ? string.Empty : $" ({snap.OutletName})";
        LicenseBadgeText.Text = $"LICENSE: {snap.LicenseStatus}{outletSuffix}";
    }

    private void SetActiveButton(Button activeBtn)
    {
        foreach (var btn in new[] { BtnNavPos, BtnNavMenu, BtnNavGuest, BtnNavSettings })
        {
            btn.Tag = ReferenceEquals(btn, activeBtn) ? "Active" : null;
        }
    }

    private async void NavPos_Click(object sender, RoutedEventArgs e)
    {
        PanelSettings.Visibility = Visibility.Collapsed;
        PanelWebPos.Visibility = Visibility.Visible;
        SetActiveButton(BtnNavPos);
        await InitializeWebViewAndNavigateAsync("/local-pos/");
    }

    private async void NavMenu_Click(object sender, RoutedEventArgs e)
    {
        PanelSettings.Visibility = Visibility.Collapsed;
        PanelWebPos.Visibility = Visibility.Visible;
        SetActiveButton(BtnNavMenu);
        await InitializeWebViewAndNavigateAsync("/menu-studio/");
    }

    private async void NavGuest_Click(object sender, RoutedEventArgs e)
    {
        PanelSettings.Visibility = Visibility.Collapsed;
        PanelWebPos.Visibility = Visibility.Visible;
        SetActiveButton(BtnNavGuest);
        await InitializeWebViewAndNavigateAsync("/guest/");
    }

    private void NavSettings_Click(object sender, RoutedEventArgs e)
    {
        PanelWebPos.Visibility = Visibility.Collapsed;
        PanelSettings.Visibility = Visibility.Visible;
        SetActiveButton(BtnNavSettings);
    }

    private void PopOutToken_Click(object sender, RoutedEventArgs e) => OpenTokenDisplayWindow();

    private void OpenTokenDisplayWindow()
    {
        if (_tokenWindow is { IsLoaded: true })
        {
            _tokenWindow.Activate();
            return;
        }

        _tokenWindow = new TokenDisplayWindow(_hub);
        _tokenWindow.Closed += (_, _) => _tokenWindow = null;
        _tokenWindow.Show();
    }

    private async void SyncNow_Click(object sender, RoutedEventArgs e)
    {
        BtnSyncTop.IsEnabled = false;
        BtnSyncTop.Content = "Syncing...";
        try
        {
            await _hub.SyncNowAsync();
            var snap = await _hub.FetchStatusAsync();
            ApplySnapshot(snap);
            if (_webViewReady) PosWebView.Reload();
        }
        finally
        {
            BtnSyncTop.Content = "Sync Cloud";
            BtnSyncTop.IsEnabled = true;
        }
    }

    private void ReloadPos_Click(object sender, RoutedEventArgs e)
    {
        if (_webViewReady)
        {
            PosWebView.Reload();
        }
    }

    private void OpenInBrowser_Click(object sender, RoutedEventArgs e)
    {
        var url = _hub.BuildDesktopPosUrl(_currentWorkspacePath, includeDesktopPin: true);
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private void OpenCloudPortal_Click(object sender, RoutedEventArgs e)
    {
        var url = DesktopLauncherConfig.BuildWorkspaceUrl(_hub.Settings, DesktopWorkspace.OwnerPortal);
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private async void SaveHubSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!DesktopLauncherConfig.ValidatePin(TxtCfgOwnerPin.Text, out var pinErr))
        {
            TxtSettingsStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
            TxtSettingsStatus.Text = pinErr;
            return;
        }

        if (!int.TryParse(TxtCfgPort.Text.Trim(), out var port) || port < 1024 || port > 65535)
        {
            TxtSettingsStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
            TxtSettingsStatus.Text = "Local Port must be between 1024 and 65535.";
            return;
        }

        var nextSettings = _hub.Settings with
        {
            CloudControlPlaneUrl = DesktopLauncherConfig.NormalizeCloudUrl(TxtCfgCloudUrl.Text),
            LocalPosPort = port
        };

        TxtSettingsStatus.Text = "Restarting Local Hub services...";
        var snap = await _hub.RestartManagedServicesAsync(nextSettings, TxtCfgOwnerPin.Text);
        PopulateSettingsInputs();
        ApplySnapshot(snap);
        TxtSettingsStatus.Foreground = snap.Online
            ? new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81))
            : new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
        TxtSettingsStatus.Text = snap.Online
            ? $"Saved settings cleanly and restarted Local Hub on :{port}."
            : snap.ErrorMessage ?? "Saved settings, but Local Hub failed to start.";

        if (snap.Online && _webViewReady)
        {
            PosWebView.Source = new Uri(_hub.BuildDesktopPosUrl(_currentWorkspacePath, includeDesktopPin: true));
        }
    }

    private void CopyOwnerPin_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(TxtCfgOwnerPin.Text.Trim());
        TxtSettingsStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
        TxtSettingsStatus.Text = "Owner PIN copied to clipboard.";
    }

    private void CopyLanUrl_Click(object sender, RoutedEventArgs e)
    {
        var lan = _hub.GetPrimaryLanUrl();
        Clipboard.SetText(lan);
        TxtSettingsStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
        TxtSettingsStatus.Text = $"Copied Android LAN URL: {lan}";
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_hub.Settings.OutletDataDir);
        Process.Start(new ProcessStartInfo("explorer.exe", _hub.Settings.OutletDataDir) { UseShellExecute = true });
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5 && _webViewReady)
        {
            PosWebView.Reload();
            e.Handled = true;
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _pollTimer.Stop();
        _tokenWindow?.Close();
        _hub.Dispose();
    }
}
