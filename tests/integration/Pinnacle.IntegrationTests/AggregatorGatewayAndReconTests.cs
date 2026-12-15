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
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;
using Pinnacle.Data.Aggregators;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.Security.Webhooks;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class AggregatorGatewayAndReconTests
{
    [Fact]
    public async Task Step5_1_All5Adapters_QuarantineUnmappedSku_TwoWay86_OtpPickup_And_PayoutDiscrepancyRecon_Pass()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var testDb = $"pinnacle_agg_int_{Guid.NewGuid():N}"[..28];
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
            var svc = new AggregatorGatewayService(dbCsb.ConnectionString);
            await svc.ApplyAggregatorMigrationsAsync(Path.Combine(AppContext.BaseDirectory, "Migrations"));

            Assert.Equal(5, svc.RegisteredAdapters.Count);
            foreach (var required in new[] { "ZOMATO", "SWIGGY", "ONDC", "UBER_EATS", "DOORDASH" })
            {
                Assert.Contains(required, svc.RegisteredAdapters);
            }

            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var itemId = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var hmacKey = RandomNumberGenerator.GetBytes(32);

            var kpGen = new Ed25519KeyPairGenerator();
            kpGen.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
            var edPair = kpGen.GenerateKeyPair();
            var edPriv = ((Ed25519PrivateKeyParameters)edPair.Private).GetEncoded();
            var edPub = ((Ed25519PublicKeyParameters)edPair.Public).GetEncoded();

            // Enable Zomato (20% commission = 2000 bps), Swiggy, ONDC, UberEats, DoorDash
            foreach (var aid in svc.RegisteredAdapters)
            {
                var cfg = await svc.ConfigureAggregatorAsync(outletId, aid, DataBoundaryMode.ModeC_OptInAggregatedSync, true, commissionRateBps: 2000);
                Assert.True(cfg.Enabled);
            }
            await svc.MapExternalSkuAsync(outletId, "ZOMATO", "Z-SKU-BIRYANI", itemId);

            // 1. Mapped order across Zomato succeeds cleanly -> expected payout 50,000 - 20% = 40,000 minor units
            var zBody = Encoding.UTF8.GetBytes("{\"external_order_id\":\"Z-9001\",\"pickup_otp\":\"8844\",\"gross_total_minor\":50000,\"items\":[{\"external_sku_id\":\"Z-SKU-BIRYANI\",\"name\":\"Biryani\",\"qty\":1,\"unit_price_minor\":50000}]}");
            var zSig = WebhookSignatureValidator.ComputeHmacSha256SignatureHeader(hmacKey, now.ToUnixTimeSeconds(), zBody);
            var zIngest = await svc.IngestSignedOrderWebhookAsync(
                outletId, "ZOMATO", DataBoundaryMode.ModeC_OptInAggregatedSync, "d-z1", zBody, zSig, hmacKey, null, now);
            Assert.True(zIngest.Accepted);
            Assert.Equal("ACCEPTED_INTO_POS", zIngest.StatusCode);

            // 2. Unmapped paid Swiggy SKU goes safely to NEEDS_SKU_MAPPING quarantine (never dropped!), then resolves
            var sBody = Encoding.UTF8.GetBytes("{\"external_order_id\":\"SW-777\",\"pickup_otp\":\"1234\",\"gross_total_minor\":30000,\"items\":[{\"external_sku_id\":\"NEW-COMBO-UNMAPPED\",\"name\":\"Combo\",\"qty\":1,\"unit_price_minor\":30000}]}");
            var sSig = WebhookSignatureValidator.ComputeHmacSha256SignatureHeader(hmacKey, now.ToUnixTimeSeconds(), sBody);
            var sIngest = await svc.IngestSignedOrderWebhookAsync(
                outletId, "SWIGGY", DataBoundaryMode.ModeC_OptInAggregatedSync, "d-s1", sBody, sSig, hmacKey, null, now);
            Assert.True(sIngest.Accepted);
            Assert.True(sIngest.IsQuarantinedForSkuMapping);
            Assert.Equal("NEEDS_SKU_MAPPING", sIngest.StatusCode);
            Assert.Contains("NEW-COMBO-UNMAPPED", sIngest.UnmappedSkus);

            await svc.MapExternalSkuAsync(outletId, "SWIGGY", "NEW-COMBO-UNMAPPED", itemId);
            Assert.True(await svc.ResolveQuarantinedOrderAsync(sIngest.AggOrderId!.Value));

            // 3. Test ONDC Ed25519 + UberEats + DoorDash ingestion
            var ondcBody = Encoding.UTF8.GetBytes("{\"external_order_id\":\"ONDC-500\",\"pickup_otp\":\"5511\",\"gross_total_minor\":25000,\"items\":[{\"external_sku_id\":\"SKU-X\",\"name\":\"Dosa\",\"qty\":1,\"unit_price_minor\":25000}]}");
            var ondcTs = now.ToUnixTimeSeconds();
            var ondcSig = WebhookSignatureValidator.SignEd25519WebhookPayload(edPriv, ondcTs, ondcBody);
            Assert.True((await svc.IngestSignedOrderWebhookAsync(outletId, "ONDC", DataBoundaryMode.ModeC_OptInAggregatedSync, "d-ondc", ondcBody, ondcSig, edPub, ondcTs, now)).Accepted);

            var ueBody = Encoding.UTF8.GetBytes("{\"external_order_id\":\"UE-101\",\"pickup_otp\":\"2233\",\"gross_total_minor\":40000,\"items\":[{\"external_sku_id\":\"SKU-U\",\"name\":\"Burger\",\"qty\":1,\"unit_price_minor\":40000}]}");
            var ueSig = WebhookSignatureValidator.ComputeHmacSha256SignatureHeader(hmacKey, now.ToUnixTimeSeconds(), ueBody);
            Assert.True((await svc.IngestSignedOrderWebhookAsync(outletId, "UBER_EATS", DataBoundaryMode.ModeC_OptInAggregatedSync, "d-ue", ueBody, ueSig, hmacKey, null, now)).Accepted);

            var ddBody = Encoding.UTF8.GetBytes("{\"external_order_id\":\"DD-202\",\"pickup_otp\":\"7799\",\"gross_total_minor\":35000,\"items\":[{\"external_sku_id\":\"SKU-D\",\"name\":\"Taco\",\"qty\":1,\"unit_price_minor\":35000}]}");
            var ddSig = WebhookSignatureValidator.ComputeHmacSha256SignatureHeader(hmacKey, now.ToUnixTimeSeconds(), ddBody);
            Assert.True((await svc.IngestSignedOrderWebhookAsync(outletId, "DOORDASH", DataBoundaryMode.ModeC_OptInAggregatedSync, "d-dd", ddBody, ddSig, hmacKey, null, now)).Accepted);

            // 4. Rider Pickup OTP check & Two-way 86 + Busy Mode broadcast across all 5 adapters
            Assert.True(await svc.VerifyRiderPickupOtpAsync(outletId, "Z-9001", "8844"));
            Assert.False(await svc.VerifyRiderPickupOtpAsync(outletId, "Z-9001", "9999"));

            int syncedCount = await svc.PushTwoWay86StatusAsync(outletId, itemId.ToString(), isAvailable: false, now);
            Assert.Equal(5, syncedCount);

            var manager = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, Guid.NewGuid(), tenantId, StaffRole.Manager, new HashSet<Guid> { outletId }, new HashSet<string>());
            Assert.True((await svc.ToggleBusyModeAsync(manager, outletId, "ZOMATO", true, 30, now)).Allowed);

            // 5. Settlement CSV Reconciliation catches exact 5,000 minor-unit underpayment discrepancy on Z-9001!
            var csv = "external_order_id,gross_minor,fee_minor,net_payout_minor\nZ-9001,50000,15000,35000\n";
            var recon = await svc.ReconcileSettlementCsvAsync(outletId, "ZOMATO", csv);
            Assert.Single(recon);
            Assert.Equal(40000, recon[0].ExpectedNetMinor);
            Assert.Equal(35000, recon[0].ReportedPayoutMinor);
            Assert.Equal(-5000, recon[0].DiscrepancyMinor);
            Assert.Equal("UNDERPAID_DISCREPANCY", recon[0].Status);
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
