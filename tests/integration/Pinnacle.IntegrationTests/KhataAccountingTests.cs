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
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class KhataAccountingTests
{
    [Fact]
    public async Task Step2_4_Khata_Limits_Fifo_Aging_PriorDay_Drawer_Separation_And_CreditNote_Reversal_Pass()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var testDb = $"pinnacle_khata_{Guid.NewGuid():N}"[..28];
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
            var pepper = RandomNumberGenerator.GetBytes(32);
            var piiKey = RandomNumberGenerator.GetBytes(32);
            var crm = new CustomerCrmAndLoyaltyService(dbCsb.ConnectionString, pepper, piiKey);
            var khata = new KhataLedgerService(dbCsb.ConnectionString);
            await khata.ApplyKhataMigrationsAsync(Path.Combine(AppContext.BaseDirectory, "Migrations"));

            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var terminalId = Guid.NewGuid();
            var cashierId = Guid.NewGuid();
            var managerId = Guid.NewGuid();

            var cashierNoOverride = new AuthorizationSubject(
                RbacPolicyEngine.StaffAudience, cashierId, tenantId, StaffRole.Cashier,
                new HashSet<Guid> { outletId }, new HashSet<string>(), terminalId);
            var managerActor = new AuthorizationSubject(
                RbacPolicyEngine.StaffAudience, managerId, tenantId, StaffRole.Manager,
                new HashSet<Guid> { outletId }, new HashSet<string>(), terminalId);

            var customer = await crm.CreateOrUpdateCustomerAsync(outletId, "Corporate Diner", "+919111222333");
            var account = await khata.OpenAccountAsync(outletId, customer.CustomerId, creditLimitMinor: 50_000);

            var gst5 = new TaxRuleGroup("GST_5", false, [new("CGST", "CGST", 250), new("SGST", "SGST", 250)]);
            var shiftDay1 = await pos.OpenShiftAsync(outletId, terminalId, cashierId, 10_000);
            var now = DateTimeOffset.UtcNow;

            // Create 4 aged Khata invoices across aging buckets: 70d, 45d, 20d, and 5d
            async Task<IssuedInvoiceRecord> MakeInv(Guid shift, long minor) =>
                await ledger.IssueClosedInvoiceAsync(new IssueInvoiceRequest(
                    tenantId, outletId, Guid.NewGuid(), shift, cashierId, terminalId,
                    "INV-K", "IN-GST-DPDP", "INR", [new("Corporate Lunch", "996331", 1, minor, 0, false, gst5)]));

            var inv70d = await MakeInv(shiftDay1, 10_000); // gross 10,500
            var inv45d = await MakeInv(shiftDay1, 10_000); // gross 10,500
            var inv20d = await MakeInv(shiftDay1, 10_000); // gross 10,500
            var inv5d = await MakeInv(shiftDay1, 10_000);  // gross 10,500

            await khata.PostBillToKhataAsync(UuidV7.NewGuid(), outletId, account.KhataAccountId, inv70d.InvoiceId, inv70d.GrandTotalMinor, cashierNoOverride, now.AddDays(-70));
            await khata.PostBillToKhataAsync(UuidV7.NewGuid(), outletId, account.KhataAccountId, inv45d.InvoiceId, inv45d.GrandTotalMinor, cashierNoOverride, now.AddDays(-45));
            await khata.PostBillToKhataAsync(UuidV7.NewGuid(), outletId, account.KhataAccountId, inv20d.InvoiceId, inv20d.GrandTotalMinor, cashierNoOverride, now.AddDays(-20));
            var balAfter4 = await khata.PostBillToKhataAsync(UuidV7.NewGuid(), outletId, account.KhataAccountId, inv5d.InvoiceId, inv5d.GrandTotalMinor, cashierNoOverride, now.AddDays(-5));
            Assert.Equal(42_000, balAfter4);

            // Check exact aging buckets before repayment
            var agingBefore = await khata.GetAgingSummaryAsync(outletId, now);
            Assert.Equal(10_500, agingBefore.Bucket0To15DaysMinor);
            Assert.Equal(10_500, agingBefore.Bucket16To30DaysMinor);
            Assert.Equal(10_500, agingBefore.Bucket31To60DaysMinor);
            Assert.Equal(10_500, agingBefore.Bucket60PlusDaysMinor);

            // 1. Over-limit check: balance 42,000 + 21,000 = 63,000 > limit 50,000 -> blocked without override token!
            var invOver = await MakeInv(shiftDay1, 20_000); // gross 21,000
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                khata.PostBillToKhataAsync(UuidV7.NewGuid(), outletId, account.KhataAccountId, invOver.InvoiceId, invOver.GrandTotalMinor, cashierNoOverride, now));

            // With Manager 60s override ticket, over-limit succeeds and sets status OVER_LIMIT
            var overrideCashier = cashierNoOverride with
            {
                OverrideTicket = new OverrideApprovalTicket("OVR-KH-1", tenantId, outletId, Permissions.KhataPostOverLimit, now.AddSeconds(-5), now.AddSeconds(55), false)
            };
            var balOver = await khata.PostBillToKhataAsync(UuidV7.NewGuid(), outletId, account.KhataAccountId, invOver.InvoiceId, invOver.GrandTotalMinor, overrideCashier, now);
            Assert.Equal(63_000, balOver);

            // 2. Shift Day 2: settle a NEW cash invoice (5,250) AND collect 15,000 CASH against prior-day Khata (FIFO pays off 70d 10,500 + 4,500 of 45d!)
            var shiftDay2 = await pos.OpenShiftAsync(outletId, terminalId, cashierId, openingFloatMinor: 20_000);
            var catId = Guid.NewGuid();
            var itemId = Guid.NewGuid();
            await pos.UpsertMenuItemAsync(outletId, catId, "Meals", itemId, "ML1", "SKU-ML1", "Daily Meal", "दैनिक थाली", "VEG", "996331", "GST_5", "HOT", 5_000, false, null);
            var day2Ord = await pos.CreateOrderWithLinesAsync(UuidV7.NewGuid(), outletId, null, "QSR", [new OrderLineAddInput(itemId, 1, [])], gst5);
            await pos.CloseOrderAndRecordPaymentsAsync(
                UuidV7.NewGuid(), tenantId, outletId, day2Ord.OrderId, shiftDay2, cashierId, terminalId,
                "INV-DAY2", "IN-GST-DPDP", "INR", gst5, [("CASH", 5_250L, "CSH-DAY2", null)]);

            var receipt = await khata.RecordRepaymentAsync(UuidV7.NewGuid(), outletId, account.KhataAccountId, shiftDay2, "CASH", 15_000, cashierNoOverride);
            Assert.Equal("KH-000001", receipt.ReceiptNumber);
            Assert.Equal(48_000, receipt.BalanceAfterMinor);

            // Shift Day 2 Reconciliation Proof:
            // TodaySalesRevenue = 5,250 ONLY (prior-day 15,000 Khata collection does NOT inflate Today Sales Revenue!)
            // ExpectedCashDrawer = 20,000 float + 5,250 cash sales + 15,000 Khata cash = 40,250 -> 0 variance!
            var recon = await khata.ReconcileShiftAsync(outletId, shiftDay2, countedCashDrawerMinor: 40_250);
            Assert.Equal(5_250, recon.TodaySalesRevenueMinor);
            Assert.Equal(15_000, recon.KhataCashCollectionsMinor);
            Assert.Equal(40_250, recon.ExpectedCashDrawerMinor);
            Assert.Equal(0L, recon.DrawerVarianceMinor);

            // FIFO aging updated accurately: 70d paid in full (0), 45d reduced by 4,500 -> 6,000 remaining!
            var agingAfterPay = await khata.GetAgingSummaryAsync(outletId, now);
            Assert.Equal(0L, agingAfterPay.Bucket60PlusDaysMinor);
            Assert.Equal(6_000, agingAfterPay.Bucket31To60DaysMinor);

            // 3. Credit Note reverses exact Khata debit on inv5d (10,500)
            var cn = await adv.IssueAuditedCreditNoteAsync(new CreditNoteIssueRequest(
                UuidV7.NewGuid(), tenantId, outletId, inv5d.InvoiceId, shiftDay2, managerActor,
                "Corporate order cancelled", inv5d.GrandTotalMinor, "KHATA_REVERSAL", "CN-KH-1"));
            var balAfterCn = await khata.ReverseKhataDebitForCreditNoteAsync(
                UuidV7.NewGuid(), outletId, account.KhataAccountId, inv5d.InvoiceId, cn.CreditNoteId, inv5d.GrandTotalMinor);
            Assert.Equal(37_500, balAfterCn);

            // 4. Immutability trigger blocks modifying or deleting khata_ledger_entries
            await using (var checkConn = new NpgsqlConnection(dbCsb.ConnectionString))
            {
                await checkConn.OpenAsync();
                await using var mutCmd = new NpgsqlCommand("UPDATE public.khata_ledger_entries SET delta_minor = 0;", checkConn);
                var pgEx = await Assert.ThrowsAsync<PostgresException>(() => mutCmd.ExecuteNonQueryAsync());
                Assert.Equal("42501", pgEx.SqlState);
            }

            // 5. Reminder consent check requires BOTH Owner opt-in AND Customer KHATA_REMINDER consent
            Assert.False(await khata.CanSendKhataReminderAsync(customer.CustomerId, ownerMessagingOptIn: true));
            await crm.SetConsentAsync(customer.CustomerId, "KHATA_REMINDER", true);
            Assert.False(await khata.CanSendKhataReminderAsync(customer.CustomerId, ownerMessagingOptIn: false));
            Assert.True(await khata.CanSendKhataReminderAsync(customer.CustomerId, ownerMessagingOptIn: true));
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
