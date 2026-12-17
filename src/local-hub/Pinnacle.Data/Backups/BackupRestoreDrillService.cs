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

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using Pinnacle.Security.Backups;

namespace Pinnacle.Data.Backups;

public sealed record RestoreDrillReport(
    bool ChecksumVerified100Percent,
    int VerifiedArtifactCount,
    int RestoredMediaCount,
    int RestoredTableCount);

/// <summary>
/// Creates encrypted PostgreSQL + media backups and performs full sandbox SHA-256 verified restore drills.
/// </summary>
public static class BackupRestoreDrillService
{
    private const string DbDumpArtifactPath = "database/outlet_dump.json";
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private sealed record ColumnDumpSpec(string Name, string SqlType, bool IsNullable);
    private sealed record TableDumpSpec(
        string TableName,
        IReadOnlyList<ColumnDumpSpec> Columns,
        IReadOnlyList<string> PrimaryKeyColumns,
        IReadOnlyList<Dictionary<string, string?>> Rows);
    private sealed record DatabaseDumpPayload(IReadOnlyList<TableDumpSpec> Tables, string CanonicalSha256Hex);

    public static async Task<BackupManifest> CreateEncryptedOutletBackupAsync(
        string pgConnectionString,
        string mediaDirectory,
        string outputPath,
        Guid tenantId,
        Guid outletId,
        byte[] recoverySecret32,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pgConnectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var dbDump = await ExportPublicSchemaAsync(pgConnectionString, ct);
        var dbBytes = JsonSerializer.SerializeToUtf8Bytes(dbDump, JsonOpts);

        var artifacts = new List<BackupArtifactInput>
        {
            new(DbDumpArtifactPath, dbBytes)
        };

        if (!string.IsNullOrWhiteSpace(mediaDirectory) && Directory.Exists(mediaDirectory))
        {
            var rootFull = Path.GetFullPath(mediaDirectory);
            var files = Directory.GetFiles(rootFull, "*", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);

            foreach (var file in files)
            {
                var rel = Path.GetRelativePath(rootFull, file).Replace('\\', '/');
                var bytes = await File.ReadAllBytesAsync(file, ct);
                artifacts.Add(new BackupArtifactInput($"media/{rel}", bytes));
            }
        }

        return EncryptedBackupArchive.CreateEncryptedBackup(
            outputPath,
            tenantId,
            outletId,
            artifacts,
            recoverySecret32);
    }

    public static async Task<RestoreDrillReport> RunSandboxRestoreDrillAsync(
        string backupPath,
        string maintenancePgConnectionString,
        string sandboxMediaDirectory,
        byte[] recoverySecret32,
        CancellationToken ct = default)
    {
        var sandboxDbName = $"pinnacle_drill_{Guid.NewGuid():N}"[..28];
        var maintCsb = new NpgsqlConnectionStringBuilder(maintenancePgConnectionString) { Database = "postgres" };
        var sandboxCsb = new NpgsqlConnectionStringBuilder(maintenancePgConnectionString) { Database = sandboxDbName };

        await using (var conn = new NpgsqlConnection(maintCsb.ConnectionString))
        {
            await conn.OpenAsync(ct);
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{sandboxDbName}\";", conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        try
        {
            return await RestoreFromEncryptedBackupAsync(
                backupPath,
                sandboxCsb.ConnectionString,
                sandboxMediaDirectory,
                recoverySecret32,
                resetPublicSchema: true,
                ct);
        }
        finally
        {
            await using var cleanup = new NpgsqlConnection(maintCsb.ConnectionString);
            await cleanup.OpenAsync(ct);
            await using (var term = new NpgsqlCommand(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @db AND pid <> pg_backend_pid();",
                cleanup))
            {
                term.Parameters.AddWithValue("db", sandboxDbName);
                await term.ExecuteNonQueryAsync(ct);
            }
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{sandboxDbName}\";", cleanup);
            await drop.ExecuteNonQueryAsync(ct);
        }
    }

    public static async Task<RestoreDrillReport> RestoreFromEncryptedBackupAsync(
        string backupPath,
        string targetPgConnectionString,
        string targetMediaDirectory,
        byte[] recoverySecret32,
        bool resetPublicSchema = false,
        CancellationToken ct = default)
    {
        var decrypted = EncryptedBackupArchive.DecryptAndVerifyBackup(backupPath, recoverySecret32);
        if (!decrypted.Artifacts.TryGetValue(DbDumpArtifactPath, out var dbBytes))
        {
            throw new CryptographicException("Encrypted backup archive is missing database dump artifact.");
        }

        var dbDump = JsonSerializer.Deserialize<DatabaseDumpPayload>(dbBytes, JsonOpts)
            ?? throw new CryptographicException("Database dump JSON payload is invalid.");

        var expectedDbSha = ComputeTablesSha256(dbDump.Tables);
        if (!string.Equals(expectedDbSha, dbDump.CanonicalSha256Hex, StringComparison.OrdinalIgnoreCase))
        {
            throw new CryptographicException("Database dump checksum verification failed.");
        }

        await RestorePublicSchemaAsync(targetPgConnectionString, dbDump.Tables, resetPublicSchema, ct);

        int mediaCount = 0;
        var targetMediaRoot = Path.GetFullPath(targetMediaDirectory);
        Directory.CreateDirectory(targetMediaRoot);

        foreach (var entry in decrypted.Manifest.Entries)
        {
            if (!entry.RelativePath.StartsWith("media/", StringComparison.Ordinal))
            {
                continue;
            }

            var relMedia = entry.RelativePath["media/".Length..];
            var destPath = Path.GetFullPath(Path.Combine(targetMediaRoot, relMedia));
            if (!destPath.StartsWith(targetMediaRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new CryptographicException($"Unsafe media path detected in backup archive: {entry.RelativePath}");
            }

            var destDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrWhiteSpace(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            var bytes = decrypted.Artifacts[entry.RelativePath];
            await File.WriteAllBytesAsync(destPath, bytes, ct);

            var diskSha = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(destPath, ct)));
            if (!string.Equals(diskSha, entry.Sha256Hex, StringComparison.OrdinalIgnoreCase))
            {
                throw new CryptographicException($"Restored media SHA-256 mismatch for {relMedia}.");
            }

            mediaCount++;
        }

        // Verify restored DB state matches dump SHA-256 100%
        var verifiedExport = await ExportPublicSchemaAsync(targetPgConnectionString, ct);
        var actualDbSha = ComputeTablesSha256(verifiedExport.Tables);
        bool matched = string.Equals(actualDbSha, dbDump.CanonicalSha256Hex, StringComparison.OrdinalIgnoreCase);
        if (!matched)
        {
            throw new CryptographicException("Post-restore database checksum verification failed.");
        }

        return new RestoreDrillReport(
            ChecksumVerified100Percent: true,
            VerifiedArtifactCount: decrypted.Manifest.Entries.Count,
            RestoredMediaCount: mediaCount,
            RestoredTableCount: dbDump.Tables.Count);
    }

    private static async Task<DatabaseDumpPayload> ExportPublicSchemaAsync(string pgConnectionString, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(pgConnectionString);
        await conn.OpenAsync(ct);

        var tableNames = new List<string>();
        await using (var tCmd = new NpgsqlCommand(
            @"SELECT table_name
              FROM information_schema.tables
              WHERE table_schema = 'public' AND table_type = 'BASE TABLE'
              ORDER BY table_name;",
            conn))
        await using (var r = await tCmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                tableNames.Add(r.GetString(0));
            }
        }

        var tables = new List<TableDumpSpec>(tableNames.Count);
        foreach (var tableName in tableNames)
        {
            var cols = new List<ColumnDumpSpec>();
            await using (var cCmd = new NpgsqlCommand(
                @"SELECT a.attname,
                         pg_catalog.format_type(a.atttypid, a.atttypmod) AS sql_type,
                         NOT a.attnotnull AS is_nullable
                  FROM pg_catalog.pg_attribute a
                  JOIN pg_catalog.pg_class c ON c.oid = a.attrelid
                  JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                  WHERE n.nspname = 'public'
                    AND c.relname = @tbl
                    AND a.attnum > 0
                    AND NOT a.attisdropped
                  ORDER BY a.attnum;",
                conn))
            {
                cCmd.Parameters.AddWithValue("tbl", tableName);
                await using var cr = await cCmd.ExecuteReaderAsync(ct);
                while (await cr.ReadAsync(ct))
                {
                    cols.Add(new ColumnDumpSpec(cr.GetString(0), cr.GetString(1), cr.GetBoolean(2)));
                }
            }

            var pkCols = new List<string>();
            await using (var pkCmd = new NpgsqlCommand(
                @"SELECT kcu.column_name
                  FROM information_schema.table_constraints tc
                  JOIN information_schema.key_column_usage kcu
                    ON tc.constraint_name = kcu.constraint_name
                   AND tc.table_schema = kcu.table_schema
                  WHERE tc.constraint_type = 'PRIMARY KEY'
                    AND tc.table_schema = 'public'
                    AND tc.table_name = @tbl
                  ORDER BY kcu.ordinal_position;",
                conn))
            {
                pkCmd.Parameters.AddWithValue("tbl", tableName);
                await using var pr = await pkCmd.ExecuteReaderAsync(ct);
                while (await pr.ReadAsync(ct))
                {
                    pkCols.Add(pr.GetString(0));
                }
            }

            var quotedCols = string.Join(", ", cols.Select(c => $"{QuoteIdent(c.Name)}::text"));
            var orderClause = pkCols.Count > 0
                ? " ORDER BY " + string.Join(", ", pkCols.Select(QuoteIdent))
                : string.Empty;

            var rows = new List<Dictionary<string, string?>>();
            if (cols.Count > 0)
            {
                await using var rowCmd = new NpgsqlCommand(
                    $"SELECT {quotedCols} FROM public.{QuoteIdent(tableName)}{orderClause};",
                    conn);
                await using var rr = await rowCmd.ExecuteReaderAsync(ct);
                while (await rr.ReadAsync(ct))
                {
                    var row = new Dictionary<string, string?>(cols.Count, StringComparer.Ordinal);
                    for (int i = 0; i < cols.Count; i++)
                    {
                        row[cols[i].Name] = rr.IsDBNull(i) ? null : rr.GetString(i);
                    }
                    rows.Add(row);
                }
            }

            tables.Add(new TableDumpSpec(tableName, cols, pkCols, rows));
        }

        return new DatabaseDumpPayload(tables, ComputeTablesSha256(tables));
    }

    private static async Task RestorePublicSchemaAsync(
        string targetPgConnectionString,
        IReadOnlyList<TableDumpSpec> tables,
        bool resetPublicSchema,
        CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(targetPgConnectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        if (resetPublicSchema)
        {
            await using var resetCmd = new NpgsqlCommand("DROP SCHEMA IF EXISTS public CASCADE; CREATE SCHEMA public;", conn, tx);
            await resetCmd.ExecuteNonQueryAsync(ct);
        }

        foreach (var table in tables)
        {
            var colDefs = table.Columns
                .Select(c => $"{QuoteIdent(c.Name)} {c.SqlType}{(c.IsNullable ? string.Empty : " NOT NULL")}")
                .ToList();
            if (table.PrimaryKeyColumns.Count > 0)
            {
                colDefs.Add($"PRIMARY KEY ({string.Join(", ", table.PrimaryKeyColumns.Select(QuoteIdent))})");
            }

            var createSql = $"CREATE TABLE IF NOT EXISTS public.{QuoteIdent(table.TableName)} ({string.Join(", ", colDefs)});";
            await using (var createCmd = new NpgsqlCommand(createSql, conn, tx))
            {
                await createCmd.ExecuteNonQueryAsync(ct);
            }

            if (table.Rows.Count == 0 || table.Columns.Count == 0)
            {
                continue;
            }

            var colList = string.Join(", ", table.Columns.Select(c => QuoteIdent(c.Name)));
            var valueExprs = new List<string>(table.Columns.Count);
            for (int i = 0; i < table.Columns.Count; i++)
            {
                valueExprs.Add($"@p{i}::{table.Columns[i].SqlType}");
            }

            var insertSql = $"INSERT INTO public.{QuoteIdent(table.TableName)} ({colList}) VALUES ({string.Join(", ", valueExprs)});";
            foreach (var row in table.Rows)
            {
                await using var insCmd = new NpgsqlCommand(insertSql, conn, tx);
                for (int i = 0; i < table.Columns.Count; i++)
                {
                    var val = row.TryGetValue(table.Columns[i].Name, out var s) ? s : null;
                    insCmd.Parameters.AddWithValue($"p{i}", (object?)val ?? DBNull.Value);
                }
                await insCmd.ExecuteNonQueryAsync(ct);
            }
        }

        await tx.CommitAsync(ct);
    }

    private static string ComputeTablesSha256(IReadOnlyList<TableDumpSpec> tables)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(tables, JsonOpts);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static string QuoteIdent(string ident) =>
        "\"" + ident.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
