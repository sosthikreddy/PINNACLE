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

using System.Security.Claims;
using Npgsql;

namespace Pinnacle.ControlPlane.Data;

/// <summary>
/// Opens pooled PostgreSQL transactions via NpgsqlDataSource under non-BYPASSRLS runtime role binding app.current_tenant_id.
/// </summary>
public sealed class TenantDbSessionFactory : IAsyncDisposable, IDisposable
{
    private readonly NpgsqlDataSource _appDataSource;
    private readonly NpgsqlDataSource? _adminDataSource;

    public TenantDbSessionFactory(string appConnectionString, string adminConnectionString)
    {
        if (string.IsNullOrWhiteSpace(appConnectionString))
        {
            throw new InvalidOperationException("PINNACLE_PG_APP_CONN (non-BYPASSRLS runtime role) is required.");
        }

        _appDataSource = NpgsqlDataSource.Create(appConnectionString);
        _adminDataSource = string.IsNullOrWhiteSpace(adminConnectionString)
            ? null
            : NpgsqlDataSource.Create(adminConnectionString);
    }

    public static Guid GetAuthenticatedTenantId(ClaimsPrincipal user)
    {
        var raw = user.FindFirstValue("tenant_id");
        return Guid.TryParse(raw, out var tid) ? tid : throw new UnauthorizedAccessException("Missing valid tenant_id claim.");
    }

    public async Task<TenantDbSession> OpenTenantSessionAsync(Guid tenantId, CancellationToken ct = default)
    {
        var conn = await _appDataSource.OpenConnectionAsync(ct);
        var tx = await conn.BeginTransactionAsync(ct);

        await using var cmd = new NpgsqlCommand("SELECT set_config('app.current_tenant_id', @tid, true);", conn, tx);
        cmd.Parameters.AddWithValue("tid", tenantId.ToString("D"));
        await cmd.ExecuteNonQueryAsync(ct);

        return new TenantDbSession(conn, tx);
    }

    public ValueTask<NpgsqlConnection> OpenCatalogReadSessionAsync(CancellationToken ct = default) =>
        _appDataSource.OpenConnectionAsync(ct);

    public ValueTask<NpgsqlConnection> OpenAdminCatalogConnectionAsync(CancellationToken ct = default) =>
        _adminDataSource is null
            ? throw new InvalidOperationException("Admin connection string is not configured.")
            : _adminDataSource.OpenConnectionAsync(ct);

    public void Dispose()
    {
        _appDataSource.Dispose();
        _adminDataSource?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await _appDataSource.DisposeAsync();
        if (_adminDataSource is not null)
        {
            await _adminDataSource.DisposeAsync();
        }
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
