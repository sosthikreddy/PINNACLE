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
using Pinnacle.Data.Ledger;
using Pinnacle.Data.Pos;
using Pinnacle.Data.Payments;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;
using Pinnacle.Hal.Contracts;
using Pinnacle.Hal.Payments;
using Pinnacle.Security.Licensing;
using Pinnacle.Security.Webhooks;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class WebhookSecurityTests
{
    [Fact]
    public async Task Priority_Payment_Drivers_Enforce_DynamicUpi_And_Pci_Masked_Last4_Only()
    {
        var registry = PaymentTerminalRegistry.CreateDefaultWithTransport("merchant@okaxis", "PINNACLE Cafe");
        Assert.Equal(5, registry.RegisteredProviderIds.Count);

        foreach (var pid in new[] { "MANUAL_DYNAMIC_UPI", "PINE_LABS", "RAZORPAY_POS", "PAYTM_POS", "STRIPE_TERMINAL" })
        {
            var driver = registry.Resolve(pid);
            var currency = pid == "STRIPE_TERMINAL" ? "USD" : "INR";
            var res = await driver.ProcessSaleAsync(new TerminalSaleRequest(Guid.NewGuid(), pid, 125_00, currency));
            Assert.True(res.Approved);
            Assert.False(string.IsNullOrWhiteSpace(res.GatewayReference));
            if (pid == "MANUAL_DYNAMIC_UPI")
            {
                Assert.StartsWith("upi://pay?", res.GatewayReference);
                Assert.Null(res.MaskedLast4);
            }
            else
            {
                Assert.Matches("^[0-9]{4}$", res.MaskedLast4!);
            }
        }

        // Unconfigured provider & invalid last-4 fail loudly
        Assert.Throws<InvalidOperationException>(() => registry.Resolve("UNKNOWN_GATEWAY"));
        Assert.Throws<InvalidOperationException>(() => PciDataGuard.SanitizeMaskedLast4("411111111111"));
    }

    [Fact]
    public async Task Webhooks_Reject_Forged_Expired_Replayed_And_Unmasked_Pan_Payloads_With_401_409()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var testDb = $"pinnacle_pay_{Guid.NewGuid():N}"[..28];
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
            var paySvc = new PaymentWebhookService(dbCsb.ConnectionString);
            await paySvc.ApplyPaymentMigrationsAsync(Path.Combine(AppContext.BaseDirectory, "Migrations"));

            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var terminalId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            var shiftId = await pos.OpenShiftAsync(outletId, terminalId, userId, 50_000);
            var gst5 = new TaxRuleGroup("GST_5", false, [new("CGST", "CGST", 250), new("SGST", "SGST", 250)]);
            var inv = await ledger.IssueClosedInvoiceAsync(new IssueInvoiceRequest(
                tenantId, outletId, Guid.NewGuid(), shiftId, userId, terminalId, "INV-P", "IN-GST-DPDP", "INR",
                [new TaxCalculationLineInput("Coffee", "996331", 1, 20_000, 0, false, gst5)]));

            var registry = PaymentTerminalRegistry.CreateDefaultWithTransport("merchant@okaxis", "PINNACLE");
            var txnId = await paySvc.InitiateTerminalIntentAsync(
                UuidV7.NewGuid(), outletId, inv.InvoiceId, "RAZORPAY_POS", inv.GrandTotalMinor, "INR", registry);

            var hmacSecret = RandomNumberGenerator.GetBytes(32);
            var now = DateTimeOffset.UtcNow;
            var payload = Encoding.UTF8.GetBytes("{\"event\":\"payment.captured\",\"last4\":\"4821\"}");
            var validSig = WebhookSignatureValidator.ComputeHmacSha256SignatureHeader(hmacSecret, now.ToUnixTimeSeconds(), payload);

            // 1. Valid HMAC webhook succeeds (200)
            var ok = await paySvc.ProcessHmacWebhookAsync(
                "RAZORPAY_POS", outletId, "evt_1001", hmacSecret, validSig, payload, txnId, "RZP-OK-1001", "4821", now);
            Assert.Equal(200, ok.HttpStatusCode);

            // 2. Replayed event_id rejected cleanly with 409 Conflict
            var replayEx = await Assert.ThrowsAsync<WebhookSecurityException>(() =>
                paySvc.ProcessHmacWebhookAsync(
                    "RAZORPAY_POS", outletId, "evt_1001", hmacSecret, validSig, payload, txnId, "RZP-OK-1001", "4821", now));
            Assert.Equal(409, replayEx.HttpStatusCode);

            // 3. Forged signature rejected with 401
            var forgedEx = await Assert.ThrowsAsync<WebhookSecurityException>(() =>
                paySvc.ProcessHmacWebhookAsync(
                    "RAZORPAY_POS", outletId, "evt_1002", RandomNumberGenerator.GetBytes(32), validSig, payload, txnId, "RZP-FORGED", "4821", now));
            Assert.Equal(401, forgedEx.HttpStatusCode);

            // 4. Expired timestamp (> 5 min old) rejected with 401
            var expiredTs = now.AddMinutes(-6).ToUnixTimeSeconds();
            var expiredSig = WebhookSignatureValidator.ComputeHmacSha256SignatureHeader(hmacSecret, expiredTs, payload);
            var expiredEx = await Assert.ThrowsAsync<WebhookSecurityException>(() =>
                paySvc.ProcessHmacWebhookAsync(
                    "RAZORPAY_POS", outletId, "evt_1003", hmacSecret, expiredSig, payload, txnId, "RZP-OLD", "4821", now));
            Assert.Equal(401, expiredEx.HttpStatusCode);

            // 5. Ed25519 signature verification & invalid Ed25519 check (401)
            var edKp = Ed25519LicenseAuthority.GenerateKeyPair();
            var edSig = WebhookSignatureValidator.SignEd25519WebhookPayload(edKp.PrivateKey32, now.ToUnixTimeSeconds(), payload);
            var edOk = await paySvc.ProcessEd25519WebhookAsync(
                "STRIPE_TERMINAL", outletId, "evt_ed_1", edKp.PublicKey32, now.ToUnixTimeSeconds(), edSig, payload, txnId, "pi_ok", "4242", now);
            Assert.Equal(200, edOk.HttpStatusCode);

            var badEd = await Assert.ThrowsAsync<WebhookSecurityException>(() =>
                paySvc.ProcessEd25519WebhookAsync(
                    "STRIPE_TERMINAL", outletId, "evt_ed_2", Ed25519LicenseAuthority.GenerateKeyPair().PublicKey32,
                    now.ToUnixTimeSeconds(), edSig, payload, txnId, "pi_bad", "4242", now));
            Assert.Equal(401, badEd.HttpStatusCode);

            // 6. Signed payload sneaking an unmasked Luhn PAN is rejected (400 PCI_VIOLATION_REJECTED)
            var syntheticPan = "4111" + "1111" + "1111" + "1111";
            var panPayload = Encoding.UTF8.GetBytes($"{{\"leak\":\"{syntheticPan}\"}}");
            var panSig = WebhookSignatureValidator.ComputeHmacSha256SignatureHeader(hmacSecret, now.ToUnixTimeSeconds(), panPayload);
            var pciEx = await Assert.ThrowsAsync<WebhookSecurityException>(() =>
                paySvc.ProcessHmacWebhookAsync(
                    "PINE_LABS", outletId, "evt_pci_1", hmacSecret, panSig, panPayload, txnId, "PL-1", "1111", now));
            Assert.Equal(400, pciEx.HttpStatusCode);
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
