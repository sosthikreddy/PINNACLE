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

using System.Security.Cryptography;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.Security.Certificates;
using Pinnacle.Ui.ViewModels;
using Xunit;

namespace Pinnacle.WindowsViewModelsTests;

public sealed class WindowsViewModelsTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid OutletA = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid OutletB = Guid.Parse("33333333-3333-4333-8333-333333333333");
    private static readonly Guid TerminalId = Guid.Parse("44444444-4444-4444-8444-444444444444");

    private static AuthorizationSubject Subject(
        StaffRole? role,
        Guid[]? outlets = null,
        string audience = RbacPolicyEngine.StaffAudience,
        Guid? userId = null,
        Guid? terminalId = null,
        AttendanceQrDelegationGrant? delegation = null) =>
        new(
            TokenAudience: audience,
            UserId: userId ?? Guid.NewGuid(),
            TenantId: TenantId,
            Role: role,
            AssignedOutletIds: new HashSet<Guid>(outlets ?? [OutletA]),
            DelegatedManagerPermissions: new HashSet<string>(),
            TerminalId: terminalId,
            ActiveAttendanceDelegation: delegation);

    [Fact]
    public void Four_WinUI_ViewModels_Enforce_Strict_RoleLock_Delegation_And_Customer_403()
    {
        var now = DateTimeOffset.UtcNow;

        // 1. OwnerStudio rejects non-Owners and Customer tokens
        var ownerVm = new OwnerStudioViewModel();
        Assert.False(ownerVm.SignIn(Subject(StaffRole.Manager), OutletA).Allowed);
        Assert.False(ownerVm.SignIn(Subject(StaffRole.Cashier), OutletA).Allowed);
        Assert.Equal("NON_STAFF_AUDIENCE_BLOCKED", ownerVm.SignIn(Subject(StaffRole.Owner, audience: RbacPolicyEngine.CustomerAudience), OutletA).DenialCode);
        Assert.True(ownerVm.SignIn(Subject(StaffRole.Owner), OutletA).Allowed);
        Assert.True(ownerVm.CanConfigureDataBoundaryConsent(now));
        Assert.True(ownerVm.CanRevokeDevice(now));
        Assert.True(ownerVm.CanCreateSupportGrant(now));
        Assert.True(ownerVm.CanBulkManageMenu(now));

        // 1b. OwnerStudio Bulk Menu Upload / Download / Edit / Remove
        var sampleCsv = "sku,name,price_minor,dietary_tag,category\nSKU-01,Paneer Tikka,34000,VEG,Starters\nSKU-02,Veg Biryani,38000,VEG,Mains";
        Assert.True(ownerVm.BulkUploadMenuCsv(sampleCsv, now, out int uploaded).Allowed);
        Assert.Equal(2, uploaded);
        Assert.Contains("SKU-01,Paneer Tikka,34000", ownerVm.BulkDownloadMenuCsv());
        Assert.True(ownerVm.BulkEditMenuItems(["SKU-01"], 10m, "Grill", false, now, out int edited).Allowed);
        Assert.Equal(1, edited);
        Assert.Equal(37400, ownerVm.CurrentMenuItems.First(i => i.Sku == "SKU-01").PriceMinor);
        Assert.True(ownerVm.BulkRemoveMenuSkus(["SKU-02"], false, now, out int removed).Allowed);
        Assert.Equal(1, removed);
        Assert.Single(ownerVm.CurrentMenuItems);

        // 2. ManagerDesk accepts Manager (assigned outlet only) and blocks Cashier/unassigned outlet
        var managerVm = new ManagerDeskViewModel();
        Assert.False(managerVm.SignIn(Subject(StaffRole.Cashier), OutletA).Allowed);
        Assert.False(managerVm.SignIn(Subject(StaffRole.Manager, [OutletA]), OutletB).Allowed);
        Assert.True(managerVm.SignIn(Subject(StaffRole.Manager, [OutletA]), OutletA).Allowed);
        Assert.True(managerVm.CanDisplayAttendanceQr(now));
        Assert.True(managerVm.CanDelegateAttendanceQrToBiller(now));
        Assert.True(managerVm.CanIssueOverrideToken(now));

        // 3. Cashier POS Terminal rejects Captain/Kitchen/Employee, omits Admin, and gates Delegated Attendance QR
        var cashierUserId = Guid.NewGuid();
        var cache = new ETagFoodPhotoCache(new MockPhotoTransport());
        var posVm = new PosTerminalViewModel(cache);
        Assert.False(posVm.HasAdminAccess);
        Assert.False(posVm.SignIn(Subject(StaffRole.Captain), OutletA).Allowed);
        Assert.False(posVm.SignIn(Subject(StaffRole.KitchenStaff), OutletA).Allowed);
        Assert.True(posVm.SignIn(Subject(StaffRole.Cashier, userId: cashierUserId, terminalId: TerminalId), OutletA).Allowed);
        Assert.True(posVm.CanSettleBill(now));
        Assert.False(posVm.CanDisplayDelegatedAttendanceQr(now));

        // Active terminal-bound delegation grants Attendance QR display; revoking removes it immediately
        var activeGrant = new AttendanceQrDelegationGrant(
            Guid.NewGuid(), TenantId, OutletA, cashierUserId, TerminalId, now.AddMinutes(-5), now.AddHours(2), IsRevoked: false);
        Assert.True(posVm.SignIn(Subject(StaffRole.Cashier, userId: cashierUserId, terminalId: TerminalId, delegation: activeGrant), OutletA).Allowed);
        Assert.True(posVm.CanDisplayDelegatedAttendanceQr(now));

        var revokedGrant = activeGrant with { IsRevoked = true };
        Assert.True(posVm.SignIn(Subject(StaffRole.Cashier, userId: cashierUserId, terminalId: TerminalId, delegation: revokedGrant), OutletA).Allowed);
        Assert.False(posVm.CanDisplayDelegatedAttendanceQr(now));

        // 4. Windows KDS rejects Cashier/Captain/Customer and omits pricing & PII
        var kdsVm = new WindowsKdsViewModel();
        Assert.False(kdsVm.HasPricingOrCustomerPii);
        Assert.False(kdsVm.SignIn(Subject(StaffRole.Cashier), OutletA).Allowed);
        Assert.False(kdsVm.SignIn(Subject(StaffRole.Captain), OutletA).Allowed);
        Assert.True(kdsVm.SignIn(Subject(StaffRole.KitchenStaff), OutletA).Allowed);
        Assert.True(kdsVm.CanBumpOrRecallTicket(now));
        Assert.True(kdsVm.CanToggle86Availability(now));
    }

    [Fact]
    public async Task PhotoCache_Reuses_304_NotModified_And_Sla_Badges_Pair_Color_Shape_Text()
    {
        var transport = new MockPhotoTransport();
        var cache = new ETagFoodPhotoCache(transport);
        var posVm = new PosTerminalViewModel(cache);
        var mediaId = Guid.NewGuid();

        var first = await posVm.LoadTouchTileThumbnailAsync(mediaId);
        Assert.False(first.UsedCached304);
        Assert.Equal(1, cache.NetworkByteFetchCount);
        Assert.Equal(0, cache.Cache304HitCount);

        var second = await posVm.LoadTouchTileThumbnailAsync(mediaId);
        Assert.True(second.UsedCached304);
        Assert.Equal(first.ImageBytes, second.ImageBytes);
        Assert.Equal(first.ETagSha256, second.ETagSha256);
        Assert.Equal(1, cache.NetworkByteFetchCount);
        Assert.Equal(1, cache.Cache304HitCount);

        // Accessible Color + Shape + Text SLA formatting
        var onTime = AccessibleSlaFormatter.FormatPrepSla(TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(10));
        var warning = AccessibleSlaFormatter.FormatPrepSla(TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(10));
        var overdue = AccessibleSlaFormatter.FormatPrepSla(TimeSpan.FromMinutes(11), TimeSpan.FromMinutes(10));
        Assert.Equal("CIRCLE", onTime.ShapeGlyph);
        Assert.Equal("TRIANGLE", warning.ShapeGlyph);
        Assert.Equal("DIAMOND", overdue.ShapeGlyph);
        Assert.Equal(48.0, WinUiDesignTokens.MinTouchTargetDip);

        var card = new KdsTicketCard(
            Guid.NewGuid(), "ORD-102", "T-04", "HOT_GRILL",
            [("Paneer Tikka", 2, ["Extra Char", "No Onion"])],
            TimeSpan.FromMinutes(11), TimeSpan.FromMinutes(10), IsRush: true);
        Assert.Equal("DIAMOND", card.SlaBadge.ShapeGlyph);
    }

    [Fact]
    public void WinUi_Projects_Enforce_48dp_TouchTargets_Zero_WebWrappers_And_Mtls_Https()
    {
        var repoRoot = LocateRepoRoot();
        var winDir = Path.Combine(repoRoot, "src", "windows");
        var allWinFiles = Directory.GetFiles(winDir, "*.*", SearchOption.AllDirectories)
            .Where(f => !f.Contains("\\bin\\") && !f.Contains("\\obj\\"))
            .ToArray();

        // Native role terminals forbid WebView2/Electron/Tauri; unified Pinnacle.DesktopApp uses embedded WebView2 (never Electron/Tauri)
        foreach (var file in allWinFiles.Where(f => f.EndsWith(".csproj") || f.EndsWith(".cs") || f.EndsWith(".xaml")))
        {
            var text = File.ReadAllText(file);
            var isDesktopAppShell = file.Contains("\\Pinnacle.DesktopApp\\", StringComparison.OrdinalIgnoreCase);
            if (!isDesktopAppShell)
            {
                Assert.DoesNotContain("WebView2", text, StringComparison.OrdinalIgnoreCase);
            }
            Assert.DoesNotContain("Electron", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Tauri", text, StringComparison.OrdinalIgnoreCase);
        }

        // Every app MainWindow.xaml must have MicaBackdrop and >= 48dp touch buttons
        foreach (var app in new[] { "Pinnacle.OwnerStudio", "Pinnacle.ManagerDesk", "Pinnacle.PosTerminal", "Pinnacle.WindowsKds" })
        {
            var xaml = File.ReadAllText(Path.Combine(winDir, app, "MainWindow.xaml"));
            Assert.Contains("MicaBackdrop", xaml);
            Assert.Contains("MinHeight=\"48\"", xaml);
            Assert.True(File.Exists(Path.Combine(winDir, app, "Assets", "AppIcon.ico")));
            Assert.True(File.Exists(Path.Combine(winDir, app, "Assets", "Square150x150Logo.png")));
        }

        // mTLS channel factory blocks insecure HTTP and builds HTTPS mTLS channels
        using var ca = OutletCertificateAuthority.Create(TenantId, OutletA, new AesGcmKeyProtector(RandomNumberGenerator.GetBytes(32)));
        using var deviceCert = ca.IssueDeviceClientCertificate(Guid.NewGuid(), StaffRole.Cashier);

        Assert.Throws<InvalidOperationException>(() =>
            OutletMtlsChannelFactory.CreatePinnedChannel(new Uri("http://127.0.0.1:5051"), ca.CaPublicCertificate, deviceCert));

        using var channel = OutletMtlsChannelFactory.CreatePinnedChannel(
            new Uri("https://127.0.0.1:5051"),
            ca.CaPublicCertificate,
            deviceCert);
        Assert.Equal("127.0.0.1:5051", channel.Target);
    }

    [Fact]
    public void Phase1_PosTerminalViewModel_Enforces_RoleCaps_And_KdsDisplayNumber()
    {
        var now = DateTimeOffset.UtcNow;
        var posVm = new PosTerminalViewModel(new ETagFoodPhotoCache(new MockPhotoTransport()));
        var cashierSub = Subject(StaffRole.Cashier, [OutletA], terminalId: TerminalId);
        Assert.True(posVm.SignIn(cashierSub, OutletA).Allowed);

        // Cashier can void Pre-KOT, blocked Post-KOT unless Manager override token supplied
        Assert.True(posVm.CanVoidOrderLine(isPostKot: false, now).Allowed);
        Assert.False(posVm.CanVoidOrderLine(isPostKot: true, now).Allowed);

        // Cashier discount cap 5% allowed, 10% denied
        Assert.True(posVm.CanApplyDiscountBps(500, now).Allowed);
        Assert.Equal("DISCOUNT_CAP_EXCEEDED", posVm.CanApplyDiscountBps(1000, now).DenialCode);

        // Cashier refund denied without override
        Assert.False(posVm.CanRefundAmountMinor(5_000, now).Allowed);

        // KDS Card supports Daily Reset KotDisplayNumber without pricing/PII
        var kdsCard = new KdsTicketCard(
            Guid.NewGuid(), "ORD-101", "T-04", "Tandoor",
            [("Paneer Tikka", 2, ["Spicy"])], TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(10), false, "KOT-014");
        Assert.Equal("KOT-014", kdsCard.KotDisplayNumber);

        // Phase 3 Training Sandbox Banner + Expo Pacing Hold + KDS Overload Threshold
        posVm.SetTrainingSandboxMode(true);
        Assert.True(posVm.IsTrainingSandboxActive);
        Assert.Equal("TRAINING - NOT A TAX INVOICE", posVm.TrainingReceiptWatermark);
        posVm.SetTrainingSandboxMode(false);
        Assert.Equal(string.Empty, posVm.TrainingReceiptWatermark);

        var floorVm = new FloorPlanAndSplitViewModel();
        Assert.Equal(420, floorVm.ComputeFastItemHoldSeconds(600, 180));
        var wKds = new WindowsKdsViewModel();
        Assert.True(wKds.IsStationOverloaded(7, 6));
        Assert.False(wKds.IsStationOverloaded(5, 6));
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Pinnacle.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Pinnacle.sln from test base directory.");
    }

    private sealed class MockPhotoTransport : IFoodPhotoTransport
    {
        private readonly Dictionary<(Guid, string), (string ETag, byte[] Bytes)> _server = new();

        public Task<(bool NotModified, string ETagSha256, byte[] Bytes)> FetchAsync(
            Guid mediaId, string profileKey, string? ifNoneMatchETag, CancellationToken ct = default)
        {
            var key = (mediaId, profileKey);
            if (!_server.TryGetValue(key, out var entry))
            {
                var payload = new byte[] { 0x52, 0x49, 0x46, 0x46, 0x01, 0x02, 0x03, 0x04 };
                entry = (Convert.ToHexString(SHA256.HashData(payload)), payload);
                _server[key] = entry;
            }

            if (string.Equals(ifNoneMatchETag, entry.ETag, StringComparison.Ordinal))
            {
                return Task.FromResult((true, entry.ETag, Array.Empty<byte>()));
            }

            return Task.FromResult((false, entry.ETag, entry.Bytes));
        }
    }
}
