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

using Npgsql;
using Pinnacle.Data.Inventory;
using Pinnacle.Data.Ledger;
using Pinnacle.Data.Migrations;
using Pinnacle.Data.Pos;
using Pinnacle.Domain.Security;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class CloudKitchenAndFoodCourtTests
{
    private static async Task<(string MaintConn, string DbName, string DbConn)> CreateIsolatedDbAsync(string prefix)
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");
        var dbName = $"pinnacle_{prefix}_{Guid.NewGuid():N}"[..28];
        var maintCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = "postgres" };
        var dbCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = dbName };

        await using (var conn = new NpgsqlConnection(maintCsb.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{dbName}\";", conn);
            await cmd.ExecuteNonQueryAsync();
        }

        await OutletSchemaBootstrapper.ApplyAllOutletMigrationsAsync(
            dbCsb.ConnectionString,
            Path.Combine(LocateRepoRoot(), "src", "local-hub", "Pinnacle.Data", "Migrations"));

        return (maintCsb.ConnectionString, dbName, dbCsb.ConnectionString);
    }

    private static async Task DropDbAsync(string maintConn, string dbName)
    {
        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection(maintConn);
        await conn.OpenAsync();
        await using (var term = new NpgsqlCommand(
            "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @db AND pid <> pg_backend_pid();",
            conn))
        {
            term.Parameters.AddWithValue("db", dbName);
            await term.ExecuteNonQueryAsync();
        }
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{dbName}\";", conn);
        await drop.ExecuteNonQueryAsync();
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Pinnacle.sln"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Pinnacle.sln");
    }

    [Fact]
    public async Task CloudKitchen_VirtualBrands_Share_FefoStock_Auto86_And_Print_Exact_BrandHeaders()
    {
        var (maintConn, dbName, dbConn) = await CreateIsolatedDbAsync("sl5_ck");
        try
        {
            var tenantId = UuidV7.NewGuid();
            var outletId = UuidV7.NewGuid();
            var terminalId = UuidV7.NewGuid();
            var cashierId = UuidV7.NewGuid();
            var catId = UuidV7.NewGuid();
            var masterBiryaniId = UuidV7.NewGuid();
            var saffronStockId = UuidV7.NewGuid();

            var ledger = new InvoiceLedgerService(dbConn);
            var invSvc = new InventoryBomService(dbConn);
            var pos = new PosOrderLifecycleService(dbConn, ledger);
            var svc = new CloudKitchenAndFoodCourtService(dbConn, ledger, invSvc);

            await pos.UpsertMenuItemAsync(outletId, catId, "Rice", masterBiryaniId, "MBY", "SKU-BIRYANI", "Master Dum Biryani", "दम बिरयानी", "VEG", "996331", "GST-5", "Biryani Bay", 25_000, false, null);
            await using (var enConn = new NpgsqlConnection(dbConn))
            {
                await enConn.OpenAsync();
                await using var enCmd = new NpgsqlCommand($"UPDATE public.menu_items SET auto_86_from_stock = TRUE WHERE item_id = '{masterBiryaniId}';", enConn);
                await enCmd.ExecuteNonQueryAsync();
            }
            await invSvc.UpsertStockItemAsync(outletId, saffronStockId, "SAF-PACK", "Biryani Base Pack", "pcs", "pcs", 1m, "FEFO", 1m, 20m, 10_000, true);
            await invSvc.RecordStockIntakeAsync(UuidV7.NewGuid(), outletId, saffronStockId, "PURCHASE_GRN", 1m, 10_000, "SAF-LOT1", DateTimeOffset.UtcNow.AddDays(2), DateTimeOffset.UtcNow.AddHours(-1));
            await invSvc.AddBomLineAsync(outletId, masterBiryaniId, saffronStockId, 1m);

            var brandA = await svc.UpsertVirtualBrandAsync(outletId, "NAWAB", "Nawab Dum Kitchen", "NAWAB DUM KITCHEN PVT LTD", "Cloud Bay 4 • FSSAI 998877", "29ABCDE1234F1Z5");
            var brandB = await svc.UpsertVirtualBrandAsync(outletId, "SPICEBOX", "SpiceBox Express", "SPICEBOX EXPRESS", "Express Kitchen", "29XYZAB5678G1Z2");

            await svc.MapBrandMenuItemAsync(outletId, brandA.BrandId, masterBiryaniId, "Nawab Royal Subz Handi", 30_000, "Biryani Bay");
            await svc.MapBrandMenuItemAsync(outletId, brandB.BrandId, masterBiryaniId, "SpiceBox Mini Handi Bowl", 22_000, "Biryani Bay");

            var shiftId = await pos.OpenShiftAsync(outletId, terminalId, cashierId, openingFloatMinor: 50_000);

            // Sell the ONLY remaining master Biryani Base Pack via Brand A -> Auto-86 triggers immediately!
            var resA = await svc.CheckoutVirtualBrandOrderAsync(new VirtualBrandCheckoutRequest(
                UuidV7.NewGuid(), tenantId, outletId, shiftId, brandA.BrandId, cashierId, terminalId,
                "SWIGGY", "INV", "IN-GST-DPDP", "INR",
                [new VirtualBrandOrderLineInput(masterBiryaniId, 1)],
                [new SplitTenderAllocation("AGGREGATOR_ESCROW", 31_500, "SWG-101", null)]));

            Assert.Equal("NAWAB DUM KITCHEN PVT LTD\nCloud Bay 4 • FSSAI 998877\nGSTIN: 29ABCDE1234F1Z5", resA.FormattedBrandReceiptHeader);
            Assert.Contains(masterBiryaniId, resA.Auto86MasterItemIds);
            Assert.Single(resA.FiredKots);
            Assert.Equal("Biryani Bay", resA.FiredKots[0].StationId);

            // Brand B's menu view IMMEDIATELY reflects Auto-86 unavailability from shared inventory!
            var brandBMenu = await svc.GetBrandMenuWithLive86Async(outletId, brandB.BrandId);
            var itemB = Assert.Single(brandBMenu);
            Assert.False(itemB.IsMasterAvailable86);

            // Ordering Brand B is blocked cleanly
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svc.CheckoutVirtualBrandOrderAsync(new VirtualBrandCheckoutRequest(
                    UuidV7.NewGuid(), tenantId, outletId, shiftId, brandB.BrandId, cashierId, terminalId,
                    "ZOMATO", "INV", "IN-GST-DPDP", "INR",
                    [new VirtualBrandOrderLineInput(masterBiryaniId, 1)],
                    [new SplitTenderAllocation("AGGREGATOR_ESCROW", 23_100, "ZMT-202", null)])));
        }
        finally
        {
            await DropDbAsync(maintConn, dbName);
        }
    }

    [Fact]
    public async Task FoodCourt_CentralCheckout_Splits_Kots_Per_Stall_And_Writes_Immutable_Commission_Ledger()
    {
        var (maintConn, dbName, dbConn) = await CreateIsolatedDbAsync("sl5_fc");
        try
        {
            var tenantId = UuidV7.NewGuid();
            var outletId = UuidV7.NewGuid();
            var terminalId = UuidV7.NewGuid();
            var cashierId = UuidV7.NewGuid();
            var catId = UuidV7.NewGuid();
            var dosaId = UuidV7.NewGuid();
            var teaId = UuidV7.NewGuid();

            var ledger = new InvoiceLedgerService(dbConn);
            var invSvc = new InventoryBomService(dbConn);
            var pos = new PosOrderLifecycleService(dbConn, ledger);
            var svc = new CloudKitchenAndFoodCourtService(dbConn, ledger, invSvc);

            await pos.UpsertMenuItemAsync(outletId, catId, "South", dosaId, "DOS", "SKU-DOSA", "Masala Dosa", "डोसा", "VEG", "996331", "GST-5", "Stall-1", 10_000, false, null);
            await pos.UpsertMenuItemAsync(outletId, catId, "Beverages", teaId, "CHAI", "SKU-CHAI", "Filter Coffee", "फिल्टर कॉफी", "VEG", "996331", "GST-5", "Stall-2", 4_000, false, null);

            var stallDosa = await svc.UpsertVendorStallAsync(outletId, "ST-DOSA", "Udupi Sagar Stall", "KOT-UDUPI", commissionBps: 1200, "192.168.1.51");
            var stallChai = await svc.UpsertVendorStallAsync(outletId, "ST-CHAI", "Filter Kaapi Counter", "KOT-KAAPI", commissionBps: 2000, "192.168.1.52");
            await svc.AssignMenuItemToStallAsync(outletId, dosaId, stallDosa.StallId);
            await svc.AssignMenuItemToStallAsync(outletId, teaId, stallChai.StallId);

            var shiftId = await pos.OpenShiftAsync(outletId, terminalId, cashierId, openingFloatMinor: 50_000);

            // Guest buys 2 Masala Dosas (20_000 + 1_000 tax = 21_000) + 1 Filter Coffee (4_000 + 200 tax = 4_200) -> Total = 25_200
            var idemp = UuidV7.NewGuid();
            var fcRes = await svc.CheckoutFoodCourtOrderAsync(new FoodCourtCheckoutRequest(
                idemp, tenantId, outletId, shiftId, cashierId, terminalId,
                "INV", "IN-GST-DPDP", "INR", IssueToken: true,
                [new FoodCourtOrderLineInput(dosaId, 2, 500), new FoodCourtOrderLineInput(teaId, 1, 500)],
                [new SplitTenderAllocation("UPI", 25_200, "UPI-FC-1", null)]));

            Assert.Equal("001", fcRes.TokenDisplayNumber);
            Assert.Equal(25_200, fcRes.Invoice.GrandTotalMinor);
            Assert.Equal(2, fcRes.StallKots.Count);
            Assert.Contains(fcRes.StallKots, k => k.StationId == "KOT-UDUPI");
            Assert.Contains(fcRes.StallKots, k => k.StationId == "KOT-KAAPI");

            Assert.Equal(2, fcRes.VendorSettlements.Count);
            var udupiSettle = Assert.Single(fcRes.VendorSettlements, s => s.StallCode == "ST-DOSA");
            Assert.Equal(21_000, udupiSettle.GrossSalesMinor);
            Assert.Equal(2_520, udupiSettle.PlatformCommissionMinor); // 12% of 21_000
            Assert.Equal(18_480, udupiSettle.NetVendorPayableMinor);

            var kaapiSettle = Assert.Single(fcRes.VendorSettlements, s => s.StallCode == "ST-CHAI");
            Assert.Equal(4_200, kaapiSettle.GrossSalesMinor);
            Assert.Equal(840, kaapiSettle.PlatformCommissionMinor); // 20% of 4_200
            Assert.Equal(3_360, kaapiSettle.NetVendorPayableMinor);

            Assert.Equal(fcRes.Invoice.GrandTotalMinor, fcRes.VendorSettlements.Sum(s => s.GrossSalesMinor));

            // Replay returns idempotent response cleanly with zero duplicate ledger rows
            var replay = await svc.CheckoutFoodCourtOrderAsync(new FoodCourtCheckoutRequest(
                idemp, tenantId, outletId, shiftId, cashierId, terminalId,
                "INV", "IN-GST-DPDP", "INR", IssueToken: true,
                [new FoodCourtOrderLineInput(dosaId, 2, 500), new FoodCourtOrderLineInput(teaId, 1, 500)],
                [new SplitTenderAllocation("UPI", 25_200, "UPI-FC-1", null)]));
            Assert.True(replay.ReplayedFromIdempotency);

            var summary = await svc.GetVendorPayoutSummaryAsync(outletId);
            Assert.Equal(25_200, summary.Sum(s => s.TotalGrossSalesMinor));

            // Ledger rows are strictly immutable
            await using var conn = new NpgsqlConnection(dbConn);
            await conn.OpenAsync();
            await Assert.ThrowsAsync<PostgresException>(async () =>
            {
                await using var mut = new NpgsqlCommand("DELETE FROM public.vendor_settlement_ledger;", conn);
                await mut.ExecuteNonQueryAsync();
            });
        }
        finally
        {
            await DropDbAsync(maintConn, dbName);
        }
    }
}
