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

using System.Text;
using Npgsql;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.SyncVault;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class SyncVaultConsentTests
{
    [Fact]
    public async Task Negative_ManagerCannotChangeSyncConsentWithoutOwnerGrant_And_PausedSyncBlocksPush()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");
        var appConn = Environment.GetEnvironmentVariable("PINNACLE_PG_APP_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_APP_CONN is required.");

        var localDb = $"pinnacle_syncl_{Guid.NewGuid():N}"[..26];
        var cloudDb = $"pinnacle_syncc_{Guid.NewGuid():N}"[..26];
        var maintCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = "postgres" };
        var localCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = localDb };
        var cloudCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = cloudDb };
        var cloudAppCsb = new NpgsqlConnectionStringBuilder(appConn) { Database = cloudDb };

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

            // Grant runtime RLS role table access to verify cross-tenant RLS isolation on synced tables
            await using (var ac = new NpgsqlConnection(cloudCsb.ConnectionString))
            {
                await ac.OpenAsync();
                await using var gCmd = new NpgsqlCommand(
                    "GRANT SELECT, INSERT, UPDATE, DELETE ON public.cloud_dr_encrypted_snapshots, public.cloud_zero_pii_financial_summaries, public.cloud_optin_crm_loyalty_records TO pinnacle_app_runtime;",
                    ac);
                await gCmd.ExecuteNonQueryAsync();
            }

            var tenantA = Guid.NewGuid();
            var tenantB = Guid.NewGuid();
            var outletA = Guid.NewGuid();
            var now = new DateTimeOffset(2026, 12, 15, 13, 0, 0, TimeSpan.Zero);

            var manager = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, Guid.NewGuid(), tenantA, StaffRole.Manager, new HashSet<Guid> { outletA }, new HashSet<string>());
            var owner = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, Guid.NewGuid(), tenantA, StaffRole.Owner, new HashSet<Guid> { outletA }, new HashSet<string>());

            var mgrDenied = await sync.UpdateConsentContractAsync(manager, outletA, DataBoundaryMode.ModeC_OptInAggregatedSync, false, now);
            Assert.False(mgrDenied.Succeeded);
            Assert.Equal(403, mgrDenied.HttpStatus);

            var okPaused = await sync.UpdateConsentContractAsync(owner, outletA, DataBoundaryMode.ModeC_OptInAggregatedSync, pauseSync: true, now);
            Assert.True(okPaused.Succeeded);

            var pausedPush = await sync.PushModeCZeroPiiSummaryAsync(tenantA, outletA, new DateOnly(2026, 12, 15), 100_000, 95_000, 5_000, 5, null, now);
            Assert.False(pausedPush.Synced);
            Assert.Equal(403, pausedPush.HttpStatus);

            await sync.UpdateConsentContractAsync(owner, outletA, DataBoundaryMode.ModeB_ZeroKnowledgeCloudDr, pauseSync: false, now);
            await sync.PushModeBEncryptedSnapshotAsync(tenantA, outletA, Encoding.UTF8.GetBytes("TENANT-A-SECRET"));

            // Tenant B using non-BYPASSRLS role sees 0 snapshots belonging to Tenant A
            await using var appConnLive = new NpgsqlConnection(cloudAppCsb.ConnectionString);
            await appConnLive.OpenAsync();
            await using var tx = await appConnLive.BeginTransactionAsync();
            await using (var setB = new NpgsqlCommand("SELECT set_config('app.current_tenant_id', @tid, true);", appConnLive, tx))
            {
                setB.Parameters.AddWithValue("tid", tenantB.ToString());
                await setB.ExecuteNonQueryAsync();
            }
            await using var cntCmd = new NpgsqlCommand("SELECT COUNT(*)::int FROM public.cloud_dr_encrypted_snapshots;", appConnLive, tx);
            Assert.Equal(0, (int)(await cntCmd.ExecuteScalarAsync())!);
            await tx.CommitAsync();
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
