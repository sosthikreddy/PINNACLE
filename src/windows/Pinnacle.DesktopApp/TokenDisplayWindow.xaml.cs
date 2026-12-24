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
using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace Pinnacle.DesktopApp;

public partial class TokenDisplayWindow : Window
{
    private readonly LocalHubRuntimeManager _hub;

    public TokenDisplayWindow(LocalHubRuntimeManager hub)
    {
        InitializeComponent();
        _hub = hub;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var userDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PINNACLE",
                "WebView2Cache");
            Directory.CreateDirectory(userDataDir);

            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            await TokenWebView.EnsureCoreWebView2Async(env);
            TokenWebView.Source = new Uri(_hub.BuildDesktopPosUrl("/local-pos/token-display", includeDesktopPin: false));
        }
        catch (Exception ex)
        {
            FallbackBoard.Visibility = Visibility.Visible;
            TxtFallbackDetail.Text = $"Open http://127.0.0.1:{_hub.Settings.LocalPosPort}/local-pos/token-display in Chrome/Edge ({ex.Message}).";
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        try
        {
            TokenWebView.Dispose();
        }
        catch
        {
            // Ignore disposal timing
        }
    }
}
