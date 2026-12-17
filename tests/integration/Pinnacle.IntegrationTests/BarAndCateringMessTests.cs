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
using Npgsql;
using Pinnacle.Data.Customers;
using Pinnacle.Data.Inventory;
using Pinnacle.Data.Khata;
using Pinnacle.Data.Ledger;
using Pinnacle.Data.Migrations;
using Pinnacle.Data.Orders;
using Pinnacle.Data.Pos;
using Pinnacle.Domain.Security;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class BarAndCateringMessTests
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
    public async Task BarLounge_OpenTabs_AutoPopLiquorFefo_DipVariance_TableTransfer_PartialSplit_DualTax()
    {
        var (maintConn, dbName, dbConn) = await CreateIsolatedDbAsync("sl6_bar");
        try
        {
            var tenantId = UuidV7.NewGuid();
            var outletId = UuidV7.NewGuid();
            var terminalId = UuidV7.NewGuid();
            var cashierId = UuidV7.NewGuid();
            var managerId = UuidV7.NewGuid();
            var catId = UuidV7.NewGuid();
            var whiskeyId = UuidV7.NewGuid();
            var wingsId = UuidV7.NewGuid();
            var maltStockId = UuidV7.NewGuid();
            var tableId = UuidV7.NewGuid();

            var ledger = new InvoiceLedgerService(dbConn);
            var invSvc = new InventoryBomService(dbConn);
            var pos = new PosOrderLifecycleService(dbConn, ledger);
            var bar = new BarAndCateringService(dbConn, ledger, invSvc);

            await pos.UpsertMenuItemAsync(outletId, catId, "Spirits", whiskeyId, "MALT60", "SKU-MALT", "Single Malt 60ml", "माल्ट 60ml", "VEG", "2208", "LIQUOR-20", "Bar", 50_000, false, null);
            await pos.UpsertMenuItemAsync(outletId, catId, "Bar Bites", wingsId, "WINGS", "SKU-WINGS", "Spicy Bar Wings", "बार्बेक्यू विंग्स", "NON_VEG", "996331", "GST-5", "Grill", 20_000, false, null);
            await invSvc.UpsertStockItemAsync(outletId, maltStockId, "MALT-BTL", "Single Malt 750ml", "ml", "bottle", 750m, "FEFO", 300m, 3000m, 400_000, false);
            await bar.LinkLiquorRecipeAsync(outletId, whiskeyId, maltStockId, pourMl: 60);

            // Seed dining table + bottle inventory (2 sealed bottles -> earlier expiry bottle 1, later expiry bottle 2)
            await using (var tConn = new NpgsqlConnection(dbConn))
            {
                await tConn.OpenAsync();
                await using var tCmd = new NpgsqlCommand(
                    $"INSERT INTO public.dining_tables (table_id, outlet_id, table_code, floor_zone, seat_capacity) VALUES ('{tableId}', '{outletId}', 'VIP-02', 'Lounge', 4);",
                    tConn);
                await tCmd.ExecuteNonQueryAsync();
            }

            var b1 = await bar.AddLiquorBottleIntakeAsync(outletId, maltStockId, "LOT-MALT-1", 750, DateTimeOffset.UtcNow.AddDays(30));
            var b2 = await bar.AddLiquorBottleIntakeAsync(outletId, maltStockId, "LOT-MALT-2", 750, DateTimeOffset.UtcNow.AddDays(90));
            // Pour 720ml manually via dip so b1 is OPEN with only 30ml left!
            await bar.RecordShiftLiquorDipVarianceAsync(UuidV7.NewGuid(), tenantId, outletId, b1, 30, managerId, terminalId, "Initial open bar bottle level");

            var shiftId = await pos.OpenShiftAsync(outletId, terminalId, cashierId, openingFloatMinor: 100_000);

            // 1. Open Tab on Bar Stool 03: pour 1 x 60ml peg -> drains last 30ml from b1 (marking EMPTY) AND auto-opens b2 taking 30ml (leaving 720ml)!
            var tab = await bar.OpenOrAppendBarTabAsync(new OpenBarTabRequest(
                UuidV7.NewGuid(), outletId, shiftId, null, "Bar Stool-03", "Karan",
                [
                    new BarTabLineAddInput(whiskeyId, 1, "LIQUOR_VAT", 2000),
                    new BarTabLineAddInput(wingsId, 2, "FOOD_GST", 500)
                ]));

            Assert.Equal("OPEN", tab.Status);
            Assert.Equal(2, tab.Items.Count);

            var bottles = await bar.ListLiquorBottlesAsync(outletId, maltStockId);
            var b1After = Assert.Single(bottles, b => b.BottleId == b1);
            var b2After = Assert.Single(bottles, b => b.BottleId == b2);
            Assert.Equal("EMPTY", b1After.State);
            Assert.Equal(0, b1After.RemainingMl);
            Assert.Equal("OPEN", b2After.State);
            Assert.Equal(720, b2After.RemainingMl);

            // Physical dip check on b2 reveals 700ml (20ml spillage/over-pour variance!)
            var dip = await bar.RecordShiftLiquorDipVarianceAsync(UuidV7.NewGuid(), tenantId, outletId, b2, 700, managerId, terminalId, "End of rush peg calibration");
            Assert.Equal(-20, dip.VarianceMl);

            // 2. Transfer Tab to VIP Lounge Table + Verify Shift-Close Open-Tab Warning detects it!
            var transferred = await bar.TransferBarTabToTableAsync(outletId, tab.TabId, tableId, "Table VIP-02 (Bar Transfer)");
            Assert.Equal(tableId, transferred.DiningTableId);
            var warnings = await bar.ListOpenTabsWarningForShiftCloseAsync(outletId);
            Assert.Single(warnings);

            // 3. Partial Split Settle ONLY Wings first (Food GST 5%: 40_000 + 2_000 GST = 42_000), keeping Whiskey open on tab!
            var wingsLine = Assert.Single(transferred.Items, i => i.TaxProfile == "FOOD_GST");
            var whiskeyLine = Assert.Single(transferred.Items, i => i.TaxProfile == "LIQUOR_VAT");

            var split1 = await bar.PartialSplitSettleBarTabAsync(new PartialSplitBarTabRequest(
                UuidV7.NewGuid(), tenantId, outletId, shiftId, tab.TabId, cashierId, terminalId,
                [wingsLine.OrderLineId],
                [new SplitTenderAllocation("UPI", 42_000, "UPI-FOOD-1", null)]));

            Assert.Equal("OPEN", split1.UpdatedTab.Status);
            Assert.Equal(42_000, split1.FoodGstBlock.GrossTotalMinor);
            Assert.Equal(0, split1.LiquorVatBlock.GrossTotalMinor);
            Assert.Single(await bar.ListOpenTabsWarningForShiftCloseAsync(outletId));

            // 4. Final Settle Whiskey line (Liquor VAT 20%: 50_000 + 10_000 VAT = 60_000) -> Tab auto-closes cleanly!
            var split2 = await bar.PartialSplitSettleBarTabAsync(new PartialSplitBarTabRequest(
                UuidV7.NewGuid(), tenantId, outletId, shiftId, tab.TabId, cashierId, terminalId,
                [whiskeyLine.OrderLineId],
                [new SplitTenderAllocation("CASH", 60_000, "CASH-LIQ-2", null)]));

            Assert.Equal("CLOSED", split2.UpdatedTab.Status);
            Assert.Equal(60_000, split2.LiquorVatBlock.GrossTotalMinor);
            Assert.Equal(10_000, split2.LiquorVatBlock.TaxMinor);
            Assert.Empty(await bar.ListOpenTabsWarningForShiftCloseAsync(outletId));
        }
        finally
        {
            await DropDbAsync(maintConn, dbName);
        }
    }

    [Fact]
    public async Task Catering_HeadcountDemand_Milestones_FinalRealization_And_Mess_QrOrPhone_CycleCheckIn()
    {
        var (maintConn, dbName, dbConn) = await CreateIsolatedDbAsync("sl6_cat");
        try
        {
            var tenantId = UuidV7.NewGuid();
            var outletId = UuidV7.NewGuid();
            var terminalId = UuidV7.NewGuid();
            var cashierId = UuidV7.NewGuid();
            var catId = UuidV7.NewGuid();
            var pulaoId = UuidV7.NewGuid();
            var riceStockId = UuidV7.NewGuid();

            var ledger = new InvoiceLedgerService(dbConn);
            var invSvc = new InventoryBomService(dbConn);
            var pos = new PosOrderLifecycleService(dbConn, ledger);
            var khata = new KhataLedgerService(dbConn);
            var prepaid = new DirectOrderingAndPrepaidService(dbConn);
            var catSvc = new BarAndCateringService(dbConn, ledger, invSvc);

            await pos.UpsertMenuItemAsync(outletId, catId, "Mains", pulaoId, "PUL", "SKU-PUL", "Jeera Pulao", "जीरा पुलाव", "VEG", "996331", "GST-5", "Main Kitchen", 15_000, false, null);
            await invSvc.UpsertStockItemAsync(outletId, riceStockId, "RICE-BAS", "Basmati Rice", "kg", "kg", 1m, "FIFO", 10m, 100m, 12_000, false);
            await invSvc.RecordStockIntakeAsync(UuidV7.NewGuid(), outletId, riceStockId, "OPENING", 25m, 12_000, "RICE-1", null, DateTimeOffset.UtcNow.AddHours(-2));
            await invSvc.AddBomLineAsync(outletId, pulaoId, riceStockId, 0.2m); // 200g per portion

            // 1. Catering Event for 200 guests * 1 portion * 0.2kg = 40kg required vs 25kg in stock -> 15kg Shortage flagged!
            var evId = await catSvc.CreateCateringEventAsync(new CreateCateringEventRequest(
                outletId, null, "TechCorp Annual Gala", DateTimeOffset.UtcNow.AddDays(7),
                Headcount: 200, QuotedTotalMinor: 500_000,
                [new CateringDishSpecInput(pulaoId, 1m)]));

            var demand = await catSvc.PreviewCateringIngredientDemandAsync(outletId, evId);
            var riceDemand = Assert.Single(demand);
            Assert.Equal(40m, riceDemand.RequiredTotalQty);
            Assert.Equal(25m, riceDemand.CurrentStockQty);
            Assert.Equal(15m, riceDemand.ShortageQty);

            // Shift 1: Milestone 1 Cash deposit 150_000 (deferred liability, counts in Cash Drawer, NOT sales!)
            var shift1 = await pos.OpenShiftAsync(outletId, terminalId, cashierId, openingFloatMinor: 50_000);
            var m1 = await catSvc.RecordCateringMilestonePaymentAsync(
                UuidV7.NewGuid(), outletId, evId, shift1, "50% Booking Advance", 150_000, "CASH");
            Assert.Equal("CAT-000001", m1.ReceiptNumber);

            var recon1 = await khata.ReconcileShiftAsync(outletId, shift1, countedCashDrawerMinor: 200_000);
            Assert.Equal(0, recon1.TodaySalesRevenueMinor);
            Assert.Equal(150_000, recon1.CashAdvanceDepositsMinor);
            Assert.Equal(200_000, recon1.ExpectedCashDrawerMinor);
            await pos.BlindCloseShiftAsync(shift1, 200_000);

            // Shift 2: Event Day settlement (remaining 350_000 paid via UPI) -> Full 500_000 realized!
            var shift2 = await pos.OpenShiftAsync(outletId, terminalId, cashierId, openingFloatMinor: 50_000);
            var comp = await catSvc.CompleteCateringEventAsync(
                UuidV7.NewGuid(), tenantId, outletId, evId, shift2, cashierId, terminalId,
                [new SplitTenderAllocation("UPI", 350_000, "UPI-CORP-FINAL", null)]);
            Assert.Equal(500_000, comp.FinalInvoice.GrandTotalMinor);
            Assert.Equal(150_000, comp.MilestoneAdvancesAppliedMinor);
            Assert.Equal(350_000, comp.BalanceCollectedMinor);

            var recon2 = await khata.ReconcileShiftAsync(outletId, shift2, countedCashDrawerMinor: 50_000);
            Assert.Equal(500_000, recon2.TodaySalesRevenueMinor);
            Assert.Equal(0, recon2.CashAdvanceDepositsMinor);
            Assert.Equal(50_000, recon2.ExpectedCashDrawerMinor);

            // 2. Mess Cycle Plan (30 lunches valid 45 days) with Phone & QR check-in + expiry enforcement!
            var pack = await catSvc.IssueMessCyclePlanAsync(
                UuidV7.NewGuid(), outletId, "MESS-QR-901", "Corporate 30 Lunch Thali",
                totalMeals: 30, purchasePriceMinor: 300_000, validDaysCycle: 45,
                customerPhoneRaw: "+91 98765 00001");
            Assert.Equal(30, pack.RemainingMeals);

            // Day 1: Check-in via QR code
            var ci1 = await catSvc.CheckInMessPlanByQrOrPhoneAsync(UuidV7.NewGuid(), outletId, "MESS-QR-901", null);
            Assert.Equal(29, ci1.RemainingMeals);
            Assert.False(ci1.CheckedInByPhone);

            // Day 2: Check-in via Phone number lookup!
            var ci2 = await catSvc.CheckInMessPlanByQrOrPhoneAsync(UuidV7.NewGuid(), outletId, null, "9876500001");
            Assert.Equal(28, ci2.RemainingMeals);
            Assert.True(ci2.CheckedInByPhone);

            // Day 50 (Past 45-day cycle expiry) -> Blocked cleanly!
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                catSvc.CheckInMessPlanByQrOrPhoneAsync(UuidV7.NewGuid(), outletId, "MESS-QR-901", null, DateTimeOffset.UtcNow.AddDays(50)));

            var defSummary = await prepaid.GetDeferredRevenueReconciliationAsync(outletId);
            Assert.Equal(0, defSummary.UnredeemedLiabilityRemainingMinor + defSummary.TotalRealizedRedeemedMinor - defSummary.TotalDeferredIssuedMinor);
        }
        finally
        {
            await DropDbAsync(maintConn, dbName);
        }
    }
}
