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

/// <summary>
/// Opens PostgreSQL transactions strictly under the non-BYPASSRLS runtime role and binds app.current_tenant_id.
/// </summary>
public sealed class TenantDbSessionFactory
{
    private readonly string _appConnectionString;
    private readonly string _adminConnectionString;

    public TenantDbSessionFactory(string appConnectionString, string adminConnectionString)
    {
        if (string.IsNullOrWhiteSpace(appConnectionString))
        {
            throw new InvalidOperationException("PINNACLE_PG_APP_CONN (non-BYPASSRLS runtime role) is required.");
        }

        _appConnectionString = appConnectionString;
        _adminConnectionString = adminConnectionString;
    }

    public async Task<TenantDbSession> OpenTenantSessionAsync(Guid tenantId, CancellationToken ct = default)
    {
        var conn = new NpgsqlConnection(_appConnectionString);
        await conn.OpenAsync(ct);
        var tx = await conn.BeginTransactionAsync(ct);

        await using var cmd = new NpgsqlCommand("SELECT set_config('app.current_tenant_id', @tid, true);", conn, tx);
        cmd.Parameters.AddWithValue("tid", tenantId.ToString("D"));
        await cmd.ExecuteNonQueryAsync(ct);

        return new TenantDbSession(conn, tx);
    }

    public async Task<NpgsqlConnection> OpenCatalogReadSessionAsync(CancellationToken ct = default)
    {
        var conn = new NpgsqlConnection(_appConnectionString);
        await conn.OpenAsync(ct);
        return conn;
    }

    public async Task<NpgsqlConnection> OpenAdminCatalogConnectionAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_adminConnectionString))
        {
            throw new InvalidOperationException("Admin connection string is not configured.");
        }

        var conn = new NpgsqlConnection(_adminConnectionString);
        await conn.OpenAsync(ct);
        return conn;
    }
}

public sealed class TenantDbSession : IAsyncDisposable
{
    public NpgsqlConnection Connection { get; }
    public NpgsqlTransaction Transaction { get; }

    public TenantDbSession(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        Connection = connection;
        Transaction = transaction;
    }

    public Task CommitAsync(CancellationToken ct = default) => Transaction.CommitAsync(ct);

    public async ValueTask DisposeAsync()
    {
        await Transaction.DisposeAsync();
        await Connection.DisposeAsync();
    }
}
