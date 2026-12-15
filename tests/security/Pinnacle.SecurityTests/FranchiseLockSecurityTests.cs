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
using Pinnacle.Data.Commissary;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class FranchiseLockSecurityTests
{
    [Fact]
    public async Task Negative_ManagerReceives403OnCorporateLockedItem_And_AllowedOnPriceFlexibleOrLocal()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var testDb = $"pinnacle_frlock_{Guid.NewGuid():N}"[..27];
        var maintCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = "postgres" };
        var dbCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = testDb };

        await using (var mConn = new NpgsqlConnection(maintCsb.ConnectionString))
        {
            await mConn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{testDb}\";", mConn);
            await cmd.ExecuteNonQueryAsync();
        }

        try
        {
            var svc = new CommissaryAndFranchiseService(dbCsb.ConnectionString);
            await svc.ApplyCommissaryMigrationsAsync(Path.Combine(AppContext.BaseDirectory, "Migrations"));

            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;

            var owner = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, Guid.NewGuid(), tenantId, StaffRole.Owner, new HashSet<Guid> { outletId }, new HashSet<string>());
            var manager = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, Guid.NewGuid(), tenantId, StaffRole.Manager, new HashSet<Guid> { outletId }, new HashSet<string>());

            var lockedItem = await svc.RegisterGovernedCatalogItemAsync(owner, outletId, "Signature Corporate Burger", FranchiseGovernanceMode.CORPORATE_LOCKED, 39900, now);
            var flexItem = await svc.RegisterGovernedCatalogItemAsync(owner, outletId, "Regional Thali", FranchiseGovernanceMode.PRICE_FLEXIBLE, 25000, now);
            var localItem = await svc.RegisterGovernedCatalogItemAsync(owner, outletId, "Outlet Local Cooler", FranchiseGovernanceMode.OUTLET_LOCAL, 9900, now);

            // Manager blocked 403 from mutating CORPORATE_LOCKED item; Owner succeeds
            var mgrLockedAttempt = await svc.AttemptEditGovernedItemAsync(manager, outletId, lockedItem, "Cheap Burger", 19900, now);
            Assert.False(mgrLockedAttempt.Succeeded);
            Assert.Equal(403, mgrLockedAttempt.HttpStatus);
            Assert.Equal("CORPORATE_LOCKED_FORBIDDEN", mgrLockedAttempt.Code);

            var ownerLockedOk = await svc.AttemptEditGovernedItemAsync(owner, outletId, lockedItem, null, 42900, now);
            Assert.True(ownerLockedOk.Succeeded);
            Assert.Equal(42900, ownerLockedOk.ResultingPriceMinor);

            // PRICE_FLEXIBLE: Manager price override OK (200), item rename blocked (403)
            var mgrRenameBlocked = await svc.AttemptEditGovernedItemAsync(manager, outletId, flexItem, "Renamed Thali", 26000, now);
            Assert.False(mgrRenameBlocked.Succeeded);
            Assert.Equal(403, mgrRenameBlocked.HttpStatus);

            var mgrFlexPriceOk = await svc.AttemptEditGovernedItemAsync(manager, outletId, flexItem, null, 28000, now);
            Assert.True(mgrFlexPriceOk.Succeeded);
            Assert.Equal(28000, mgrFlexPriceOk.ResultingPriceMinor);

            // OUTLET_LOCAL: Manager full edit allowed (200)
            var mgrLocalOk = await svc.AttemptEditGovernedItemAsync(manager, outletId, localItem, "Mango Mint Cooler", 11900, now);
            Assert.True(mgrLocalOk.Succeeded);
            Assert.Equal("Mango Mint Cooler", mgrLocalOk.ResultingName);
        }
        finally
        {
            await using var mConn = new NpgsqlConnection(maintCsb.ConnectionString);
            await mConn.OpenAsync();
            await using var term = new NpgsqlCommand($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{testDb}';", mConn);
            await term.ExecuteNonQueryAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{testDb}\";", mConn);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
