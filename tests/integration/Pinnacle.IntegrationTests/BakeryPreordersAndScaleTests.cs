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

using System.Globalization;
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
using Pinnacle.Hal.Contracts;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class BakeryPreordersAndScaleTests
{
    private sealed class StubScale : IWeighingScale
    {
        private readonly decimal _grams;
        public StubScale(decimal grams) => _grams = grams;
        public Task<decimal> ReadWeightGramsAsync(CancellationToken ct = default) => Task.FromResult(_grams);
    }

    private static string BuildEan13WithCheckDigit(string twelveDigits)
    {
        var sum = 0;
        for (var i = 11; i >= 0; i--)
        {
            var posFromRight = 12 - i;
            var w = posFromRight % 2 == 1 ? 3 : 1;
            sum += (twelveDigits[i] - '0') * w;
        }
        var chk = (10 - (sum % 10)) % 10;
        return twelveDigits + chk.ToString(CultureInfo.InvariantCulture);
    }

    private static string BuildUpcAWithCheckDigit(string elevenDigits)
    {
        var sum = 0;
        for (var i = 10; i >= 0; i--)
        {
            var posFromRight = 11 - i;
            var w = posFromRight % 2 == 1 ? 3 : 1;
            sum += (elevenDigits[i] - '0') * w;
        }
        var chk = (10 - (sum % 10)) % 10;
        return elevenDigits + chk.ToString(CultureInfo.InvariantCulture);
    }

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
    public void Scale_Tare_Price_And_Gs1_Ean13_UpcA_Barcodes_Compute_Deterministically()
    {
        var exact = ScaleBarcodeParser.ComputeTarePrice(grossWeightGrams: 1250.5m, tareWeightGrams: 250.5m, pricePerKgMinor: 85_000);
        Assert.Equal(1000.0m, exact.NetWeightGrams);
        Assert.Equal(85_000, exact.ComputedPriceMinor);

        var partial = ScaleBarcodeParser.ComputeTarePrice(grossWeightGrams: 383m, tareWeightGrams: 50m, pricePerKgMinor: 60_000);
        Assert.Equal(333m, partial.NetWeightGrams);
        Assert.Equal(19_980, partial.ComputedPriceMinor);

        Assert.Throws<ArgumentOutOfRangeException>(() => ScaleBarcodeParser.ComputeTarePrice(500m, -10m, 50_000));
        Assert.Throws<InvalidOperationException>(() => ScaleBarcodeParser.ComputeTarePrice(200m, 200m, 50_000));

        // EAN-13 weight-embedded (prefix 21 + PLU 00412 + 00750g)
        var weightBarcode = BuildEan13WithCheckDigit("210041200750");
        var parsedWeight = ScaleBarcodeParser.Parse(weightBarcode);
        Assert.Equal("EAN13", parsedWeight.Format);
        Assert.Equal("00412", parsedWeight.ItemCodeOrPlu);
        Assert.Equal("WEIGHT_GRAMS", parsedWeight.EmbeddedType);
        Assert.Equal(750m, parsedWeight.WeightGrams);
        Assert.Null(parsedWeight.EmbeddedPriceMinor);

        // EAN-13 price-embedded (prefix 26 + PLU 00881 + 04500 minor = Rs 45.00)
        var priceBarcode = BuildEan13WithCheckDigit("260088104500");
        var parsedPrice = ScaleBarcodeParser.Parse(priceBarcode);
        Assert.Equal("EAN13", parsedPrice.Format);
        Assert.Equal("PRICE_MINOR", parsedPrice.EmbeddedType);
        Assert.Equal(4500, parsedPrice.EmbeddedPriceMinor);

        // UPC-A 12-digit variable measure (2 + 12345 + 12500)
        var upc = BuildUpcAWithCheckDigit("21234512500");
        var parsedUpc = ScaleBarcodeParser.Parse(upc);
        Assert.Equal("UPCA", parsedUpc.Format);
        Assert.Equal("12345", parsedUpc.ItemCodeOrPlu);
        Assert.Equal(12500, parsedUpc.EmbeddedPriceMinor);

        // Tampered check digit fails
        var badCheck = weightBarcode[..12] + ((int.Parse(weightBarcode[12..], CultureInfo.InvariantCulture) + 1) % 10);
        Assert.Throws<ArgumentException>(() => ScaleBarcodeParser.Parse(badCheck));
    }

    [Fact]
    public async Task BakeryPreorder_MultiDayShift_DeferredAdvance_ScalePickup_And_Realization_Reconciles()
    {
        var (maintConn, dbName, dbConn) = await CreateIsolatedDbAsync("sl4_bak");
        try
        {
            var tenantId = UuidV7.NewGuid();
            var outletId = UuidV7.NewGuid();
            var terminalId = UuidV7.NewGuid();
            var cashierId = UuidV7.NewGuid();
            var catId = UuidV7.NewGuid();
            var cakeItemId = UuidV7.NewGuid();
            var chocolateStockId = UuidV7.NewGuid();

            var ledger = new InvoiceLedgerService(dbConn);
            var invSvc = new InventoryBomService(dbConn);
            var pos = new PosOrderLifecycleService(dbConn, ledger);
            var khata = new KhataLedgerService(dbConn);
            var crm = new CustomerCrmAndLoyaltyService(dbConn, RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32));
            var prepaid = new DirectOrderingAndPrepaidService(dbConn);
            var bakery = new BakeryPreorderAndScaleService(dbConn, ledger, invSvc, new StubScale(1250m));

            await pos.UpsertMenuItemAsync(outletId, catId, "Cakes", cakeItemId, "BTC", "SKU-CAKE1", "Belgian Truffle Cake", "चॉकलेट केक", "VEG", "1905", "GST-5", "Bakery", 100_000, false, null);
            await invSvc.UpsertStockItemAsync(outletId, chocolateStockId, "CHOC-BASE", "Belgian Ganache Sponge", "kg", "kg", 1m, "FEFO", 2m, 20m, 30_000, true);
            await invSvc.RecordStockIntakeAsync(UuidV7.NewGuid(), outletId, chocolateStockId, "PURCHASE_GRN", 5m, 30_000, "CHOC-LOT1", DateTimeOffset.UtcNow.AddDays(3), DateTimeOffset.UtcNow.AddHours(-1));
            await invSvc.AddBomLineAsync(outletId, cakeItemId, chocolateStockId, 1m);

            // Outlet scale reading + custom prefix rule
            var scaleQuote = await bakery.ReadScaleAndComputeTarePriceAsync(tareWeightGrams: 250m, pricePerKgMinor: 100_000);
            Assert.Equal(1000m, scaleQuote.NetWeightGrams);
            Assert.Equal(100_000, scaleQuote.ComputedPriceMinor);

            await bakery.UpsertBarcodePrefixRuleAsync(outletId, "28", "WEIGHT_GRAMS", 5, 5);
            var customParsed = await bakery.ParseBarcodeForOutletAsync(outletId, BuildEan13WithCheckDigit("280099901500"));
            Assert.Equal("WEIGHT_GRAMS", customParsed.EmbeddedType);
            Assert.Equal(1500m, customParsed.WeightGrams);

            var cust = await crm.CreateOrUpdateCustomerAsync(outletId, "Rhea Kapoor", "+919112233445", null);

            // DAY 1 SHIFT: Booking with Cash Advance Deposit = 50_000 (Rs 500)
            var shift1Id = await pos.OpenShiftAsync(outletId, terminalId, cashierId, openingFloatMinor: 100_000);
            var preorder = await bakery.BookPreorderAsync(new BookBakeryPreorderRequest(
                UuidV7.NewGuid(), tenantId, outletId, cust.CustomerId, shift1Id, cashierId, terminalId,
                DateTimeOffset.UtcNow.AddDays(1),
                """{"weightKg":2.0,"flavor":"Belgian Truffle","message":"Happy Birthday Rhea"}""",
                EstimatedTotalMinor: 200_000,
                AdvancePaidMinor: 50_000,
                AdvanceTenderMode: "CASH"));

            Assert.Equal("ADV-000001", preorder.AdvanceReceiptNumber);
            Assert.Equal("BOOKED", preorder.Status);

            var defDay1 = await prepaid.GetDeferredRevenueReconciliationAsync(outletId);
            Assert.Equal(50_000, defDay1.TotalDeferredIssuedMinor);
            Assert.Equal(0, defDay1.TotalRealizedRedeemedMinor);
            Assert.Equal(50_000, defDay1.UnredeemedLiabilityRemainingMinor);

            // Reconcile Day 1 shift -> TodaySalesRevenue MUST BE 0, CashDrawer MUST INCLUDE 50_000 advance!
            var recon1 = await khata.ReconcileShiftAsync(outletId, shift1Id, countedCashDrawerMinor: 150_000);
            Assert.Equal(0, recon1.TodaySalesRevenueMinor);
            Assert.Equal(0, recon1.TodayCashSalesMinor);
            Assert.Equal(50_000, recon1.CashAdvanceDepositsMinor);
            Assert.Equal(150_000, recon1.ExpectedCashDrawerMinor);
            Assert.Equal(0, recon1.DrawerVarianceMinor);
            await pos.BlindCloseShiftAsync(shift1Id, 150_000);

            // Prep lifecycle transitions
            var inPrep = await bakery.TransitionPreorderStatusAsync(tenantId, outletId, preorder.PreorderId, "IN_PREP", cashierId, terminalId);
            Assert.Equal("IN_PREP", inPrep.Status);
            var ready = await bakery.TransitionPreorderStatusAsync(tenantId, outletId, preorder.PreorderId, "READY", cashierId, terminalId);
            Assert.Equal("READY", ready.Status);

            // DAY 2 SHIFT: Pickup with final adjusted total = 210_000 (200_000 base + 10_000 5% GST)
            // Advance applied = 50_000, Balance = 160_000 split 100_000 CASH + 60_000 UPI
            var shift2Id = await pos.OpenShiftAsync(outletId, terminalId, cashierId, openingFloatMinor: 80_000);
            var fulfillKey = UuidV7.NewGuid();
            var fulfilled = await bakery.FulfillAndSettlePreorderAsync(new FulfillPreorderRequest(
                fulfillKey, tenantId, outletId, preorder.PreorderId, shift2Id, cashierId, terminalId,
                "INV", "IN-GST-DPDP", "INR",
                [new PayFirstOrderLineInput(cakeItemId, "Belgian Truffle Cake", 2m, 100_000, 500, "1905", "Bakery")],
                [
                    new SplitTenderAllocation("CASH", 100_000, "CASH-PICKUP", null),
                    new SplitTenderAllocation("UPI", 60_000, "UPI-PICKUP", null)
                ]));

            Assert.Equal("FULFILLED", fulfilled.Preorder.Status);
            Assert.Equal("INV-000001", fulfilled.FinalInvoice.InvoiceNumber);
            Assert.Equal(210_000, fulfilled.FinalInvoice.GrandTotalMinor);
            Assert.Equal(50_000, fulfilled.AdvanceAppliedMinor);
            Assert.Equal(160_000, fulfilled.BalanceCollectedMinor);

            // Idempotent replay check
            var replayFulfill = await bakery.FulfillAndSettlePreorderAsync(new FulfillPreorderRequest(
                fulfillKey, tenantId, outletId, preorder.PreorderId, shift2Id, cashierId, terminalId,
                "INV", "IN-GST-DPDP", "INR",
                [new PayFirstOrderLineInput(cakeItemId, "Belgian Truffle Cake", 2m, 100_000, 500, "1905", "Bakery")],
                [
                    new SplitTenderAllocation("CASH", 100_000, "CASH-PICKUP", null),
                    new SplitTenderAllocation("UPI", 60_000, "UPI-PICKUP", null)
                ]));
            Assert.True(replayFulfill.ReplayedFromIdempotency);

            // Deferred liability cleared cleanly upon fulfillment
            var defDay2 = await prepaid.GetDeferredRevenueReconciliationAsync(outletId);
            Assert.Equal(50_000, defDay2.TotalDeferredIssuedMinor);
            Assert.Equal(50_000, defDay2.TotalRealizedRedeemedMinor);
            Assert.Equal(0, defDay2.UnredeemedLiabilityRemainingMinor);

            // Day 2 cash drawer = 80_000 float + 100_000 cash balance = 180_000 (Day 1 50k advance NOT double-counted!)
            // Day 2 revenue = full 210_000 realized on pickup!
            var recon2 = await khata.ReconcileShiftAsync(outletId, shift2Id, countedCashDrawerMinor: 180_000);
            Assert.Equal(210_000, recon2.TodaySalesRevenueMinor);
            Assert.Equal(100_000, recon2.TodayCashSalesMinor);
            Assert.Equal(0, recon2.CashAdvanceDepositsMinor);
            Assert.Equal(180_000, recon2.ExpectedCashDrawerMinor);
            Assert.Equal(0, recon2.DrawerVarianceMinor);

            // Check FEFO stock deducted cleanly (5 - 2 = 3 remaining)
            await using var sConn = new NpgsqlConnection(dbConn);
            await sConn.OpenAsync();
            var rem = Convert.ToDecimal(await new NpgsqlCommand(
                $"SELECT remaining_qty FROM public.stock_batches WHERE outlet_id = '{outletId}' AND stock_item_id = '{chocolateStockId}';",
                sConn).ExecuteScalarAsync());
            Assert.Equal(3m, rem);
        }
        finally
        {
            await DropDbAsync(maintConn, dbName);
        }
    }
}
