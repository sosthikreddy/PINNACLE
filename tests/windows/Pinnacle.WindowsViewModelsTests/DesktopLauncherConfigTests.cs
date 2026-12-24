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

using Pinnacle.Ui.ViewModels;
using Xunit;

namespace Pinnacle.WindowsViewModelsTests;

public sealed class DesktopLauncherConfigTests
{
    [Fact]
    public void NormalizeCloudUrl_StripsTrailingSlash_AndRejectsInvalidSchemes()
    {
        Assert.Equal("https://api.pinnaclepos.in", DesktopLauncherConfig.NormalizeCloudUrl("https://api.pinnaclepos.in///"));
        Assert.Equal("http://127.0.0.1:5000", DesktopLauncherConfig.NormalizeCloudUrl("javascript:alert(1)"));
        Assert.Equal("http://127.0.0.1:5000", DesktopLauncherConfig.NormalizeCloudUrl(""));
    }

    [Fact]
    public void ValidatePin_EnforcesLengthAndNoWhitespace()
    {
        Assert.False(DesktopLauncherConfig.ValidatePin("", out _));
        Assert.False(DesktopLauncherConfig.ValidatePin("12345", out _));
        Assert.False(DesktopLauncherConfig.ValidatePin("123 456", out _));
        Assert.False(DesktopLauncherConfig.ValidatePin("1234567890123", out _));
        Assert.True(DesktopLauncherConfig.ValidatePin("654321", out _));
    }

    [Fact]
    public void BuildWorkspaceUrl_MapsLocalAndCloudDestinationsCorrectly()
    {
        var cfg = new DesktopLauncherSettings(
            CloudControlPlaneUrl: "https://cloud.pinnacle.test/",
            LocalPosPort: 5088);

        Assert.Equal("http://127.0.0.1:5088/local-pos/", DesktopLauncherConfig.BuildWorkspaceUrl(cfg, DesktopWorkspace.CounterPos));
        Assert.Equal("http://127.0.0.1:5088/local-pos/token-display", DesktopLauncherConfig.BuildWorkspaceUrl(cfg, DesktopWorkspace.TokenDisplay));
        Assert.Equal("http://127.0.0.1:5088/menu-studio/", DesktopLauncherConfig.BuildWorkspaceUrl(cfg, DesktopWorkspace.MenuStudio));
        Assert.Equal("http://127.0.0.1:5088/guest/", DesktopLauncherConfig.BuildWorkspaceUrl(cfg, DesktopWorkspace.GuestQr));
        Assert.Equal("http://127.0.0.1:5088/?view=apps", DesktopLauncherConfig.BuildWorkspaceUrl(cfg, DesktopWorkspace.AndroidApps));
        Assert.Equal("https://cloud.pinnacle.test/portal/dashboard", DesktopLauncherConfig.BuildWorkspaceUrl(cfg, DesktopWorkspace.OwnerPortal));
    }

    [Fact]
    public void SaveAtomicAndLoadOrDefault_PersistsSettingsAndOwnerPinRoundTrip()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "pnc-desktop-cfg-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cfgPath = DesktopLauncherConfig.ResolveDefaultConfigFile(tmpDir);
            var dataDir = DesktopLauncherConfig.ResolveDefaultDataDirectory(tmpDir);
            var saved = new DesktopLauncherSettings("https://portal.demo.local/", 5099, 5499, dataDir, "TokenDisplay");

            DesktopLauncherConfig.SaveAtomic(cfgPath, saved);
            var loaded = DesktopLauncherConfig.LoadOrDefault(cfgPath, dataDir);

            Assert.Equal("https://portal.demo.local", loaded.CloudControlPlaneUrl);
            Assert.Equal(5099, loaded.LocalPosPort);
            Assert.Equal(5499, loaded.OutletHubPort);
            Assert.Equal(dataDir, loaded.OutletDataDir);

            var pin1 = DesktopLauncherConfig.ReadOrInitializeOwnerPin(dataDir);
            Assert.True(DesktopLauncherConfig.ValidatePin(pin1, out _));
            Assert.Equal(pin1, DesktopLauncherConfig.ReadOrInitializeOwnerPin(dataDir));

            var updatedPin = DesktopLauncherConfig.ReadOrInitializeOwnerPin(dataDir, "998877");
            Assert.Equal("998877", updatedPin);
            Assert.Equal("998877", DesktopLauncherConfig.ReadOrInitializeOwnerPin(dataDir));
        }
        finally
        {
            if (Directory.Exists(tmpDir))
            {
                Directory.Delete(tmpDir, recursive: true);
            }
        }
    }
}
