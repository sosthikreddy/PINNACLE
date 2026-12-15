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

using Npgsql;
using Pinnacle.Data.Backups;
using Pinnacle.Security.Backups;

namespace Pinnacle.Data.Migrations;

public sealed record SafeMigrationResult(
    bool Succeeded,
    string PreMigrationSnapshotPath,
    BackupManifest VerifiedSnapshotManifest,
    string? ErrorMessage);

/// <summary>
/// Takes and verifies an encrypted pre-migration snapshot before executing any schema migration transactionally with atomic rollback.
/// </summary>
public static class SafeMigrationRunner
{
    public static async Task<SafeMigrationResult> ApplyWithPreSnapshotAsync(
        string pgConnectionString,
        string mediaDirectory,
        string snapshotOutputPath,
        Guid tenantId,
        Guid outletId,
        byte[] recoverySecret32,
        string migrationSql,
        CancellationToken ct = default)
    {
        var manifest = await BackupRestoreDrillService.CreateEncryptedOutletBackupAsync(
            pgConnectionString,
            mediaDirectory,
            snapshotOutputPath,
            tenantId,
            outletId,
            recoverySecret32,
            ct);

        // Verify the snapshot decrypts cleanly and matches SHA-256 before modifying schema
        EncryptedBackupArchive.DecryptAndVerifyBackup(snapshotOutputPath, recoverySecret32);

        await using var conn = new NpgsqlConnection(pgConnectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await using var cmd = new NpgsqlCommand(migrationSql, conn, tx);
            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            return new SafeMigrationResult(true, snapshotOutputPath, manifest, null);
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync(ct);
            return new SafeMigrationResult(false, snapshotOutputPath, manifest, ex.Message);
        }
    }
}
