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
using Pinnacle.Domain.Analytics;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;
using Pinnacle.SyncVault;
using Pinnacle.Ui.ViewModels;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class OptInSyncAndPurgeTests
{
    [Fact]
    public async Task Step4_3_ModeABlock_ModeBZeroKnowledge_ModeCZeroPiiFreshness_And_CryptographicPurge_Pass()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var localDb = $"pinnacle_lhub_{Guid.NewGuid():N}"[..26];
        var cloudDb = $"pinnacle_cvault_{Guid.NewGuid():N}"[..26];
        var maintCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = "postgres" };
        var localCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = localDb };
        var cloudCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = cloudDb };

        await using (var mConn = new NpgsqlConnection(maintCsb.ConnectionString))
        {
            await mConn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{localDb}\"; CREATE DATABASE \"{cloudDb}\";", mConn);
            await cmd.ExecuteNonQueryAsync();
        }

        try
        {
            var migDir = Path.Combine(AppContext.BaseDirectory, "Migrations");
            var sync = new ZeroKnowledgeSyncVaultService(localCsb.ConnectionString, cloudCsb.ConnectionString);
            await sync.ApplySyncMigrationsAsync(migDir, migDir);

            var tenantId = Guid.NewGuid();
            var outlet1 = Guid.NewGuid();
            var outlet2 = Guid.NewGuid();
            var ownerId = Guid.NewGuid();
            var owner = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, ownerId, tenantId, StaffRole.Owner, new HashSet<Guid> { outlet1, outlet2 }, new HashSet<string>());
            var now = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

            // 1. Default Mode A strictly blocks outbound sync
            var blockedModeA = await sync.PushModeBEncryptedSnapshotAsync(tenantId, outlet1, Encoding.UTF8.GetBytes("{\"sales\":1000}"));
            Assert.False(blockedModeA.Synced);
            Assert.Equal(403, blockedModeA.HttpStatus);

            // 2. Opt in to Mode B Zero-Knowledge Encrypted DR & verify AES-GCM ciphertext storage + decrypt
            var modeB = await sync.UpdateConsentContractAsync(owner, outlet1, DataBoundaryMode.ModeB_ZeroKnowledgeCloudDr, false, now);
            Assert.True(modeB.Succeeded);
            var payloadBytes = Encoding.UTF8.GetBytes("BACKUP-SNAPSHOT-OUTLET-1");
            var pushB = await sync.PushModeBEncryptedSnapshotAsync(tenantId, outlet1, payloadBytes);
            Assert.True(pushB.Synced);
            Assert.NotNull(pushB.DekKeyId);

            string capturedDek = pushB.DekKeyId!;
            string capNonce, capCipher, capTag;
            await using (var cc = new NpgsqlConnection(cloudCsb.ConnectionString))
            {
                await cc.OpenAsync();
                await using var tx = await cc.BeginTransactionAsync();
                await using var setCmd = new NpgsqlCommand("SELECT set_config('app.current_tenant_id', @t, true);", cc, tx);
                setCmd.Parameters.AddWithValue("t", tenantId.ToString());
                await setCmd.ExecuteNonQueryAsync();
                await using (var rCmd = new NpgsqlCommand("SELECT nonce_b64, ciphertext_b64, tag_b64 FROM public.cloud_dr_encrypted_snapshots WHERE snapshot_id = @id;", cc, tx))
                {
                    rCmd.Parameters.AddWithValue("id", pushB.RecordId!.Value);
                    await using var r = await rCmd.ExecuteReaderAsync();
                    Assert.True(await r.ReadAsync());
                    capNonce = r.GetString(0);
                    capCipher = r.GetString(1);
                    capTag = r.GetString(2);
                    Assert.DoesNotContain("BACKUP-SNAPSHOT", capCipher);
                }
                await tx.CommitAsync();
            }
            Assert.Equal(payloadBytes, sync.DecryptModeBSnapshot(capturedDek, capNonce, capCipher, capTag));

            // 3. Opt in to Mode C Zero-PII summaries; block raw contact PII; test PARTIAL_SYNC stale outlet banner
            await sync.UpdateConsentContractAsync(owner, outlet1, DataBoundaryMode.ModeC_OptInAggregatedSync, false, now);
            await sync.UpdateConsentContractAsync(owner, outlet2, DataBoundaryMode.ModeC_OptInAggregatedSync, false, now);
            var piiLeak = await sync.PushModeCZeroPiiSummaryAsync(tenantId, outlet1, new DateOnly(2026, 12, 15), 500_000, 476_190, 23_810, 25, "Customer +919876543210", now);
            Assert.False(piiLeak.Synced);
            Assert.Equal(400, piiLeak.HttpStatus);

            var cleanC1 = await sync.PushModeCZeroPiiSummaryAsync(tenantId, outlet1, new DateOnly(2026, 12, 15), 500_000, 476_190, 23_810, 25, "Zero-PII daily close", now);
            var cleanC2Stale = await sync.PushModeCZeroPiiSummaryAsync(tenantId, outlet2, new DateOnly(2026, 12, 15), 300_000, 285_714, 14_286, 15, "Stale outlet close", now.AddHours(-3));
            Assert.True(cleanC1.Synced);
            Assert.True(cleanC2Stale.Synced);

            var pulse = await sync.QuerySyncedMultiOutletPulseAsync(tenantId, new DateOnly(2026, 12, 15), now, TimeSpan.FromMinutes(30));
            Assert.Equal(ReportDataSource.PARTIAL_SYNC, pulse.DataSource);
            Assert.Equal(800_000, pulse.AggregatedGrossMinor);
            Assert.Contains(pulse.OutletFreshness, f => f.OutletId == outlet2 && f.IsStale);

            var vm = new SyncConsentAndFreshnessViewModel();
            vm.ApplySyncState(DataBoundaryMode.ModeC_OptInAggregatedSync, false, pulse.DataSource, pulse.OutletFreshness);
            Assert.Contains("PARTIAL_SYNC", vm.FreshnessBanner);

            // Mode D blocked under Mode C consent -> 403
            var blockedD = await sync.PushModeDCrmRecordAsync(tenantId, outlet1, Guid.NewGuid(), 150, "+91****3210");
            Assert.False(blockedD.Synced);
            Assert.Equal(403, blockedD.HttpStatus);

            // 4. Cryptographic Cloud Purge: deletes ALL cloud rows, shreds DEK, issues ErasureCertificate, reverts to Mode A
            var cert = await sync.CryptographicCloudPurgeAsync(owner, outlet1, now.AddMinutes(5));
            Assert.True(cert.DekShredded);
            Assert.True(cert.CloudRowsDeleted >= 2);
            Assert.False(string.IsNullOrWhiteSpace(cert.SignatureHex));

            // Old captured ciphertext is permanently undecryptable after DEK shredding!
            Assert.Throws<CryptographicException>(() => sync.DecryptModeBSnapshot(capturedDek, capNonce, capCipher, capTag));

            // Subsequent push under Mode A blocked cleanly, while Local Hub POS invoicing stays 100% operational!
            var postPurgeBlocked = await sync.PushModeBEncryptedSnapshotAsync(tenantId, outlet1, payloadBytes);
            Assert.False(postPurgeBlocked.Synced);
            Assert.Equal(403, postPurgeBlocked.HttpStatus);

            var gst5 = new TaxRuleGroup("GST_5", false, [new("CGST", "CGST", 250), new("SGST", "SGST", 250)]);
            var localLedger = new InvoiceLedgerService(localCsb.ConnectionString);
            var offlineInvoice = await localLedger.IssueClosedInvoiceAsync(new IssueInvoiceRequest(
                tenantId, outlet1, Guid.NewGuid(), Guid.NewGuid(), ownerId, Guid.NewGuid(),
                "INV", "IN-GST-DPDP", "INR", [new("Local Offline Dosa", "996331", 1, 15_000, 0, false, gst5)]));
            Assert.Equal(1L, offlineInvoice.SequenceNo);
        }
        finally
        {
            await using var mConn = new NpgsqlConnection(maintCsb.ConnectionString);
            await mConn.OpenAsync();
            foreach (var db in new[] { localDb, cloudDb })
            {
                await using var term = new NpgsqlCommand($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{db}';", mConn);
                await term.ExecuteNonQueryAsync();
                await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{db}\";", mConn);
                await drop.ExecuteNonQueryAsync();
            }
        }
    }
}
