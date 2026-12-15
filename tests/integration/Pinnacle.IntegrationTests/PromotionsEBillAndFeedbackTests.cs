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
using Pinnacle.Data.EBills;
using Pinnacle.Data.Feedback;
using Pinnacle.Data.Ledger;
using Pinnacle.Data.Pos;
using Pinnacle.Data.Promotions;
using Pinnacle.Domain.Tax;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class PromotionsEBillAndFeedbackTests
{
    [Fact]
    public async Task Step2_5_Promotions_ConsentGated_Offline_EBill_Pdf_And_Zero_Review_Gating_Feedback_Pass()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var testDb = $"pinnacle_p25_{Guid.NewGuid():N}"[..28];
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
            var promoSvc = new PromotionEngineService(dbCsb.ConnectionString);
            await promoSvc.ApplyPromoEBillFeedbackMigrationsAsync(Path.Combine(AppContext.BaseDirectory, "Migrations"));

            var pepper = RandomNumberGenerator.GetBytes(32);
            var piiKey = RandomNumberGenerator.GetBytes(32);
            var crm = new CustomerCrmAndLoyaltyService(dbCsb.ConnectionString, pepper, piiKey);
            var ledger = new InvoiceLedgerService(dbCsb.ConnectionString);
            var pos = new PosOrderLifecycleService(dbCsb.ConnectionString, ledger);
            var ebill = new EBillService(dbCsb.ConnectionString, RandomNumberGenerator.GetBytes(32));
            var feedback = new FeedbackService(dbCsb.ConnectionString, RandomNumberGenerator.GetBytes(32));

            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var terminalId = Guid.NewGuid();
            var staffId = Guid.NewGuid();

            var now = new DateTimeOffset(2026, 12, 15, 18, 0, 0, TimeSpan.Zero);
            var dobMd = now.ToString("MM-dd"); // matching customer birthday today
            var customer = await crm.CreateOrUpdateCustomerAsync(outletId, "Ananya Rao", "+919777666555", "ananya@example.test", dobMd);

            // 1. Promotions: Birthday milestone (20% up to cap 150.00 INR, max 1/year) + excluded Alcohol category + Phone Farming (>3 bills/day)
            var foodCat = Guid.NewGuid();
            var liquorCat = Guid.NewGuid();
            await promoSvc.UpsertPromotionRuleAsync(outletId, new PromotionRuleDefinition(
                Guid.NewGuid(), "Birthday 20%", "MILESTONE_DATE", null,
                DiscountBps: 2000, FlatDiscountMinor: 0, MinBillSubtotalMinor: 50_000, MaxDiscountCapMinor: 15_000,
                ValidChannels: ["DINE_IN", "QSR"], ExcludedCategoryIds: [liquorCat], Stackable: false, PriorityOrder: 1));

            var bill1Lines = new[]
            {
                new PromotionOrderLineContext(foodCat, 100_000),
                new PromotionOrderLineContext(liquorCat, 80_000) // excluded from discount!
            };
            // 20% of 100,000 = 20,000 capped strictly to max_discount_cap_minor = 15,000!
            var eval1 = await promoSvc.EvaluateAndRecordAsync(tenantId, outletId, Guid.NewGuid(), customer.CustomerId, "DINE_IN", bill1Lines, null, now);
            Assert.Equal(15_000, eval1.TotalDiscountMinor);
            Assert.Equal(1, eval1.CustomerDailyBillCount);
            Assert.False(eval1.PhoneFarmingAlertTriggered);

            // Second birthday claim in same calendar year yields 0 (max 1/calendar year enforced!)
            var eval2 = await promoSvc.EvaluateAndRecordAsync(tenantId, outletId, Guid.NewGuid(), customer.CustomerId, "DINE_IN", bill1Lines, null, now);
            Assert.Equal(0, eval2.TotalDiscountMinor);
            Assert.Equal(2, eval2.CustomerDailyBillCount);

            // 3rd & 4th attachments in one day trigger Phone-Farming Loss Prevention Alert!
            var eval3 = await promoSvc.EvaluateAndRecordAsync(tenantId, outletId, Guid.NewGuid(), customer.CustomerId, "DINE_IN", bill1Lines, null, now);
            Assert.Equal(3, eval3.CustomerDailyBillCount);
            Assert.False(eval3.PhoneFarmingAlertTriggered);
            var eval4 = await promoSvc.EvaluateAndRecordAsync(tenantId, outletId, Guid.NewGuid(), customer.CustomerId, "DINE_IN", bill1Lines, null, now);
            Assert.Equal(4, eval4.CustomerDailyBillCount);
            Assert.True(eval4.PhoneFarmingAlertTriggered);

            // 2. E-Bill: 100% offline QR + valid statutory PDF + consent/opt-in gating on messaging
            var shiftId = await pos.OpenShiftAsync(outletId, terminalId, staffId, 10_000);
            var gst5 = new TaxRuleGroup("GST_5", false, [new("CGST", "CGST", 250), new("SGST", "SGST", 250)]);
            var inv = await ledger.IssueClosedInvoiceAsync(new IssueInvoiceRequest(
                tenantId, outletId, Guid.NewGuid(), shiftId, staffId, terminalId, "INV-EB", "IN-GST-DPDP", "INR",
                [new("Biryani", "996331", 2, 40_000, 0, false, gst5)]));

            var ebillDoc = new CanonicalEBillDocument(
                inv.InvoiceId, "PINNACLE Hospitality Pvt. Ltd.", "29AABCU9603R1ZM", "11223344556677",
                inv.InvoiceNumber, inv.IssuedAtUtc, "INR", inv.SubtotalMinor, inv.DiscountMinor,
                inv.TaxTotalMinor, inv.GrandTotalMinor, "996331 (5%)", inv.InvoiceHash);

            var localQr = await ebill.GenerateOfflineLocalQrEBillAsync(tenantId, outletId, inv.InvoiceId, staffId, terminalId, ebillDoc, now, isReissue: true);
            Assert.StartsWith("https://pinnacle-hub.local/ebill/", localQr.LocalQrUrl);
            var pdfText = Encoding.ASCII.GetString(localQr.StatutoryPdfBytes);
            Assert.StartsWith("%PDF-1.4", pdfText);
            Assert.Contains("%%EOF", pdfText);
            Assert.Contains("29AABCU9603R1ZM", pdfText);
            Assert.Contains("11223344556677", pdfText);
            Assert.Contains("996331", pdfText);
            Assert.Contains(inv.InvoiceNumber, pdfText);

            var msgMock = new MockMessagingProvider();
            // Messaging provider NEVER called when Owner opt-in false OR customer consent false
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ebill.DispatchOptInDigitalEBillAsync(outletId, customer.CustomerId, inv.InvoiceId, "WHATSAPP", ownerMessagingOptInEnabled: false, ebillDoc, msgMock, now));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ebill.DispatchOptInDigitalEBillAsync(outletId, customer.CustomerId, inv.InvoiceId, "WHATSAPP", ownerMessagingOptInEnabled: true, ebillDoc, msgMock, now));
            Assert.Equal(0, msgMock.SendCount);

            await crm.SetConsentAsync(customer.CustomerId, "DIGITAL_RECEIPT", true);
            Assert.True(await ebill.DispatchOptInDigitalEBillAsync(outletId, customer.CustomerId, inv.InvoiceId, "WHATSAPP", ownerMessagingOptInEnabled: true, ebillDoc, msgMock, now));
            Assert.Equal(1, msgMock.SendCount);

            // 3. Feedback: ZERO Review Gating (1-star & 5-star receive identical Google Review URL), low rating raises recovery alert, duplicate rejected!
            await feedback.ConfigureOutletGooglePlaceAsync(outletId, "ChIJ_PINNACLE_PLACE_123", lowRatingThreshold: 3);

            var order1 = Guid.NewGuid();
            var fb1 = await feedback.SubmitOrderFeedbackAsync(new SubmitOrderFeedbackInput(
                outletId, order1, feedback.IssueOrderFeedbackToken(outletId, order1),
                OverallRating: 1, FoodRating: 1, ServiceRating: 2, AmbienceRating: 3, ValueRating: 2,
                PrivateComment: "Arrived cold"));

            var order2 = Guid.NewGuid();
            var fb5 = await feedback.SubmitOrderFeedbackAsync(new SubmitOrderFeedbackInput(
                outletId, order2, feedback.IssueOrderFeedbackToken(outletId, order2),
                OverallRating: 5, FoodRating: 5, ServiceRating: 5, AmbienceRating: 5, ValueRating: 5,
                PrivateComment: "Loved it"));

            Assert.Equal("https://search.google.com/local/writereview?placeid=ChIJ_PINNACLE_PLACE_123", fb1.GoogleReviewUrl);
            Assert.Equal(fb1.GoogleReviewUrl, fb5.GoogleReviewUrl); // Strictly ZERO Google Review gating!
            Assert.True(fb1.ServiceRecoveryAlertRaised);
            Assert.Equal("PENDING", fb1.RecoveryStatus);
            Assert.False(fb5.ServiceRecoveryAlertRaised);

            await feedback.ResolveRecoveryAsync(outletId, fb1.FeedbackId, "RESOLVED", "Offered sincere apology & remake");

            // Duplicate submission for same order_id rejected cleanly
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                feedback.SubmitOrderFeedbackAsync(new SubmitOrderFeedbackInput(
                    outletId, order1, feedback.IssueOrderFeedbackToken(outletId, order1),
                    5, 5, 5, 5, 5, "Duplicate retry")));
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

    private sealed class MockMessagingProvider : IEbillMessagingProvider
    {
        public int SendCount { get; private set; }
        public Task SendDigitalReceiptAsync(string channel, string destinationMaskedOrToken, string receiptSummaryUrl, byte[] pdfBytes, CancellationToken ct = default)
        {
            SendCount++;
            return Task.CompletedTask;
        }
    }
}
