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

using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Pinnacle.LocalQrHost;

public static class OutletPostgresProvisioner
{
    public const string DefaultOutletDatabaseName = "pinnacle_outlet";

    private static string? GetAnyConfigOrEnv(IConfiguration cfg, string key)
    {
        var direct = cfg[key];
        if (!string.IsNullOrWhiteSpace(direct)) return direct.Trim();

        foreach (var target in new[]
        {
            EnvironmentVariableTarget.Process,
            EnvironmentVariableTarget.User,
            EnvironmentVariableTarget.Machine
        })
        {
            try
            {
                var v = Environment.GetEnvironmentVariable(key, target);
                if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
            }
            catch
            {
                // Ignore restricted machine env lookup
            }
        }

        return null;
    }

    public static (string? ConnectionString, string? DiagnosticError) ResolveAndEnsureOutletDatabase(IConfiguration cfg)
    {
        if (string.Equals(GetAnyConfigOrEnv(cfg, "PINNACLE_DISABLE_AUTO_OUTLET_PG"), "true", StringComparison.OrdinalIgnoreCase))
        {
            return (null, "PINNACLE_DISABLE_AUTO_OUTLET_PG is set.");
        }

        var explicitOutletConn = GetAnyConfigOrEnv(cfg, "PINNACLE_OUTLET_PG_CONN");
        if (!string.IsNullOrWhiteSpace(explicitOutletConn))
        {
            try
            {
                var builder = new NpgsqlConnectionStringBuilder(explicitOutletConn);
                var dbName = string.IsNullOrWhiteSpace(builder.Database) ? DefaultOutletDatabaseName : builder.Database!;
                builder.Database = dbName;
                EnsureDatabaseExists(builder, dbName);
                return (builder.ConnectionString, null);
            }
            catch (Exception ex)
            {
                return (explicitOutletConn, $"Outlet PostgreSQL warning: {ex.Message}");
            }
        }

        var adminConn = GetAnyConfigOrEnv(cfg, "PINNACLE_PG_ADMIN_CONN");
        if (string.IsNullOrWhiteSpace(adminConn))
        {
            return (null, "Neither PINNACLE_OUTLET_PG_CONN nor PINNACLE_PG_ADMIN_CONN is configured.");
        }

        try
        {
            var adminBuilder = new NpgsqlConnectionStringBuilder(adminConn);
            EnsureDatabaseExists(adminBuilder, DefaultOutletDatabaseName);
            adminBuilder.Database = DefaultOutletDatabaseName;
            return (adminBuilder.ConnectionString, null);
        }
        catch (Exception ex)
        {
            return (null, $"Could not auto-provision {DefaultOutletDatabaseName}: {ex.Message}");
        }
    }

    private static void EnsureDatabaseExists(NpgsqlConnectionStringBuilder sourceBuilder, string dbName)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(dbName, "^[a-zA-Z0-9_]+$"))
        {
            throw new InvalidOperationException($"Unsafe database name '{dbName}'.");
        }

        var maintBuilder = new NpgsqlConnectionStringBuilder(sourceBuilder.ConnectionString)
        {
            Database = "postgres",
            Timeout = 5
        };

        using var conn = new NpgsqlConnection(maintBuilder.ConnectionString);
        conn.Open();

        using var checkCmd = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @db;", conn);
        checkCmd.Parameters.AddWithValue("db", dbName);
        if (checkCmd.ExecuteScalar() is not null)
        {
            return;
        }

        using var createCmd = new NpgsqlCommand($"CREATE DATABASE \"{dbName}\";", conn);
        createCmd.ExecuteNonQuery();
    }
}
