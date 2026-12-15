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
using Pinnacle.Data.Backups;
using Pinnacle.Data.Migrations;
using Pinnacle.Security.Backups;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class BackupRestoreDrillTests
{
    [Fact]
    public void RecoveryKit_Onboarding_Verify_And_Shamir_Threshold_Work_Correctly()
    {
        var kit = RecoveryKitManager.Generate();
        Assert.Equal(24, kit.Phrase24Words.Count);

        var decoded = RecoveryKitManager.DecodeAndVerify24Words(kit.Phrase24Words);
        Assert.Equal(kit.MasterSecret32, decoded);

        // Wrong challenge word fails onboarding gate
        var badChallenge = new Dictionary<int, string>
        {
            [3] = kit.Phrase24Words[2],
            [9] = "invalid-word",
            [17] = kit.Phrase24Words[16]
        };
        Assert.False(RecoveryKitManager.VerifyOnboardingChallenge(kit.Phrase24Words, badChallenge));

        // Matching challenge words pass onboarding gate
        var goodChallenge = new Dictionary<int, string>
        {
            [3] = kit.Phrase24Words[2],
            [9] = kit.Phrase24Words[8],
            [17] = kit.Phrase24Words[16]
        };
        Assert.True(RecoveryKitManager.VerifyOnboardingChallenge(kit.Phrase24Words, goodChallenge));

        // Shamir (2, 3) split across co-owners: 1 share rejected, any 2 reconstruct exact 256-bit key
        var shares = ShamirSecretSharing.Split(kit.MasterSecret32, threshold: 2, totalShares: 3);
        Assert.Throws<CryptographicException>(() => ShamirSecretSharing.Reconstruct(new[] { shares[0] }));

        var reconstructed13 = ShamirSecretSharing.Reconstruct(new[] { shares[0], shares[2] });
        Assert.Equal(kit.MasterSecret32, reconstructed13);

        var reconstructed23 = ShamirSecretSharing.Reconstruct(new[] { shares[1], shares[2] });
        Assert.Equal(kit.MasterSecret32, reconstructed23);
    }

    [Fact]
    public async Task Step0_5_Backup_DropDb_Restore_Checksum_And_PreMigration_Rollback_Pass()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN");
        if (string.IsNullOrWhiteSpace(adminConn))
        {
            throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required for BackupRestoreDrillTests.");
        }

        var tenantId = Guid.NewGuid();
        var outletId = Guid.NewGuid();
        var kit = RecoveryKitManager.Generate();
        var wrongKit = RecoveryKitManager.Generate();

        var tempRoot = Path.Combine(Path.GetTempPath(), $"pinnacle-bkp-{Guid.NewGuid():N}");
        var mediaDir = Path.Combine(tempRoot, "media");
        var restoredMediaDir = Path.Combine(tempRoot, "restored-media");
        var sandboxMediaDir = Path.Combine(tempRoot, "sandbox-media");
        Directory.CreateDirectory(mediaDir);

        var sourceDbName = $"pinnacle_bkp_src_{Guid.NewGuid():N}"[..28];
        var baseCsb = new NpgsqlConnectionStringBuilder(adminConn);
        var maintenanceCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = "postgres" };
        var sourceCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = sourceDbName };

        await using (var mConn = new NpgsqlConnection(maintenanceCsb.ConnectionString))
        {
            await mConn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{sourceDbName}\";", mConn);
            await cmd.ExecuteNonQueryAsync();
        }

        try
        {
            // Seed sample outlet table & rows + sample food photo binary blobs
            await using (var sConn = new NpgsqlConnection(sourceCsb.ConnectionString))
            {
                await sConn.OpenAsync();
                await using var seed = new NpgsqlCommand(
                    @"CREATE TABLE public.outlet_ledger_probe (id INT PRIMARY KEY, label TEXT NOT NULL, amount_cents BIGINT NOT NULL);
                      INSERT INTO public.outlet_ledger_probe VALUES (1, 'Mashed Avocado Toast', 25000), (2, 'Filter Coffee', 9000);",
                    sConn);
                await seed.ExecuteNonQueryAsync();
            }

            var photoBytes = RandomNumberGenerator.GetBytes(2048);
            var expectedPhotoSha = Convert.ToHexString(SHA256.HashData(photoBytes));
            await File.WriteAllBytesAsync(Path.Combine(mediaDir, "dish_hero_1080.webp"), photoBytes);

            var backupFile = Path.Combine(tempRoot, "outlet-backup.pbkp");
            var manifest = await BackupRestoreDrillService.CreateEncryptedOutletBackupAsync(
                sourceCsb.ConnectionString,
                mediaDir,
                backupFile,
                tenantId,
                outletId,
                kit.MasterSecret32);

            Assert.Equal(2, manifest.Entries.Count);

            // 1. Pre-migration snapshot + atomic rollback on invalid migration SQL
            var snapshotFile = Path.Combine(tempRoot, "pre-migration-snap.pbkp");
            var badMigration = await SafeMigrationRunner.ApplyWithPreSnapshotAsync(
                sourceCsb.ConnectionString,
                mediaDir,
                snapshotFile,
                tenantId,
                outletId,
                kit.MasterSecret32,
                "CREATE TABLE public.partial_fail (id INT); SYNTAX ERROR INTENTIONAL;");

            Assert.False(badMigration.Succeeded);
            Assert.True(File.Exists(snapshotFile));

            // Confirm partial_fail table was rolled back atomically
            await using (var sConn = new NpgsqlConnection(sourceCsb.ConnectionString))
            {
                await sConn.OpenAsync();
                await using var checkCmd = new NpgsqlCommand("SELECT to_regclass('public.partial_fail') IS NULL;", sConn);
                Assert.True((bool)(await checkCmd.ExecuteScalarAsync())!);
            }

            // 2. Sandbox restore drill verifies 100% SHA-256 match
            var drillReport = await BackupRestoreDrillService.RunSandboxRestoreDrillAsync(
                backupFile,
                maintenanceCsb.ConnectionString,
                sandboxMediaDir,
                kit.MasterSecret32);
            Assert.True(drillReport.ChecksumVerified100Percent);
            Assert.Equal(2, drillReport.VerifiedArtifactCount);
            Assert.Equal(1, drillReport.RestoredMediaCount);
            Assert.Equal(1, drillReport.RestoredTableCount);

            // 3. Drop DB + delete media -> Wrong key fails cleanly -> Correct key restores 100%
            await using (var sConn = new NpgsqlConnection(sourceCsb.ConnectionString))
            {
                await sConn.OpenAsync();
                await using var dropCmd = new NpgsqlCommand("DROP SCHEMA public CASCADE; CREATE SCHEMA public;", sConn);
                await dropCmd.ExecuteNonQueryAsync();
            }
            Directory.Delete(mediaDir, recursive: true);

            await Assert.ThrowsAnyAsync<CryptographicException>(() =>
                BackupRestoreDrillService.RestoreFromEncryptedBackupAsync(
                    backupFile,
                    sourceCsb.ConnectionString,
                    restoredMediaDir,
                    wrongKit.MasterSecret32));

            var restoredReport = await BackupRestoreDrillService.RestoreFromEncryptedBackupAsync(
                backupFile,
                sourceCsb.ConnectionString,
                restoredMediaDir,
                kit.MasterSecret32,
                resetPublicSchema: true);

            Assert.True(restoredReport.ChecksumVerified100Percent);
            var restoredPhotoSha = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(restoredMediaDir, "dish_hero_1080.webp"))));
            Assert.Equal(expectedPhotoSha, restoredPhotoSha);

            await using (var verifyConn = new NpgsqlConnection(sourceCsb.ConnectionString))
            {
                await verifyConn.OpenAsync();
                await using var sumCmd = new NpgsqlCommand("SELECT SUM(amount_cents)::bigint FROM public.outlet_ledger_probe;", verifyConn);
                Assert.Equal(34000L, (long)(await sumCmd.ExecuteScalarAsync())!);
            }
        }
        finally
        {
            await using var cleanupConn = new NpgsqlConnection(maintenanceCsb.ConnectionString);
            await cleanupConn.OpenAsync();
            await using var termCmd = new NpgsqlCommand(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @db AND pid <> pg_backend_pid();",
                cleanupConn);
            termCmd.Parameters.AddWithValue("db", sourceDbName);
            await termCmd.ExecuteNonQueryAsync();
            await using var dropDb = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{sourceDbName}\";", cleanupConn);
            await dropDb.ExecuteNonQueryAsync();

            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
