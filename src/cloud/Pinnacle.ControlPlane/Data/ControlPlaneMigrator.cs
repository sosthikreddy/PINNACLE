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

namespace Pinnacle.ControlPlane.Data;

public sealed class ControlPlaneMigrator
{
    private readonly string _adminConnectionString;

    public ControlPlaneMigrator(string adminConnectionString)
    {
        if (string.IsNullOrWhiteSpace(adminConnectionString))
        {
            throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required for Control Plane migrations.");
        }

        _adminConnectionString = adminConnectionString;
    }

    public async Task ApplyMigrationsAsync(string migrationsDir, CancellationToken ct = default)
    {
        if (!Directory.Exists(migrationsDir))
        {
            throw new DirectoryNotFoundException($"Migrations directory not found: {migrationsDir}");
        }

        var files = Directory.GetFiles(migrationsDir, "*.sql").OrderBy(f => f, StringComparer.Ordinal).ToArray();
        await using var conn = new NpgsqlConnection(_adminConnectionString);
        await conn.OpenAsync(ct);

        await using (var lockCmd = new NpgsqlCommand("SELECT pg_advisory_lock(6290001);", conn))
        {
            await lockCmd.ExecuteNonQueryAsync(ct);
        }

        try
        {
            await using (var ensureCmd = new NpgsqlCommand(
                "CREATE TABLE IF NOT EXISTS public.schema_migrations (migration_id TEXT PRIMARY KEY, applied_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW());",
                conn))
            {
                await ensureCmd.ExecuteNonQueryAsync(ct);
            }

            foreach (var file in files)
            {
                var id = Path.GetFileName(file);
                await using var checkCmd = new NpgsqlCommand("SELECT 1 FROM public.schema_migrations WHERE migration_id = @id", conn);
                checkCmd.Parameters.AddWithValue("id", id);
                var alreadyApplied = await checkCmd.ExecuteScalarAsync(ct) is not null;
                if (alreadyApplied)
                {
                    continue;
                }

                var sql = await File.ReadAllTextAsync(file, ct);
                await using var tx = await conn.BeginTransactionAsync(ct);
                await using (var applyCmd = new NpgsqlCommand(sql, conn, tx))
                {
                    await applyCmd.ExecuteNonQueryAsync(ct);
                }

                await using (var recordCmd = new NpgsqlCommand(
                    "INSERT INTO public.schema_migrations (migration_id) VALUES (@id) ON CONFLICT DO NOTHING;",
                    conn,
                    tx))
                {
                    recordCmd.Parameters.AddWithValue("id", id);
                    await recordCmd.ExecuteNonQueryAsync(ct);
                }

                await tx.CommitAsync(ct);
            }
        }
        finally
        {
            await using var unlockCmd = new NpgsqlCommand("SELECT pg_advisory_unlock(6290001);", conn);
            await unlockCmd.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
