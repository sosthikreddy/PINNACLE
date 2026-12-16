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
using System.Text;
using Npgsql;
using Pinnacle.Data.Customers;
using Pinnacle.Data.Hardware;
using Pinnacle.Data.Inventory;
using Pinnacle.Data.Khata;
using Pinnacle.Data.Ledger;
using Pinnacle.Data.Migrations;
using Pinnacle.Data.Payments;
using Pinnacle.Data.Pos;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;
using Pinnacle.Hal.Contracts;
using Pinnacle.Hal.Payments;
using Pinnacle.Security.Webhooks;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class Phase1FloorPaymentsAndFailoverTests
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

    private static async Task<(string MaintConn, string DbName, string DbConn)> CreateIsolatedDbAsync()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");
        var dbName = $"pinnacle_ph1_{Guid.NewGuid():N}"[..28];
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
            Path.Combine(AppContext.BaseDirectory, "Migrations"));

        return (maintCsb.ConnectionString, dbName, dbCsb.ConnectionString);
    }

    private static async Task DropDbAsync(string maintConn, string dbName)
    {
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

    [Fact]
    public async Task Phase1_EndToEnd_DailyKotReset_UpiEdcUtr_PettyCashReconciliation_OfflineBlocks_Printers_StockAvT()
    {
        var (maintConn, dbName, dbConn) = await CreateIsolatedDbAsync();
        try
        {
            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var terminal1 = Guid.NewGuid();
            var terminal2 = Guid.NewGuid();
            var cashierId = Guid.NewGuid();
            var managerId = Guid.NewGuid();
            var categoryId = Guid.NewGuid();
            var itemTandoor = Guid.NewGuid();
            var itemBar = Guid.NewGuid();

            var ledger = new InvoiceLedgerService(dbConn);
            var pos = new PosOrderLifecycleService(dbConn, ledger);
            var adv = new AdvancedPosService(dbConn, ledger);
            var paySvc = new PaymentWebhookService(dbConn);
            var drawer = new CapturingCashDrawer();
            var pettySvc = new PettyCashService(dbConn, drawer);
            var crm = new CustomerCrmAndLoyaltyService(dbConn, RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32));
            var khata = new KhataLedgerService(dbConn);
            var invSvc = new InventoryBomService(dbConn);
            var stockCountSvc = new StockCountService(dbConn);
            var printerSvc = new PrinterStationService(dbConn);
            var blockSvc = new TerminalBlockLeaseService(dbConn);

            var gst5 = new TaxRuleGroup("GST-5", false, [new("CGST", "CGST 2.5%", 250), new("SGST", "SGST 2.5%", 250)]);
            await pos.UpsertMenuItemAsync(outletId, categoryId, "Mains", itemTandoor, "PTK", "SKU-PTK", "Paneer Tikka", "पनीर टिक्का", "VEG", "996331", "GST-5", "TANDOOR", 20_000, false, null);
            await pos.UpsertMenuItemAsync(outletId, categoryId, "Drinks", itemBar, "LME", "SKU-LME", "Fresh Lime Soda", "लाइम सोडा", "VEG", "996331", "GST-5", "BAR", 10_000, false, null);
            await pos.UpdateOutletKotResetPolicyAsync(outletId, kotResetHourLocal: 4, outletTimezone: "Asia/Kolkata");

            var shiftId = await pos.OpenShiftAsync(outletId, terminal1, cashierId, openingFloatMinor: 100_000);

            // 1. Daily Resetting KOT Number across business day boundary (Asia/Kolkata rollover at 04:00 local)
            var ord1 = await pos.CreateOrderWithLinesAsync(UuidV7.NewGuid(), outletId, null, "DINE_IN",
                [new(itemTandoor, 1, []), new(itemBar, 1, [])], gst5);
            // 2026-12-16 22:30 IST == 17:00 UTC
            var kotDay1Evening = await pos.FireOrderKotIdempotentAsync(UuidV7.NewGuid(), outletId, ord1.OrderId, new DateTimeOffset(2026, 12, 16, 17, 0, 0, TimeSpan.Zero));
            Assert.Equal(2, kotDay1Evening.Tickets!.Count);
            Assert.Equal(new[] { 1, 2 }, kotDay1Evening.Tickets.Select(t => t.KotNumber).OrderBy(x => x).ToArray());

            var ord2 = await pos.CreateOrderWithLinesAsync(UuidV7.NewGuid(), outletId, null, "DINE_IN",
                [new(itemTandoor, 1, [])], gst5);
            // 2026-12-17 01:30 IST == 2026-12-16 20:00 UTC (BEFORE 04:00 reset -> STILL belongs to 2026-12-16 -> KOT-003!)
            var kotLateNight = await pos.FireOrderKotIdempotentAsync(UuidV7.NewGuid(), outletId, ord2.OrderId, new DateTimeOffset(2026, 12, 16, 20, 0, 0, TimeSpan.Zero));
            Assert.Equal(3, kotLateNight.Tickets![0].KotNumber);
            Assert.Equal("KOT-003", kotLateNight.Tickets[0].KotDisplayNumber);

            var ord3 = await pos.CreateOrderWithLinesAsync(UuidV7.NewGuid(), outletId, null, "DINE_IN",
                [new(itemTandoor, 1, [])], gst5);
            // 2026-12-17 05:00 IST == 2026-12-16 23:30 UTC (AFTER 04:00 reset -> RESETS cleanly to KOT-001!)
            var kotNextMorning = await pos.FireOrderKotIdempotentAsync(UuidV7.NewGuid(), outletId, ord3.OrderId, new DateTimeOffset(2026, 12, 16, 23, 30, 0, TimeSpan.Zero));
            Assert.Equal(1, kotNextMorning.Tickets![0].KotNumber);
            Assert.Equal("KOT-001", kotNextMorning.Tickets[0].KotDisplayNumber);

            // 2. Dynamic UPI QR, EDC Push, Webhook Auto-Settle & Audited Offline UTR Fallback
            var invUpi = await ledger.IssueClosedInvoiceAsync(new IssueInvoiceRequest(
                tenantId, outletId, ord1.OrderId, shiftId, cashierId, terminal1, "INV", "IN-GST-DPDP", "INR",
                [new TaxCalculationLineInput("Paneer Tikka", "996331", 1, 20_000, 0, false, gst5)]));
            var registry = PaymentTerminalRegistry.CreateDefaultWithTransport("cafe@okaxis", "PINNACLE Cafe");
            var qrIntent = await paySvc.InitiateTerminalIntentWithQrAsync(
                UuidV7.NewGuid(), outletId, invUpi.InvoiceId, "MANUAL_DYNAMIC_UPI", invUpi.GrandTotalMinor, "INR", registry, shiftId, awaitWebhookCallback: true);
            Assert.Equal("PENDING", qrIntent.Status);
            Assert.StartsWith("upi://pay?pa=cafe%40okaxis", qrIntent.DynamicQrPayload);
            Assert.Contains($"&am={invUpi.GrandTotalMinor / 100.0m:0.00}", qrIntent.DynamicQrPayload);

            var hmacSecret = RandomNumberGenerator.GetBytes(32);
            var now = DateTimeOffset.UtcNow;
            var whBody = Encoding.UTF8.GetBytes("{\"event\":\"upi.captured\"}");
            var whSig = WebhookSignatureValidator.ComputeHmacSha256SignatureHeader(hmacSecret, now.ToUnixTimeSeconds(), whBody);
            var whRes = await paySvc.ProcessHmacWebhookAsync(
                "MANUAL_DYNAMIC_UPI", outletId, "evt_upi_auto_1", hmacSecret, whSig, whBody,
                qrIntent.TerminalTxnId, "UPI-UTR-77889900", null, now);
            Assert.True(whRes.AutoSettledInvoice);
            Assert.NotNull(whRes.RecordedPaymentId);

            // Second invoice paid via EDC Pine Labs Dynamic Intent + Offline UTR fallback when ISP is down
            var invFallback = await ledger.IssueClosedInvoiceAsync(new IssueInvoiceRequest(
                tenantId, outletId, ord2.OrderId, shiftId, cashierId, terminal1, "INV", "IN-GST-DPDP", "INR",
                [new TaxCalculationLineInput("Paneer Tikka", "996331", 1, 20_000, 0, false, gst5)]));
            var edcIntent = await paySvc.InitiateTerminalIntentWithQrAsync(
                UuidV7.NewGuid(), outletId, invFallback.InvoiceId, "PINE_LABS", invFallback.GrandTotalMinor, "INR", registry, shiftId, awaitWebhookCallback: true);
            Assert.NotNull(edcIntent.DynamicQrPayload);

            var cashierSubject = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, cashierId, tenantId, StaffRole.Cashier, new HashSet<Guid> { outletId }, new HashSet<string>(), terminal1);
            var utrRes = await paySvc.RecordOfflineUtrFallbackAsync(new OfflineUtrFallbackRequest(
                UuidV7.NewGuid(), tenantId, outletId, edcIntent.TerminalTxnId, shiftId, cashierSubject, terminal1,
                "UTR9911223344", "ISP link offline during peak dinner rush", now));
            Assert.True(utrRes.AutoSettledInvoice);
            // Duplicate UTR blocked across bills
            var edcIntent2 = await paySvc.InitiateTerminalIntentWithQrAsync(
                UuidV7.NewGuid(), outletId, invFallback.InvoiceId, "PINE_LABS", 5_000, "INR", registry, shiftId, awaitWebhookCallback: true);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                paySvc.RecordOfflineUtrFallbackAsync(new OfflineUtrFallbackRequest(
                    UuidV7.NewGuid(), tenantId, outletId, edcIntent2.TerminalTxnId, shiftId, cashierSubject, terminal1,
                    "UTR9911223344", "Reused UTR attempt", now)));

            // 3. Petty Cash Vouchers + Unified Shift Close Math:
            // Cash Sales (40_000) + Khata Cash Collected (15_000) - Cash Refund (5_000) - Petty Cash (25_000 + 75_000 = 100_000) + Opening Float (100_000) = 50_000
            var ordCash = await pos.CreateOrderWithLinesAsync(UuidV7.NewGuid(), outletId, null, "QSR", [new(itemTandoor, 2, [])], gst5); // 42_000 -> split 40_000 CASH + 2_000 UPI
            await pos.CloseOrderAndRecordPaymentsAsync(UuidV7.NewGuid(), tenantId, outletId, ordCash.OrderId, shiftId, cashierId, terminal1, "INV", "IN-GST-DPDP", "INR", gst5,
                [("CASH", 40_000, "CASH-1", null), ("DYNAMIC_UPI_QR", 2_000, "UPI-SPLIT", null)]);

            // Khata Cash collection (15_000) + Non-Cash Khata collection (30_000)
            var cust = await crm.CreateOrUpdateCustomerAsync(outletId, "Vikram Corporate", "+919876543210", null);
            var khAcc = await khata.OpenAccountAsync(outletId, cust.CustomerId, 500_000, 30);
            var cashierSubjectKhata = cashierSubject;
            await khata.PostBillToKhataAsync(UuidV7.NewGuid(), outletId, khAcc.KhataAccountId, invUpi.InvoiceId, 45_000, cashierSubjectKhata, now.AddDays(-20));
            await khata.RecordRepaymentAsync(UuidV7.NewGuid(), outletId, khAcc.KhataAccountId, shiftId, "CASH", 15_000, cashierSubject);
            await khata.RecordRepaymentAsync(UuidV7.NewGuid(), outletId, khAcc.KhataAccountId, shiftId, "UPI", 30_000, cashierSubject);

            // Cash Credit Note Refund (5_000)
            var managerSubject = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, managerId, tenantId, StaffRole.Manager, new HashSet<Guid> { outletId }, new HashSet<string>(), terminal1);
            await adv.IssueAuditedCreditNoteAsync(new CreditNoteIssueRequest(
                UuidV7.NewGuid(), tenantId, outletId, invUpi.InvoiceId, shiftId, managerSubject,
                "PARTIAL_ITEM_RETURN", 5_000, "CASH", "CN-CASH-1"));

            await pettySvc.ConfigureThresholdAsync(outletId, managerApprovalThresholdMinor: 50_000);
            var pcv1 = await pettySvc.IssueVoucherAsync(new IssuePettyCashVoucherRequest(
                UuidV7.NewGuid(), tenantId, outletId, shiftId, "ICE", 25_000, "Emergency bar ice blocks", null, cashierSubject, terminal1, now));
            Assert.Equal("PCV-000001", pcv1.VoucherNumber);
            Assert.Equal("AUTO_APPROVED", pcv1.ApprovalStatus);

            // Above threshold denied for Cashier without Override Ticket
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                pettySvc.IssueVoucherAsync(new IssuePettyCashVoucherRequest(
                    UuidV7.NewGuid(), tenantId, outletId, shiftId, "COOKING_GAS", 75_000, "Emergency cylinder refill", null, cashierSubject, terminal1, now)));

            // With Manager 60s override succeeds as PCV-000002
            var cashierWithOverride = cashierSubject with
            {
                OverrideTicket = new OverrideApprovalTicket("OV-PETTY-1", tenantId, outletId, Permissions.CashDrawerNoSale, now.AddSeconds(-5), now.AddSeconds(55), false)
            };
            var pcv2 = await pettySvc.IssueVoucherAsync(new IssuePettyCashVoucherRequest(
                UuidV7.NewGuid(), tenantId, outletId, shiftId, "COOKING_GAS", 75_000, "Emergency cylinder refill", null, cashierWithOverride, terminal1, now, managerId));
            Assert.Equal("PCV-000002", pcv2.VoucherNumber);
            Assert.Equal("MANAGER_APPROVED", pcv2.ApprovalStatus);
            Assert.Equal(2, drawer.Kicks.Count);

            // Verify Khata reconciler AND Pos BlindClose compute identical expected cash = 50_000!
            var recon = await khata.ReconcileShiftAsync(outletId, shiftId, countedCashDrawerMinor: 50_000);
            Assert.Equal(100_000, recon.PettyCashPayoutsMinor);
            Assert.Equal(15_000, recon.KhataCashCollectionsMinor);
            Assert.Equal(5_000, recon.CashRefundsTodayMinor);
            Assert.Equal(50_000, recon.ExpectedCashDrawerMinor);
            Assert.Equal(0, recon.DrawerVarianceMinor);

            var blindClose = await pos.BlindCloseShiftAsync(shiftId, countedCashMinor: 50_000);
            Assert.Equal(50_000, blindClose.ExpectedCashMinor);
            Assert.Equal(100_000, blindClose.PettyCashPayoutsMinor);
            Assert.Equal(0, blindClose.VarianceMinor);

            // 4. Multi-Terminal Offline Block Leasing & Per-Series Gap-Free Hash Chains
            var blkT2 = await blockSvc.LeaseOrResumeOfflineBlockAsync(outletId, terminal2, "T02", cashierId, blockSize: 50);
            Assert.Equal("INV-T02", blkT2.SeriesPrefix);
            Assert.Equal(1, blkT2.RangeStart);
            Assert.Equal(50, blkT2.RangeEnd);

            var offInv1 = await blockSvc.SyncOrIssueFromTerminalBlockAsync(new OfflineTerminalInvoiceInput(
                UuidV7.NewGuid(), tenantId, outletId, terminal2, blkT2.BlockId, 1, ord3.OrderId, shiftId, cashierId,
                "IN-GST-DPDP", "INR", 0, now.AddMinutes(-3), [new("Paneer Tikka", "996331", 1, 20_000, 0, false, gst5)]));
            Assert.Equal("INV-T02-000001", offInv1.InvoiceNumber);

            var allChains = await ledger.VerifyAllSeriesHashChainsAsync(outletId);
            Assert.True(allChains["INV"].IsValid);
            Assert.True(allChains["INV-T02"].IsValid);

            // Re-leasing resumes gap-free at sequence 2!
            var blkT2Resume = await blockSvc.LeaseOrResumeOfflineBlockAsync(outletId, terminal2, "T02", cashierId, blockSize: 50);
            Assert.Equal(2, blkT2Resume.NextSequenceNo);

            // 5. Batch 1 Printer IP Mapping + Physical Stock Count AvT
            var p1 = await printerSvc.UpsertPrinterAsync(tenantId, outletId, managerId, terminal1,
                new PrinterDeviceInput(null, "Tandoor Thermal 80", "LAN_TCP_9100", "192.168.1.210", 9100, 80, "EPSON_ESC_POS", true));
            var route = await printerSvc.UpsertStationRouteAsync(tenantId, outletId, managerId, terminal1,
                new StationPrinterRouteInput("KDS_KOT_STATION", "Tandoor", p1.PrinterId, null, 2, true));
            Assert.Equal("Tandoor", route.StationOrCounterKey);
            var printTest = await printerSvc.RunTestPrintAsync(outletId, p1.PrinterId, "PINNACLE Test Bistro", simulateOnly: true);
            Assert.Equal("ESC_POS_VERIFIED_DRY_RUN", printTest.Status);
            Assert.True(printTest.PayloadBytesCount > 30);

            var stockId = Guid.NewGuid();
            await invSvc.UpsertStockItemAsync(outletId, stockId, "PNR-KG", "Fresh Paneer", "kg", "kg", 1m, "FIFO", 2m, 10m, 40_000, true);
            await invSvc.RecordStockIntakeAsync(UuidV7.NewGuid(), outletId, stockId, "PURCHASE_GRN", 10m, 40_000, "BATCH-1", now.AddDays(5), now.AddHours(-2));
            await invSvc.AddBomLineAsync(outletId, itemTandoor, stockId, 0.5m);
            await invSvc.DeductSaleBomAtomicAsync(UuidV7.NewGuid(), outletId, ordCash.OrderId, itemTandoor, 1, "QSR", now.AddHours(-1)); // Theoretical 9.5 left

            var countRes = await stockCountSvc.SubmitPhysicalStockCountAsync(new SubmitStockCountRequest(
                UuidV7.NewGuid(), tenantId, outletId, managerSubject, terminal1, "Night Shift Audit", now,
                [new StockCountLineInput(stockId, 9.0m, "Unrecorded shrinkage")]));
            Assert.Equal(-20_000, countRes.NetVarianceCostMinor); // -0.5 kg * 40_000 = -20_000

            var avt = await invSvc.ComputeAvTVarianceReportAsync(outletId, now.AddDays(-1), now.AddMinutes(5));
            var paneerAvt = Assert.Single(avt);
            Assert.Equal(1.0m, paneerAvt.ActualUsageQty);        // 10.0 - 9.0
            Assert.Equal(0.5m, paneerAvt.TheoreticalBomUsageQty); // 0.5
            Assert.Equal(0.5m, paneerAvt.AvTVarianceQty);        // 0.5 unexplained variance
        }
        finally
        {
            await DropDbAsync(maintConn, dbName);
        }
    }
}
