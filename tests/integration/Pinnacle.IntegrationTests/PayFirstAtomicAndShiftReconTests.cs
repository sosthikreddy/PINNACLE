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
using Pinnacle.Data.Hardware;
using Pinnacle.Data.Inventory;
using Pinnacle.Data.Khata;
using Pinnacle.Data.Ledger;
using Pinnacle.Data.Migrations;
using Pinnacle.Data.Pos;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Pos;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;
using Pinnacle.Hal.Contracts;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class PayFirstAtomicAndShiftReconTests
{
    private sealed class CapturingCashDrawer : ICashDrawer
    {
        public List<string> Kicks { get; } = new();

        public Task KickOpenAsync(string reason, string? overrideApprovalToken = null, CancellationToken ct = default)
        {
            Kicks.Add(reason);
            return Task.CompletedTask;
        }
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
    public async Task PayFirst_AtomicCheckout_DailyTokenReset_TeaShopNoKot_Rollback_And_Idempotency()
    {
        var (maintConn, dbName, dbConn) = await CreateIsolatedDbAsync("sl2_pf");
        try
        {
            var tenantId = UuidV7.NewGuid();
            var outletId = UuidV7.NewGuid();
            var terminalId = UuidV7.NewGuid();
            var cashierId = UuidV7.NewGuid();
            var managerId = UuidV7.NewGuid();
            var catId = UuidV7.NewGuid();
            var burgerId = UuidV7.NewGuid();
            var coffeeId = UuidV7.NewGuid();
            var puffId = UuidV7.NewGuid();
            var bunStockId = UuidV7.NewGuid();
            var pastryStockId = UuidV7.NewGuid();

            var ledger = new InvoiceLedgerService(dbConn);
            var invSvc = new InventoryBomService(dbConn);
            var pos = new PosOrderLifecycleService(dbConn, ledger);
            var profileSvc = new StoreProfileConfigService(dbConn);
            var payFirst = new PayFirstAtomicCheckoutService(dbConn, ledger, invSvc);

            var broadcastAuto86 = new List<Guid>();
            invSvc.Auto86Broadcasted += (_, itemId) => broadcastAuto86.Add(itemId);

            await pos.UpdateOutletKotResetPolicyAsync(outletId, kotResetHourLocal: 4, outletTimezone: "Asia/Kolkata");
            await profileSvc.GetOrInitializeAsync(tenantId, outletId);
            var qsrConfig = await profileSvc.UpdateConfigAsync(new UpdateStoreProfileFlagsRequest(
                tenantId, outletId, managerId, terminalId, DateTimeOffset.UtcNow,
                "Configure QSR vertical", BusinessProfile: BusinessProfiles.Qsr, ApplyPresetDefaults: true));
            Assert.Equal(KotTriggers.AutoOnPaid, qsrConfig.KotTrigger);
            Assert.True(qsrConfig.TokenDisplayEnabled);

            await pos.UpsertMenuItemAsync(outletId, catId, "Burgers", burgerId, "BGR", "SKU-BGR", "Veg Burger", "बर्गर", "VEG", "996331", "GST-5", "Grill", 15_000, false, null);
            await pos.UpsertMenuItemAsync(outletId, catId, "Drinks", coffeeId, "CCF", "SKU-CCF", "Cold Coffee", "कॉफी", "VEG", "996331", "GST-5", "Beverage", 10_000, false, null);
            await pos.UpsertMenuItemAsync(outletId, catId, "Snacks", puffId, "PUF", "SKU-PUF", "Limited Puff", "पफ", "VEG", "996331", "GST-5", "Bakery", 5_000, false, null);

            await invSvc.UpsertStockItemAsync(outletId, bunStockId, "BUN-EA", "Burger Bun", "pcs", "pcs", 1m, "FEFO", 2m, 50m, 1_500, true);
            await invSvc.RecordStockIntakeAsync(UuidV7.NewGuid(), outletId, bunStockId, "PURCHASE_GRN", 10m, 1_500, "BUN-LOT1", DateTimeOffset.UtcNow.AddDays(3), DateTimeOffset.UtcNow.AddHours(-2));
            await invSvc.AddBomLineAsync(outletId, burgerId, bunStockId, 1m);

            await invSvc.UpsertStockItemAsync(outletId, pastryStockId, "PASTRY-EA", "Puff Sheet", "pcs", "pcs", 1m, "FEFO", 1m, 20m, 1_000, true);
            await invSvc.RecordStockIntakeAsync(UuidV7.NewGuid(), outletId, pastryStockId, "PURCHASE_GRN", 0.5m, 1_000, "PUF-LOT1", DateTimeOffset.UtcNow.AddDays(2), DateTimeOffset.UtcNow.AddHours(-2));
            await invSvc.AddBomLineAsync(outletId, puffId, pastryStockId, 1m);

            var shiftId = await pos.OpenShiftAsync(outletId, terminalId, cashierId, openingFloatMinor: 100_000);

            // (a) QSR atomic Pay-First checkout on Day 1 evening (2026-12-16 22:30 IST = 17:00 UTC)
            var day1EveningUtc = new DateTimeOffset(2026, 12, 16, 17, 0, 0, TimeSpan.Zero);
            var idemp1 = UuidV7.NewGuid();
            var res1 = await payFirst.ExecuteAtomicCheckoutAsync(new PayFirstCheckoutRequest(
                idemp1, tenantId, outletId, shiftId, cashierId, terminalId,
                "COUNTER", "INV", "IN-GST-DPDP", "INR", qsrConfig,
                [
                    new PayFirstOrderLineInput(burgerId, "Veg Burger", 1m, 15_000, 500, "996331", "Grill"),
                    new PayFirstOrderLineInput(coffeeId, "Cold Coffee", 1m, 10_000, 500, "996331", "Beverage")
                ],
                [
                    new SplitTenderAllocation("CASH", 20_000, "CASH-COUNTER", null),
                    new SplitTenderAllocation("DYNAMIC_UPI_QR", 6_250, "UPI-UTR-1001", null)
                ],
                BusinessTimestampUtc: day1EveningUtc));

            Assert.False(res1.ReplayedFromIdempotency);
            Assert.Equal("INV-000001", res1.Invoice.InvoiceNumber);
            Assert.Equal(26_250, res1.Invoice.GrandTotalMinor);
            Assert.Equal(1, res1.TokenNumber);
            Assert.Equal("001", res1.TokenDisplayNumber);
            Assert.Equal(2, res1.FiredKots.Count);
            Assert.Equal(new[] { "KOT-001", "KOT-002" }, res1.FiredKots.Select(k => k.KotDisplayNumber).OrderBy(x => x).ToArray());

            var queueDay1 = await payFirst.ListActiveTokenQueueAsync(outletId, day1EveningUtc.AddMinutes(5));
            var tok1 = Assert.Single(queueDay1);
            Assert.Equal("001", tok1.TokenDisplayNumber);
            Assert.Equal("PREPARING", tok1.Status);

            var readyTok = await payFirst.UpdateTokenStatusAsync(outletId, tok1.TokenId, "READY", day1EveningUtc.AddMinutes(6));
            Assert.Equal("READY", readyTok.Status);
            Assert.NotNull(readyTok.ReadyAtUtc);
            Assert.Null(readyTok.CollectedAtUtc);

            var collectedTok = await payFirst.UpdateTokenStatusAsync(outletId, tok1.TokenId, "COLLECTED", day1EveningUtc.AddMinutes(7));
            Assert.Equal("COLLECTED", collectedTok.Status);
            Assert.NotNull(collectedTok.CollectedAtUtc);
            Assert.Empty(await payFirst.ListActiveTokenQueueAsync(outletId, day1EveningUtc.AddMinutes(8), includeCollected: false));
            Assert.Single(await payFirst.ListActiveTokenQueueAsync(outletId, day1EveningUtc.AddMinutes(8), includeCollected: true));

            // (d) Idempotency guard replay with identical key returns exact result with ZERO side effects
            var replay1 = await payFirst.ExecuteAtomicCheckoutAsync(new PayFirstCheckoutRequest(
                idemp1, tenantId, outletId, shiftId, cashierId, terminalId,
                "COUNTER", "INV", "IN-GST-DPDP", "INR", qsrConfig,
                [
                    new PayFirstOrderLineInput(burgerId, "Veg Burger", 1m, 15_000, 500, "996331", "Grill"),
                    new PayFirstOrderLineInput(coffeeId, "Cold Coffee", 1m, 10_000, 500, "996331", "Beverage")
                ],
                [
                    new SplitTenderAllocation("CASH", 20_000, "CASH-COUNTER", null),
                    new SplitTenderAllocation("DYNAMIC_UPI_QR", 6_250, "UPI-UTR-1001", null)
                ],
                BusinessTimestampUtc: day1EveningUtc));

            Assert.True(replay1.ReplayedFromIdempotency);
            Assert.Equal(res1.OrderId, replay1.OrderId);
            Assert.Equal(res1.Invoice.InvoiceNumber, replay1.Invoice.InvoiceNumber);
            Assert.Equal("001", replay1.TokenDisplayNumber);

            await using (var chkConn = new NpgsqlConnection(dbConn))
            {
                await chkConn.OpenAsync();
                var remainingBuns = Convert.ToDecimal(await new NpgsqlCommand(
                    $"SELECT remaining_qty FROM public.stock_batches WHERE outlet_id = '{outletId}' AND stock_item_id = '{bunStockId}';",
                    chkConn).ExecuteScalarAsync());
                Assert.Equal(9m, remainingBuns); // 10 - 1 = 9 (not 8!)

                var invCntAfterReplay = Convert.ToInt64(await new NpgsqlCommand(
                    $"SELECT COUNT(*) FROM public.invoices WHERE outlet_id = '{outletId}';",
                    chkConn).ExecuteScalarAsync());
                Assert.Equal(1L, invCntAfterReplay);
            }

            // Late night BEFORE 04:00 IST (2026-12-17 01:30 IST = 2026-12-16 20:00 UTC) -> STILL Token 002, Invoice INV-000002
            var lateNightUtc = new DateTimeOffset(2026, 12, 16, 20, 0, 0, TimeSpan.Zero);
            var res2 = await payFirst.ExecuteAtomicCheckoutAsync(new PayFirstCheckoutRequest(
                UuidV7.NewGuid(), tenantId, outletId, shiftId, cashierId, terminalId,
                "COUNTER", "INV", "IN-GST-DPDP", "INR", qsrConfig,
                [new PayFirstOrderLineInput(coffeeId, "Cold Coffee", 1m, 10_000, 500, "996331", "Beverage")],
                [new SplitTenderAllocation("CASH", 10_500, "CASH-COUNTER", null)],
                BusinessTimestampUtc: lateNightUtc));
            Assert.Equal(2, res2.TokenNumber);
            Assert.Equal("002", res2.TokenDisplayNumber);
            Assert.Equal("INV-000002", res2.Invoice.InvoiceNumber);

            // Next morning AFTER 04:00 IST (2026-12-17 05:00 IST = 2026-12-16 23:30 UTC) -> Token RESETS to 001 & KOT-001 while Invoice stays monotonic INV-000003!
            var nextMorningUtc = new DateTimeOffset(2026, 12, 16, 23, 30, 0, TimeSpan.Zero);
            var res3 = await payFirst.ExecuteAtomicCheckoutAsync(new PayFirstCheckoutRequest(
                UuidV7.NewGuid(), tenantId, outletId, shiftId, cashierId, terminalId,
                "COUNTER", "INV", "IN-GST-DPDP", "INR", qsrConfig,
                [new PayFirstOrderLineInput(burgerId, "Veg Burger", 1m, 15_000, 500, "996331", "Grill")],
                [new SplitTenderAllocation("UPI", 15_750, "UPI-UTR-1003", null)],
                BusinessTimestampUtc: nextMorningUtc));
            Assert.Equal(1, res3.TokenNumber);
            Assert.Equal("001", res3.TokenDisplayNumber);
            Assert.Equal("INV-000003", res3.Invoice.InvoiceNumber);
            Assert.Single(res3.FiredKots);
            Assert.Equal("KOT-001", res3.FiredKots[0].KotDisplayNumber);

            // (b) TEA_SHOP profile (kot_trigger = 'NONE', token_display_enabled = false) -> 0 KOTs, 0 tokens, valid INV-000004
            var teaConfig = await profileSvc.UpdateConfigAsync(new UpdateStoreProfileFlagsRequest(
                tenantId, outletId, managerId, terminalId, nextMorningUtc.AddMinutes(10),
                "Switch to Tea Shop profile", BusinessProfile: BusinessProfiles.TeaShop, ApplyPresetDefaults: true));
            Assert.Equal(KotTriggers.None, teaConfig.KotTrigger);
            Assert.False(teaConfig.TokenDisplayEnabled);

            var resTea = await payFirst.ExecuteAtomicCheckoutAsync(new PayFirstCheckoutRequest(
                UuidV7.NewGuid(), tenantId, outletId, shiftId, cashierId, terminalId,
                "COUNTER", "INV", "IN-GST-DPDP", "INR", teaConfig,
                [new PayFirstOrderLineInput(null, "Masala Chai", 2m, 2_000, 0, "996331", "Tea Counter")],
                [new SplitTenderAllocation("CASH", 4_000, "CASH-TEA", null)],
                BusinessTimestampUtc: nextMorningUtc.AddMinutes(15)));

            Assert.Equal("INV-000004", resTea.Invoice.InvoiceNumber);
            Assert.Null(resTea.TokenNumber);
            Assert.Null(resTea.TokenDisplayNumber);
            Assert.Empty(resTea.FiredKots);

            await using (var teaChkConn = new NpgsqlConnection(dbConn))
            {
                await teaChkConn.OpenAsync();
                Assert.Equal(0L, Convert.ToInt64(await new NpgsqlCommand(
                    $"SELECT COUNT(*) FROM public.kitchen_tickets WHERE order_id = '{resTea.OrderId}';", teaChkConn).ExecuteScalarAsync()));
                Assert.Equal(0L, Convert.ToInt64(await new NpgsqlCommand(
                    $"SELECT COUNT(*) FROM public.token_display_queue WHERE order_id = '{resTea.OrderId}';", teaChkConn).ExecuteScalarAsync()));
            }

            // (c)(i) Rollback integrity: Tender mismatch leaves all counts and sequences untouched
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                payFirst.ExecuteAtomicCheckoutAsync(new PayFirstCheckoutRequest(
                    UuidV7.NewGuid(), tenantId, outletId, shiftId, cashierId, terminalId,
                    "COUNTER", "INV", "IN-GST-DPDP", "INR", qsrConfig,
                    [new PayFirstOrderLineInput(coffeeId, "Cold Coffee", 1m, 10_000, 500, "996331", "Beverage")],
                    [new SplitTenderAllocation("CASH", 10_000, "SHORT-CASH", null)], // Expected 10_500
                    BusinessTimestampUtc: nextMorningUtc.AddMinutes(20))));

            // (c)(ii) Rollback integrity: Insufficient BOM stock rolls back invoice, payment, token & KOT
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                payFirst.ExecuteAtomicCheckoutAsync(new PayFirstCheckoutRequest(
                    UuidV7.NewGuid(), tenantId, outletId, shiftId, cashierId, terminalId,
                    "COUNTER", "INV", "IN-GST-DPDP", "INR", qsrConfig,
                    [new PayFirstOrderLineInput(puffId, "Limited Puff", 1m, 5_000, 500, "996331", "Bakery")], // Only 0.5 pastry sheet left!
                    [new SplitTenderAllocation("CASH", 5_250, "CASH-PUFF", null)],
                    BusinessTimestampUtc: nextMorningUtc.AddMinutes(25))));

            await using (var rbConn = new NpgsqlConnection(dbConn))
            {
                await rbConn.OpenAsync();
                Assert.Equal(4L, Convert.ToInt64(await new NpgsqlCommand(
                    $"SELECT COUNT(*) FROM public.invoices WHERE outlet_id = '{outletId}';", rbConn).ExecuteScalarAsync()));
                Assert.Equal(4L, Convert.ToInt64(await new NpgsqlCommand(
                    $"SELECT last_sequence_no FROM public.invoice_sequences WHERE outlet_id = '{outletId}' AND series_prefix = 'INV';", rbConn).ExecuteScalarAsync()));
                Assert.Equal(1, Convert.ToInt32(await new NpgsqlCommand(
                    $"SELECT last_sequence_no FROM public.token_daily_sequences WHERE outlet_id = '{outletId}' AND business_date = DATE '2026-12-17';", rbConn).ExecuteScalarAsync()));
                Assert.Equal(1, Convert.ToInt32(await new NpgsqlCommand(
                    $"SELECT last_sequence_no FROM public.kot_daily_sequences WHERE outlet_id = '{outletId}' AND business_date = DATE '2026-12-17';", rbConn).ExecuteScalarAsync()));
            }

            var chains = await ledger.VerifyAllSeriesHashChainsAsync(outletId);
            Assert.True(chains["INV"].IsValid);
        }
        finally
        {
            await DropDbAsync(maintConn, dbName);
        }
    }

    [Fact]
    public async Task BlindShiftClose_ExactCashMath_With_PayFirst_KhataCash_AdvanceDeposits_PettyCash_And_CashRefund()
    {
        var (maintConn, dbName, dbConn) = await CreateIsolatedDbAsync("sl2_rec");
        try
        {
            var tenantId = UuidV7.NewGuid();
            var outletId = UuidV7.NewGuid();
            var terminalId = UuidV7.NewGuid();
            var cashierId = UuidV7.NewGuid();
            var managerId = UuidV7.NewGuid();
            var catId = UuidV7.NewGuid();
            var platterId = UuidV7.NewGuid();

            var ledger = new InvoiceLedgerService(dbConn);
            var invSvc = new InventoryBomService(dbConn);
            var pos = new PosOrderLifecycleService(dbConn, ledger);
            var adv = new AdvancedPosService(dbConn, ledger);
            var drawer = new CapturingCashDrawer();
            var pettySvc = new PettyCashService(dbConn, drawer);
            var crm = new CustomerCrmAndLoyaltyService(dbConn, RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32));
            var khata = new KhataLedgerService(dbConn);
            var profileSvc = new StoreProfileConfigService(dbConn);
            var payFirst = new PayFirstAtomicCheckoutService(dbConn, ledger, invSvc);

            var gst5 = new TaxRuleGroup("GST-5", false, [new("CGST", "CGST 2.5%", 250), new("SGST", "SGST 2.5%", 250)]);
            await pos.UpsertMenuItemAsync(outletId, catId, "Platters", platterId, "PLT", "SKU-PLT", "Platter Combo", "प्लाटर", "VEG", "996331", "GST-5", "Main Kitchen", 40_000, false, null);

            var now = DateTimeOffset.UtcNow;
            await profileSvc.GetOrInitializeAsync(tenantId, outletId);
            var cafeConfig = await profileSvc.UpdateConfigAsync(new UpdateStoreProfileFlagsRequest(
                tenantId, outletId, managerId, terminalId, now.AddDays(-1),
                "Cafe preset", BusinessProfile: BusinessProfiles.Cafe, ApplyPresetDefaults: true));

            // 1. Historical prior closed shift with credit invoice posted 15 days ago (35_000 on Khata)
            var priorShiftId = await pos.OpenShiftAsync(outletId, terminalId, cashierId, openingFloatMinor: 50_000);
            var priorOrd = await pos.CreateOrderWithLinesAsync(UuidV7.NewGuid(), outletId, null, "DINE_IN", [new(platterId, 1, [])], gst5);
            var invPrior = await ledger.IssueClosedInvoiceAsync(new IssueInvoiceRequest(
                tenantId, outletId, priorOrd.OrderId, priorShiftId, cashierId, terminalId, "INV", "IN-GST-DPDP", "INR",
                [new TaxCalculationLineInput("Prior Credit Meal", "996331", 1, 35_000, 0, false, gst5)]));

            var cust = await crm.CreateOrUpdateCustomerAsync(outletId, "Aarav Catering Client", "+919988776655", null);
            var khAcc = await khata.OpenAccountAsync(outletId, cust.CustomerId, 500_000, 30);
            var cashierSubject = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, cashierId, tenantId, StaffRole.Cashier, new HashSet<Guid> { outletId }, new HashSet<string>(), terminalId);
            var managerSubject = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, managerId, tenantId, StaffRole.Manager, new HashSet<Guid> { outletId }, new HashSet<string>(), terminalId);

            await khata.PostBillToKhataAsync(UuidV7.NewGuid(), outletId, khAcc.KhataAccountId, invPrior.InvoiceId, 35_000, cashierSubject, now.AddDays(-15));
            await pos.BlindCloseShiftAsync(priorShiftId, countedCashMinor: 50_000);

            // 2. Open TODAY'S shift with OpeningFloat = 100_000 (Rs 1,000.00)
            var shiftId = await pos.OpenShiftAsync(outletId, terminalId, cashierId, openingFloatMinor: 100_000);

            // A) Pay-First split sale: 42_000 total = 25_000 CASH + 17_000 CARD
            var saleRes = await payFirst.ExecuteAtomicCheckoutAsync(new PayFirstCheckoutRequest(
                UuidV7.NewGuid(), tenantId, outletId, shiftId, cashierId, terminalId,
                "COUNTER", "INV", "IN-GST-DPDP", "INR", cafeConfig,
                [new PayFirstOrderLineInput(platterId, "Platter Combo", 1m, 40_000, 500, "996331", "Main Kitchen")],
                [
                    new SplitTenderAllocation("CASH", 25_000, "CASH-COUNTER", null),
                    new SplitTenderAllocation("CARD", 17_000, "EDC-9901", "4455")
                ],
                BusinessTimestampUtc: now));
            Assert.Equal(42_000, saleRes.Invoice.GrandTotalMinor);

            // B) Khata collection today from prior credit invoice: +15_000 CASH + 20_000 UPI (must NOT inflate TodaySalesRevenueMinor!)
            await khata.RecordRepaymentAsync(UuidV7.NewGuid(), outletId, khAcc.KhataAccountId, shiftId, "CASH", 15_000, cashierSubject);
            await khata.RecordRepaymentAsync(UuidV7.NewGuid(), outletId, khAcc.KhataAccountId, shiftId, "UPI", 20_000, cashierSubject);

            // C) Unredeemed Bakery/Catering Advance Deposits in deferred_revenue_ledger:
            //    +20_000 CASH advance deposit (included in drawer, excluded from TodaySalesRevenueMinor!)
            //    +5_000 UPI advance deposit (excluded from cash drawer AND excluded from TodaySalesRevenueMinor!)
            await using (var advConn = new NpgsqlConnection(dbConn))
            {
                await advConn.OpenAsync();
                await using (var cmdCash = new NpgsqlCommand(
                    """
                    INSERT INTO public.deferred_revenue_ledger
                    (entry_id, outlet_id, instrument_type, instrument_id, invoice_id, entry_type, amount_minor, idempotency_key, occurred_at_utc, shift_id, tender_mode)
                    VALUES (@eid, @oid, 'RESERVATION_DEPOSIT', @iid, NULL, 'DEFERRED_ISSUED', 20000, @ik, @ts, @sid, 'CASH');
                    """,
                    advConn))
                {
                    cmdCash.Parameters.AddWithValue("eid", UuidV7.NewGuid());
                    cmdCash.Parameters.AddWithValue("oid", outletId);
                    cmdCash.Parameters.AddWithValue("iid", UuidV7.NewGuid());
                    cmdCash.Parameters.AddWithValue("ik", UuidV7.NewGuid());
                    cmdCash.Parameters.AddWithValue("ts", now);
                    cmdCash.Parameters.AddWithValue("sid", shiftId);
                    await cmdCash.ExecuteNonQueryAsync();
                }

                await using (var cmdUpi = new NpgsqlCommand(
                    """
                    INSERT INTO public.deferred_revenue_ledger
                    (entry_id, outlet_id, instrument_type, instrument_id, invoice_id, entry_type, amount_minor, idempotency_key, occurred_at_utc, shift_id, tender_mode)
                    VALUES (@eid, @oid, 'RESERVATION_DEPOSIT', @iid, NULL, 'DEFERRED_ISSUED', 5000, @ik, @ts, @sid, 'UPI');
                    """,
                    advConn))
                {
                    cmdUpi.Parameters.AddWithValue("eid", UuidV7.NewGuid());
                    cmdUpi.Parameters.AddWithValue("oid", outletId);
                    cmdUpi.Parameters.AddWithValue("iid", UuidV7.NewGuid());
                    cmdUpi.Parameters.AddWithValue("ik", UuidV7.NewGuid());
                    cmdUpi.Parameters.AddWithValue("ts", now);
                    cmdUpi.Parameters.AddWithValue("sid", shiftId);
                    await cmdUpi.ExecuteNonQueryAsync();
                }
            }

            // D) Cash Credit Note Refund: -4_000 CASH
            await adv.IssueAuditedCreditNoteAsync(new CreditNoteIssueRequest(
                UuidV7.NewGuid(), tenantId, outletId, saleRes.Invoice.InvoiceId, shiftId, managerSubject,
                "PARTIAL_ITEM_RETURN", 4_000, "CASH", "CN-SL2-1"));

            // E) Petty Cash Payout: -12_000 CASH
            await pettySvc.ConfigureThresholdAsync(outletId, managerApprovalThresholdMinor: 50_000);
            var pcv = await pettySvc.IssueVoucherAsync(new IssuePettyCashVoucherRequest(
                UuidV7.NewGuid(), tenantId, outletId, shiftId, "ICE", 12_000, "Emergency bar & prep ice", null, cashierSubject, terminalId, now));
            Assert.Equal("PCV-000001", pcv.VoucherNumber);

            // Expected Cash = 100_000 + 25_000 + 15_000 + 20_000 - 4_000 - 12_000 = 144_000
            // Net Today Sales Revenue = 42_000 - 4_000 credit note = 38_000 (excludes 35k Khata collections & 25k unredeemed advances!)
            var recon = await khata.ReconcileShiftAsync(outletId, shiftId, countedCashDrawerMinor: 144_000);
            Assert.Equal(100_000, recon.OpeningFloatMinor);
            Assert.Equal(38_000, recon.TodaySalesRevenueMinor);
            Assert.Equal(25_000, recon.TodayCashSalesMinor);
            Assert.Equal(15_000, recon.KhataCashCollectionsMinor);
            Assert.Equal(20_000, recon.KhataNonCashCollectionsMinor);
            Assert.Equal(20_000, recon.CashAdvanceDepositsMinor);
            Assert.Equal(4_000, recon.CashRefundsTodayMinor);
            Assert.Equal(12_000, recon.PettyCashPayoutsMinor);
            Assert.Equal(144_000, recon.ExpectedCashDrawerMinor);
            Assert.Equal(0, recon.DrawerVarianceMinor);

            // Off by 1 paisa check
            var shortRecon = await khata.ReconcileShiftAsync(outletId, shiftId, countedCashDrawerMinor: 143_999);
            Assert.Equal(-1, shortRecon.DrawerVarianceMinor);

            var closed = await pos.BlindCloseShiftAsync(shiftId, countedCashMinor: 144_000);
            Assert.Equal(144_000, closed.ExpectedCashMinor);
            Assert.Equal(20_000, closed.CashAdvanceDepositsMinor);
            Assert.Equal(15_000, closed.KhataCashCollectedMinor);
            Assert.Equal(12_000, closed.PettyCashPayoutsMinor);
            Assert.Equal(4_000, closed.CashRefundsMinor);
            Assert.Equal(0, closed.VarianceMinor);

            await using var sConn = new NpgsqlConnection(dbConn);
            await sConn.OpenAsync();
            await using var sCmd = new NpgsqlCommand(
                $"SELECT expected_cash_minor, variance_minor, cash_advance_deposits_minor FROM public.register_shifts WHERE shift_id = '{shiftId}';",
                sConn);
            await using var sr = await sCmd.ExecuteReaderAsync();
            Assert.True(await sr.ReadAsync());
            Assert.Equal(144_000, sr.GetInt64(0));
            Assert.Equal(0, sr.GetInt64(1));
            Assert.Equal(20_000, sr.GetInt64(2));
        }
        finally
        {
            await DropDbAsync(maintConn, dbName);
        }
    }
}
