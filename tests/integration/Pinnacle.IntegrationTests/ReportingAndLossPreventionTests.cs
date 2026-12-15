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
using Pinnacle.Data.Khata;
using Pinnacle.Data.Ledger;
using Pinnacle.Data.Pos;
using Pinnacle.Data.Reporting;
using Pinnacle.Domain.Analytics;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class ReportingAndLossPreventionTests
{
    [Fact]
    public void BusinessOptimization_MenuEngineering_MarketBasket_RevPash_Sla_TipPool_Pass()
    {
        var menu = BusinessOptimizationEngine.AnalyzeMenuEngineering(
        [
            new MenuItemSalesInput("Truffle Naan", 120, 25000, 5000, 60),
            new MenuItemSalesInput("Soup Special", 15, 18000, 12000, 1)
        ]);
        Assert.Equal(MenuQuadrant.Star, menu.First(m => m.ItemName == "Truffle Naan").Quadrant);
        Assert.Equal(MenuQuadrant.Dog, menu.First(m => m.ItemName == "Soup Special").Quadrant);
        Assert.Equal(0.5m, menu.First(m => m.ItemName == "Truffle Naan").ModifierAttachRate);

        var pairs = BusinessOptimizationEngine.ComputeMarketBasketAffinity(
        [
            ["Butter Chicken", "Garlic Naan", "Lassi"],
            ["Butter Chicken", "Garlic Naan"],
            ["Paneer Tikka", "Butter Naan"]
        ]);
        Assert.Contains(pairs, p => p.ItemA == "Butter Chicken" && p.ItemB == "Garlic Naan" && p.CoOccurrences == 2);

        Assert.Equal(25.00m, BusinessOptimizationEngine.ComputeRevPash(1_000_000, 40, 10m));
        Assert.Equal(125.00m, BusinessOptimizationEngine.ComputeSplh(1_000_000, 80m));

        var sla = BusinessOptimizationEngine.ComputeStationPercentiles("HOT_GRILL", [120, 180, 240, 300, 420, 480, 540, 600, 720, 900]);
        Assert.Equal(420, sla.P50Seconds);
        Assert.Equal(720, sla.P90Seconds);
    }

    [Fact]
    public async Task Step3_2_Analytics_Reconcile_Ledger_TipPool_Sums_100Percent_And_Seeded_Anomalies_Detected()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var testDb = $"pinnacle_rep_{Guid.NewGuid():N}"[..28];
        var maintCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = "postgres" };
        var dbCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = testDb };

        await using (var mConn = new NpgsqlConnection(maintCsb.ConnectionString))
        {
            await mConn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{testDb}\";", mConn);
            await cmd.ExecuteNonQueryAsync();
        }

        try
        {
            var ledger = new InvoiceLedgerService(dbCsb.ConnectionString);
            var pos = new PosOrderLifecycleService(dbCsb.ConnectionString, ledger);
            var adv = new AdvancedPosService(dbCsb.ConnectionString, ledger);
            var khata = new KhataLedgerService(dbCsb.ConnectionString);
            var crm = new CustomerCrmAndLoyaltyService(dbCsb.ConnectionString, RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32));
            var rep = new SmartReportingService(dbCsb.ConnectionString);
            await rep.ApplyReportingMigrationsAsync(Path.Combine(AppContext.BaseDirectory, "Migrations"));

            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var terminalId = Guid.NewGuid();
            var actorId = Guid.NewGuid();
            var actor = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, actorId, tenantId, StaffRole.Manager, new HashSet<Guid> { outletId }, new HashSet<string>(), terminalId);

            var gst5 = new TaxRuleGroup("GST_5", false, [new("CGST", "CGST", 250), new("SGST", "SGST", 250)]);
            var shiftId = await pos.OpenShiftAsync(outletId, terminalId, actorId, 50_000);

            var cust = await crm.CreateOrUpdateCustomerAsync(outletId, "Test Cust", "+919000111222");
            var kAcc = await khata.OpenAccountAsync(outletId, cust.CustomerId, 500_000);

            var catId = Guid.NewGuid();
            var itemId = Guid.NewGuid();
            await pos.UpsertMenuItemAsync(outletId, catId, "Main", itemId, "M1", "SKU-1", "Thali", "थाली", "VEG", "996331", "GST_5", "HOT", 10_000, false, null);

            var ord = await pos.CreateOrderWithLinesAsync(UuidV7.NewGuid(), outletId, null, "DINE_IN", [new OrderLineAddInput(itemId, 2, [])], gst5);
            var inv1 = await pos.CloseOrderAndRecordPaymentsAsync(
                UuidV7.NewGuid(), tenantId, outletId, ord.OrderId, shiftId, actorId, terminalId,
                "INV-R1", "IN-GST-DPDP", "INR", gst5, [("CASH", 21_000L, "CSH-1", null)]);

            // Close shift intentionally short by -15,000 minor units to seed cash variance anomaly!
            await pos.BlindCloseShiftAsync(shiftId, countedCashMinor: 50_000 + 21_000 - 15_000);

            // Seed Khata debit + collection & verify pulse ledger reconciliation
            var inv2 = await ledger.IssueClosedInvoiceAsync(new IssueInvoiceRequest(
                tenantId, outletId, Guid.NewGuid(), shiftId, actorId, terminalId,
                "INV-R2", "IN-GST-DPDP", "INR", [new("Catering", "996331", 1, 20_000, 0, false, gst5)]));
            await khata.PostBillToKhataAsync(UuidV7.NewGuid(), outletId, kAcc.KhataAccountId, inv2.InvoiceId, inv2.GrandTotalMinor, actor, DateTimeOffset.UtcNow);
            await khata.RecordRepaymentAsync(UuidV7.NewGuid(), outletId, kAcc.KhataAccountId, shiftId, "CASH", 5_000, actor);

            var pulse = await rep.GetExecutivePulseAsync(outletId, DateTimeOffset.UtcNow);
            Assert.Equal(ReportDataSource.LOCAL_LIVE, pulse.DataSource);
            Assert.Equal(42_000, pulse.GrossInvoicedMinor); // 21,000 + 21,000 (Khata collection 5,000 NOT double counted!)
            Assert.Equal(5_000, pulse.PriorDayKhataCollectedMinor);
            Assert.Equal(2_000, pulse.TaxTotalMinor);

            // Tip pool exact 100% conservation across prime amount 10,007 minor units
            var tipShares = await rep.PersistTipPoolDistributionAsync(outletId, shiftId, 10_007,
            [
                new TipParticipantWeight(Guid.NewGuid(), 480),
                new TipParticipantWeight(Guid.NewGuid(), 320),
                new TipParticipantWeight(Guid.NewGuid(), 240)
            ]);
            Assert.Equal(10_007, tipShares.Sum(s => s.AmountMinor));

            // Seed Rider COD shortfall + 3 Credit Notes by same actor
            var riderId = Guid.NewGuid();
            var codRes = await rep.RecordRiderCodSettlementAsync(outletId, riderId, shiftId, 25_000, 22_500);
            Assert.Equal(-2_500, codRes.VarianceMinor);

            for (var c = 0; c < 3; c++)
            {
                await adv.IssueAuditedCreditNoteAsync(new CreditNoteIssueRequest(
                    UuidV7.NewGuid(), tenantId, outletId, inv1.InvoiceId, shiftId, actor, $"Test CN {c}", 100, "CASH", $"CN-REF-{c}"));
            }

            var anomalies = await rep.ScanAndPersistAnomaliesAsync(outletId, cashVarianceAlertThresholdMinor: 10_000);
            Assert.Contains(anomalies, a => a.AnomalyType == "SHIFT_CASH_VARIANCE_SPIKE");
            Assert.Contains(anomalies, a => a.AnomalyType == "RIDER_COD_SHORTFALL");
            Assert.Contains(anomalies, a => a.AnomalyType == "EXCESSIVE_REFUNDS_BY_ACTOR");
        }
        finally
        {
            await using var mConn = new NpgsqlConnection(maintCsb.ConnectionString);
            await mConn.OpenAsync();
            await using var term = new NpgsqlCommand($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{testDb}';", mConn);
            await term.ExecuteNonQueryAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{testDb}\";", mConn);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
