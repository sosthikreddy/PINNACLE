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

namespace Pinnacle.Data.Migrations;

/// <summary>
/// Deterministically applies all local-hub SQL migrations (001 through 017+) in filename order.
/// </summary>
public static class OutletSchemaBootstrapper
{
    public static async Task ApplyAllOutletMigrationsAsync(
        string connectionString,
        string? migrationsDirectory = null,
        CancellationToken ct = default)
    {
        var dir = string.IsNullOrWhiteSpace(migrationsDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "Migrations")
            : migrationsDirectory;

        if (!Directory.Exists(dir))
        {
            throw new DirectoryNotFoundException($"Outlet migrations directory not found: '{dir}'.");
        }

        var sqlFiles = Directory
            .GetFiles(dir, "*.sql", SearchOption.TopDirectoryOnly)
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)
            .ToArray();

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);

        await using (var init = new NpgsqlCommand(
            @"CREATE TABLE IF NOT EXISTS public.schema_migrations (
                migration_name TEXT PRIMARY KEY,
                applied_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
              );",
            conn))
        {
            await init.ExecuteNonQueryAsync(ct);
        }

        foreach (var filePath in sqlFiles)
        {
            var fileName = Path.GetFileName(filePath);
            await using (var chk = new NpgsqlCommand(
                "SELECT 1 FROM public.schema_migrations WHERE migration_name = @n;",
                conn))
            {
                chk.Parameters.AddWithValue("n", fileName);
                if (await chk.ExecuteScalarAsync(ct) is not null)
                {
                    continue;
                }
            }

            var sql = await File.ReadAllTextAsync(filePath, ct);
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync(ct);

            await using var rec = new NpgsqlCommand(
                "INSERT INTO public.schema_migrations (migration_name) VALUES (@n) ON CONFLICT DO NOTHING;",
                conn);
            rec.Parameters.AddWithValue("n", fileName);
            await rec.ExecuteNonQueryAsync(ct);
        }
    }
}
