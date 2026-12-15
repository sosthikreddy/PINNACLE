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
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.SupportBroker;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class SupportBrokerTests
{
    [Fact]
    public async Task Negative_ZeroStandingAccess_ScopeLock_ImmediateRevoke_TtlExpiry_And_LocalAuditTrail_Pass()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var testDb = $"pinnacle_sup_{Guid.NewGuid():N}"[..26];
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
            var broker = new ZeroTrustSupportBrokerService(dbCsb.ConnectionString);
            await broker.ApplySupportMigrationsAsync(Path.Combine(AppContext.BaseDirectory, "Migrations"));

            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var now = new DateTimeOffset(2026, 12, 15, 14, 0, 0, TimeSpan.Zero);

            var owner = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, Guid.NewGuid(), tenantId, StaffRole.Owner, new HashSet<Guid> { outletId }, new HashSet<string>());
            var managerNoGrant = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, Guid.NewGuid(), tenantId, StaffRole.Manager, new HashSet<Guid> { outletId }, new HashSet<string>());

            // 1. Platform Admin / support engineer with ZERO active grant is blocked (403 NO_ACTIVE_SUPPORT_GRANT)
            var noGrant = await broker.ExecuteOutboundSupportActionAsync(outletId, null, null, SupportGrantScope.DiagnosticsOnly, "health.read", now);
            Assert.False(noGrant.Executed);
            Assert.Equal(403, noGrant.HttpStatus);
            Assert.Equal("NO_ACTIVE_SUPPORT_GRANT", noGrant.Code);

            // 2. Manager without delegated permission cannot issue support grant (403); non-preset duration rejected (400)
            var mgrDenied = await broker.IssueSupportGrantAsync(managerNoGrant, outletId, "eng@pinnacle.local", SupportGrantScope.DiagnosticsOnly, 15, now);
            Assert.False(mgrDenied.Succeeded);
            Assert.Equal(403, mgrDenied.HttpStatus);

            var badDur = await broker.IssueSupportGrantAsync(owner, outletId, "eng@pinnacle.local", SupportGrantScope.DiagnosticsOnly, 120, now);
            Assert.False(badDur.Succeeded);
            Assert.Equal(400, badDur.HttpStatus);

            // 3. Owner grants 15m DiagnosticsOnly -> Banner visible, Diagnostics allowed, GuidedRemediate blocked (403)
            var grant = await broker.IssueSupportGrantAsync(owner, outletId, "support-l2@pinnacle.local", SupportGrantScope.DiagnosticsOnly, 15, now);
            Assert.True(grant.Succeeded);

            var banner = await broker.GetLiveOwnerBannerStateAsync(outletId, now.AddMinutes(1));
            Assert.True(banner.IsVisible);
            Assert.True(banner.CanRevokeImmediately);
            Assert.Equal(SupportGrantScope.DiagnosticsOnly, banner.Scope);

            var diagOk = await broker.ExecuteOutboundSupportActionAsync(
                outletId, grant.GrantId, grant.OutboundSessionToken, SupportGrantScope.DiagnosticsOnly, "inspect.services", now.AddMinutes(2));
            Assert.True(diagOk.Executed);
            Assert.Contains("zero_pii=true", diagOk.Payload);

            var scopeEscalation = await broker.ExecuteOutboundSupportActionAsync(
                outletId, grant.GrantId, grant.OutboundSessionToken, SupportGrantScope.GuidedRemediate, "restart.printer", now.AddMinutes(3));
            Assert.False(scopeEscalation.Executed);
            Assert.Equal(403, scopeEscalation.HttpStatus);
            Assert.Equal("SUPPORT_SCOPE_VIOLATION", scopeEscalation.Code);

            // 4. Time expiration past 15m kills access automatically (403 SUPPORT_GRANT_EXPIRED)
            var expiredCall = await broker.ExecuteOutboundSupportActionAsync(
                outletId, grant.GrantId, grant.OutboundSessionToken, SupportGrantScope.DiagnosticsOnly, "inspect.services", now.AddMinutes(16));
            Assert.False(expiredCall.Executed);
            Assert.Equal(403, expiredCall.HttpStatus);
            Assert.Equal("SUPPORT_GRANT_EXPIRED", expiredCall.Code);

            // 5. Issue fresh 30m grant and press [REVOKE NOW] -> immediate termination & banner dismissed
            var grant2 = await broker.IssueSupportGrantAsync(owner, outletId, "support-l3@pinnacle.local", SupportGrantScope.ReadOnlyConfig, 30, now.AddMinutes(20));
            Assert.True(grant2.Succeeded);

            Assert.True(await broker.RevokeSupportGrantImmediatelyAsync(owner, outletId, grant2.GrantId!.Value, now.AddMinutes(21)));
            var bannerAfterRevoke = await broker.GetLiveOwnerBannerStateAsync(outletId, now.AddMinutes(21).AddSeconds(1));
            Assert.False(bannerAfterRevoke.IsVisible);

            var blockedAfterRevoke = await broker.ExecuteOutboundSupportActionAsync(
                outletId, grant2.GrantId, grant2.OutboundSessionToken, SupportGrantScope.DiagnosticsOnly, "inspect.services", now.AddMinutes(21).AddSeconds(2));
            Assert.False(blockedAfterRevoke.Executed);
            Assert.Equal(403, blockedAfterRevoke.HttpStatus);
            Assert.Equal("SUPPORT_GRANT_REVOKED", blockedAfterRevoke.Code);

            // 6. Verify immutable local audit_events captured every lifecycle step
            await using var conn = new NpgsqlConnection(dbCsb.ConnectionString);
            await conn.OpenAsync();
            await using var aCmd = new NpgsqlCommand(
                "SELECT action FROM public.audit_events WHERE outlet_id = @oid AND resource_type = 'support_grant';", conn);
            aCmd.Parameters.AddWithValue("oid", outletId);
            var actions = new HashSet<string>();
            await using var rr = await aCmd.ExecuteReaderAsync();
            while (await rr.ReadAsync()) actions.Add(rr.GetString(0));

            Assert.Contains("SUPPORT_GRANT_ISSUED", actions);
            Assert.Contains("SUPPORT_COMMAND_EXECUTED", actions);
            Assert.Contains("SUPPORT_COMMAND_SCOPE_BLOCKED", actions);
            Assert.Contains("SUPPORT_GRANT_REVOKED", actions);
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
