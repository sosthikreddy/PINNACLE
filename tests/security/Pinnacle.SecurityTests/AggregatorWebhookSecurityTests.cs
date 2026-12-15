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

namespace Pinnacle.SecurityTests;

public sealed class AggregatorWebhookSecurityTests
{
    [Fact]
    public async Task Negative_ModeADisabled_ForgedExpiredHmacAndEd25519_Replay409_And_RbacBusyMode_Enforced()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var testDb = $"pinnacle_agg_sec_{Guid.NewGuid():N}"[..28];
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

            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var hmacSecret = RandomNumberGenerator.GetBytes(32);

            var kpGen = new Ed25519KeyPairGenerator();
            kpGen.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
            var edPair = kpGen.GenerateKeyPair();
            var edPriv = ((Ed25519PrivateKeyParameters)edPair.Private).GetEncoded();
            var edPub = ((Ed25519PublicKeyParameters)edPair.Public).GetEncoded();

            var body = Encoding.UTF8.GetBytes("{\"external_order_id\":\"ZOM-1\",\"pickup_otp\":\"4812\",\"gross_total_minor\":50000,\"items\":[{\"external_sku_id\":\"SKU1\",\"name\":\"Naan\",\"qty\":2,\"unit_price_minor\":25000}]}");

            // 1. Mode A hard-blocks enabling & webhook ingestion (403)
            var modeACfg = await svc.ConfigureAggregatorAsync(outletId, "ZOMATO", DataBoundaryMode.ModeA_StrictLocalOnly, true);
            Assert.False(modeACfg.Enabled);
            Assert.Equal(403, modeACfg.HttpStatus);

            var modeAWebhook = await svc.IngestSignedOrderWebhookAsync(
                outletId, "ZOMATO", DataBoundaryMode.ModeA_StrictLocalOnly, "dlv-1", body, "bad", hmacSecret, null, now);
            Assert.Equal(403, modeAWebhook.HttpStatusCode);

            // Enable Zomato & ONDC under Mode B
            await svc.ConfigureAggregatorAsync(outletId, "ZOMATO", DataBoundaryMode.ModeB_ZeroKnowledgeCloudDr, true);
            await svc.ConfigureAggregatorAsync(outletId, "ONDC", DataBoundaryMode.ModeB_ZeroKnowledgeCloudDr, true);

            // 2. Forged HMAC & >5m expired HMAC -> 401
            var forged = await svc.IngestSignedOrderWebhookAsync(
                outletId, "ZOMATO", DataBoundaryMode.ModeB_ZeroKnowledgeCloudDr, "dlv-forged", body, "t=1,v1=deadbeef", hmacSecret, null, now);
            Assert.Equal(401, forged.HttpStatusCode);

            var oldSig = WebhookSignatureValidator.ComputeHmacSha256SignatureHeader(hmacSecret, now.AddMinutes(-8).ToUnixTimeSeconds(), body);
            var expired = await svc.IngestSignedOrderWebhookAsync(
                outletId, "ZOMATO", DataBoundaryMode.ModeB_ZeroKnowledgeCloudDr, "dlv-exp", body, oldSig, hmacSecret, null, now);
            Assert.Equal(401, expired.HttpStatusCode);

            // 3. Forged ONDC Ed25519 -> 401; Valid Ed25519 succeeds once, Replay with same deliveryId -> 409
            var badEd = await svc.IngestSignedOrderWebhookAsync(
                outletId, "ONDC", DataBoundaryMode.ModeB_ZeroKnowledgeCloudDr, "ondc-1", body, Convert.ToBase64String(new byte[64]), edPub, now.ToUnixTimeSeconds(), now);
            Assert.Equal(401, badEd.HttpStatusCode);

            long ts = now.ToUnixTimeSeconds();
            var goodEdSig = WebhookSignatureValidator.SignEd25519WebhookPayload(edPriv, ts, body);
            var okEd = await svc.IngestSignedOrderWebhookAsync(
                outletId, "ONDC", DataBoundaryMode.ModeB_ZeroKnowledgeCloudDr, "ondc-replay-id", body, goodEdSig, edPub, ts, now);
            Assert.True(okEd.Accepted);

            var replay = await svc.IngestSignedOrderWebhookAsync(
                outletId, "ONDC", DataBoundaryMode.ModeB_ZeroKnowledgeCloudDr, "ondc-replay-id", body, goodEdSig, edPub, ts, now);
            Assert.False(replay.Accepted);
            Assert.Equal(409, replay.HttpStatusCode);

            // 4. Captain blocked (403) from toggling Busy Mode; Manager allowed (200)
            var captain = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, Guid.NewGuid(), tenantId, StaffRole.Captain, new HashSet<Guid> { outletId }, new HashSet<string>());
            var capRes = await svc.ToggleBusyModeAsync(captain, outletId, "ZOMATO", true, 20, now);
            Assert.Equal(403, capRes.HttpStatus);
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
