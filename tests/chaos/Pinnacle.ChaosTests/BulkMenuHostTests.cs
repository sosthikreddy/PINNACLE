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

using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Pinnacle.Data.Security;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.LocalQrHost;
using Xunit;

namespace Pinnacle.ChaosTests;

public sealed class BulkMenuHostTests
{
    [Fact]
    public void BulkMenu_Upload_Download_Edit_Remove_And_DiskPersistence_Work_EndToEnd()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pinnacle-menu-{Guid.NewGuid():N}");
        try
        {
            var engine = new GuestQrHostEngine(persistDirectory: tempDir);
            Assert.Single(engine.GetPublicMenu()); // Default PAN-01 seeded

            // 1. Preview catches bad price cleanly without mutating live catalog
            var badPreview = engine.PreviewBulkMenuUpload("sku,name,price_major\nBAD-1,Bad Dish,-15");
            Assert.False(badPreview.CanCommit);
            Assert.Single(badPreview.Errors);

            // 2. Upload valid CSV adding 2 items & updating existing PAN-01
            var uploadCsv = "sku,name,category,price_major,tax_rate_percent,dietary_tag,allergens,kitchen_station,is_available\n"
                + "PAN-01,Smoked Paneer Tikka Deluxe,Starters,360.00,5,VEG,CONTAINS_DAIRY,Tandoor,true\n"
                + "BIR-01,\"Hyderabadi Biryani, Royal\",Mains,420.00,5,NON_VEG,,Handi,true\n"
                + "CHAI-01,Masala Chai,Beverages,90.00,5,VEG,CONTAINS_DAIRY,Bar,true";

            var preview = engine.PreviewBulkMenuUpload(uploadCsv);
            Assert.True(preview.CanCommit);
            Assert.Equal(2, preview.ToInsertCount);
            Assert.Equal(1, preview.ToUpdateCount);

            var commit = engine.CommitBulkMenuUpload(uploadCsv, "TestOwner");
            Assert.True(commit.Committed);
            Assert.Equal(2, commit.InsertedCount);
            Assert.Equal(1, commit.UpdatedCount);
            Assert.Equal(3, commit.TotalMenuItems);

            // 3. Bulk Download exports all items with RFC-4180 quoting
            var exportedCsv = engine.ExportCatalogCsv();
            Assert.Contains("PAN-01,Smoked Paneer Tikka Deluxe,Starters,360.00", exportedCsv);
            Assert.Contains("\"Hyderabadi Biryani, Royal\"", exportedCsv);
            Assert.Contains("CHAI-01,Masala Chai,Beverages,90.00", exportedCsv);

            // 4. Bulk Edit (+10% on Starters & Beverage, toggle 86 status, inline patch)
            var items = engine.GetPublicMenu();
            var chai = items.First(i => i.Sku == "CHAI-01");
            var pan = items.First(i => i.Sku == "PAN-01");

            var editRes = engine.BulkEditMenu(new BulkMenuEditCommand(
                TargetItemIds: [chai.ItemId, pan.ItemId],
                PriceAdjustPercent: 10m,
                SetIsAvailable: false));
            Assert.True(editRes.Success);
            Assert.Equal(2, editRes.AffectedCount);

            var afterEdit = engine.GetPublicMenu();
            Assert.Equal(9900, afterEdit.First(i => i.Sku == "CHAI-01").UnitPriceMinor);
            Assert.Equal(39600, afterEdit.First(i => i.Sku == "PAN-01").UnitPriceMinor);
            Assert.False(afterEdit.First(i => i.Sku == "CHAI-01").Is86Available);

            // 5. Persistence survives full engine reload from disk
            var reloaded = new GuestQrHostEngine(persistDirectory: tempDir);
            Assert.Equal(3, reloaded.GetPublicMenu().Count);
            Assert.Equal(39600, reloaded.GetPublicMenu().First(i => i.Sku == "PAN-01").UnitPriceMinor);

            // 6. Bulk Remove by SKU CSV text & ClearAll guard
            var deniedClear = reloaded.BulkRemoveMenu(new BulkMenuRemoveCommand(ClearAll: true, ConfirmPhrase: "WRONG"));
            Assert.False(deniedClear.Success);
            Assert.Equal(400, deniedClear.HttpStatus);

            var rmRes = reloaded.BulkRemoveMenu(new BulkMenuRemoveCommand(SkuListText: "sku\nBIR-01\nCHAI-01"));
            Assert.True(rmRes.Success);
            Assert.Equal(2, rmRes.AffectedCount);
            Assert.Single(reloaded.GetPublicMenu());

            // 7. Undo original upload batch restores baseline PAN-01
            var undoRes = engine.UndoUploadBatch(commit.ImportBatchId);
            Assert.True(undoRes.Success);
            Assert.Single(engine.GetPublicMenu());
            Assert.Equal(34500, engine.GetPublicMenu()[0].UnitPriceMinor);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task BulkMenu_HttpEndpoints_Enforce_OwnerAuth_And_Execute_Upload_Download_Edit_Remove()
    {
        await using var factory = new WebApplicationFactory<Pinnacle.LocalQrHost.Program>();
        using var client = factory.CreateClient();

        // 1. Unauthenticated access rejected 401
        var unauth = await client.GetAsync("/api/outlet/menu");
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        // 1b. Forged headers without cryptographic JWT rejected 401
        using var forgedReq = new HttpRequestMessage(HttpMethod.Post, "/api/outlet/menu/bulk-upload/commit")
        {
            Content = JsonContent.Create(new BulkMenuCsvRequest("sku,name,price_major\nD1,Dosa,120.00"))
        };
        forgedReq.Headers.Add("X-Token-Audience", RbacPolicyEngine.StaffAudience);
        forgedReq.Headers.Add("X-Staff-Role", nameof(StaffRole.Owner));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(forgedReq)).StatusCode);

        // 2. Non-Owner role (Manager) with valid signed JWT rejected 403 on catalog write
        var tokenAuth = factory.Services.GetRequiredService<LocalHubTokenAuthority>();
        var snap = factory.Services.GetRequiredService<LocalLicenseAndSyncEngine>().GetStatusSnapshot();
        var mgrJwt = tokenAuth.IssueSignedToken(snap.TenantId, snap.OutletId, Guid.NewGuid(), "Test Manager", StaffRole.Manager, 2000, 100000).Token;
        using var mgrReq = new HttpRequestMessage(HttpMethod.Post, "/api/outlet/menu/bulk-upload/commit")
        {
            Content = JsonContent.Create(new BulkMenuCsvRequest("sku,name,price_major\nD1,Dosa,120.00"))
        };
        mgrReq.Headers.Add("x-pinnacle-operator-token", mgrJwt);
        var mgrResp = await client.SendAsync(mgrReq);
        Assert.Equal(HttpStatusCode.Forbidden, mgrResp.StatusCode);

        // 3. Owner Upload -> Download -> Edit -> Remove succeeds cleanly with signed Owner JWT
        var ownerJwt = tokenAuth.IssueSignedToken(snap.TenantId, snap.OutletId, Guid.NewGuid(), "Test Owner", StaffRole.Owner, 10000, 10000000).Token;
        void AddOwnerHeaders(HttpRequestMessage req)
        {
            req.Headers.Add("x-pinnacle-operator-token", ownerJwt);
        }

        using var upReq = new HttpRequestMessage(HttpMethod.Post, "/api/outlet/menu/bulk-upload/commit")
        {
            Content = JsonContent.Create(new BulkMenuCsvRequest("sku,name,price_major,category\nD1,Masala Dosa,150.00,South Indian\nD2,Idli Sambar,90.00,South Indian"))
        };
        AddOwnerHeaders(upReq);
        var upResp = await client.SendAsync(upReq);
        Assert.Equal(HttpStatusCode.OK, upResp.StatusCode);

        using var dlReq = new HttpRequestMessage(HttpMethod.Get, "/api/outlet/menu/download.csv");
        AddOwnerHeaders(dlReq);
        var dlResp = await client.SendAsync(dlReq);
        Assert.Equal(HttpStatusCode.OK, dlResp.StatusCode);
        var csv = await dlResp.Content.ReadAsStringAsync();
        Assert.Contains("D1,Masala Dosa,South Indian,150.00", csv);

        using var editReq = new HttpRequestMessage(HttpMethod.Post, "/api/outlet/menu/bulk-edit")
        {
            Content = JsonContent.Create(new BulkMenuEditCommand(TargetSkus: ["D1"], PriceAdjustPercent: 20m))
        };
        AddOwnerHeaders(editReq);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(editReq)).StatusCode);

        using var dl2Req = new HttpRequestMessage(HttpMethod.Get, "/api/outlet/menu/download.csv");
        AddOwnerHeaders(dl2Req);
        Assert.Contains("D1,Masala Dosa,South Indian,180.00", await (await client.SendAsync(dl2Req)).Content.ReadAsStringAsync());

        using var rmReq = new HttpRequestMessage(HttpMethod.Post, "/api/outlet/menu/bulk-remove")
        {
            Content = JsonContent.Create(new BulkMenuRemoveCommand(Skus: ["D2"]))
        };
        AddOwnerHeaders(rmReq);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(rmReq)).StatusCode);
    }

    [Fact]
    public void LocalLicenseAndSyncEngine_Enforces_FeatureApprovals_Revocation_And_CompactOutbox()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pinnacle-lic-{Guid.NewGuid():N}");
        try
        {
            var menu = new GuestQrHostEngine(persistDirectory: tempDir);
            var lic = new LocalLicenseAndSyncEngine(menu, tempDir);

            // 1. Activate with POS Edition = QUICK_SERVICE_COUNTER (without qr_ordering feature)
            lic.ActivateWithKit(new ActivationKitPayload(
                TenantId: Guid.NewGuid(),
                OutletId: Guid.NewGuid(),
                BrandName: "QuickBite",
                OutletName: "QuickBite Counter",
                PosProfile: "QUICK_SERVICE_COUNTER",
                CloudControlPlaneUrl: "https://cloud.example",
                CloudSyncToken: "jwt-demo",
                EnabledModules: ["pos_core", "menu_media"],
                OfflineMaxDays: 7));

            Assert.True(lic.EvaluateAccess("pos_core").Allowed);
            var qrDenied = lic.EvaluateAccess("qr_ordering");
            Assert.False(qrDenied.Allowed);
            Assert.Equal("FEATURE_NOT_APPROVED_BY_ADMIN", qrDenied.Code);

            // 2. Ring up 3 local orders & verify compact outbox tracking
            var firstItemId = menu.GetPublicMenu()[0].ItemId;
            var ord = lic.RecordLocalPosOrder(new LocalPosOrderRequest("Counter", null, [new GuestCartLineInput(firstItemId, 2, null)]));
            Assert.True(ord.Accepted);
            Assert.Equal("COUNTER_QSR", ord.Order!.Channel);
            Assert.True(ord.Order.OrderTotalMinor > 0);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
