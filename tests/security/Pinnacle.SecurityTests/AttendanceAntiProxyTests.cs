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
using Npgsql;
using Pinnacle.Data.Attendance;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class AttendanceAntiProxyTests
{
    [Fact]
    public async Task Negative_BillerDelegation_ExpiredQr_CrossOutletQr_And_DeviceOwnerMismatch_Enforced()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var testDb = $"pinnacle_att_sec_{Guid.NewGuid():N}"[..28];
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
            var svc = new AttendanceShiftService(dbCsb.ConnectionString, RandomNumberGenerator.GetBytes(32));
            await svc.ApplyAttendanceMigrationsAsync(Path.Combine(AppContext.BaseDirectory, "Migrations"));

            var tenantId = Guid.NewGuid();
            var outletA = Guid.NewGuid();
            var outletB = Guid.NewGuid();
            var terminalA = Guid.NewGuid();
            var managerId = Guid.NewGuid();
            var billerId = Guid.NewGuid();
            var empA = Guid.NewGuid();
            var empB = Guid.NewGuid();
            var deviceEmpA = Guid.NewGuid();
            var deviceEmpB = Guid.NewGuid();
            var now = new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

            var manager = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, managerId, tenantId, StaffRole.Manager, new HashSet<Guid> { outletA }, new HashSet<string>(), terminalA);
            var biller = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, billerId, tenantId, StaffRole.Cashier, new HashSet<Guid> { outletA }, new HashSet<string>(), terminalA);
            var subjectEmpA = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, empA, tenantId, StaffRole.Employee, new HashSet<Guid> { outletA }, new HashSet<string>());
            var subjectEmpB = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, empB, tenantId, StaffRole.Employee, new HashSet<Guid> { outletA }, new HashSet<string>());

            await svc.BindEmployeeDeviceAsync(outletA, empA, deviceEmpA, "SPKI-EMP-A", isStrongBoxBacked: true);
            await svc.BindEmployeeDeviceAsync(outletA, empB, deviceEmpB, "SPKI-EMP-B", isStrongBoxBacked: true);

            // 1. Biller generating attendance QR without Manager/Owner delegation -> 403
            var ungranted = await svc.GenerateRotatingQrAsync(biller, outletA, terminalA, now);
            Assert.False(ungranted.Allowed);
            Assert.Equal(403, ungranted.HttpStatus);

            // 2. Delegation > 24 hours rejected (400), <= 24 hours granted, revoked -> 403
            var over24h = await svc.GrantBillerQrDelegationAsync(manager, outletA, billerId, terminalA, 1500, "Too long", "BIO-MGR-01", now);
            Assert.False(over24h.Allowed);
            Assert.Equal(400, over24h.HttpStatus);

            var granted = await svc.GrantBillerQrDelegationAsync(manager, outletA, billerId, terminalA, 120, "Morning shift opening", "BIO-MGR-01", now);
            Assert.True(granted.Allowed);

            var billerQr = await svc.GenerateRotatingQrAsync(biller, outletA, terminalA, now.AddMinutes(5));
            Assert.True(billerQr.Allowed);
            Assert.NotNull(billerQr.QrPayload);

            // Expired grant (after 120m) -> 403
            var expiredGrantQr = await svc.GenerateRotatingQrAsync(biller, outletA, terminalA, now.AddMinutes(130));
            Assert.False(expiredGrantQr.Allowed);
            Assert.Equal(403, expiredGrantQr.HttpStatus);

            // Valid QR expires strictly after >30 seconds -> 401 QR_EXPIRED
            var expiredScan = await svc.SubmitQrAttendancePunchAsync(
                subjectEmpA, outletA, deviceEmpA, "CLOCK_IN", billerQr.QrPayload!, now.AddMinutes(5).AddSeconds(31), Guid.NewGuid());
            Assert.False(expiredScan.Accepted);
            Assert.Equal(401, expiredScan.HttpStatus);
            Assert.Equal("QR_EXPIRED", expiredScan.Code);

            // Cross-outlet QR rejected -> 403
            var managerOutletB = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, managerId, tenantId, StaffRole.Manager, new HashSet<Guid> { outletB }, new HashSet<string>(), terminalA);
            var qrOutletB = await svc.GenerateRotatingQrAsync(managerOutletB, outletB, terminalA, now.AddMinutes(5));
            var crossOutletScan = await svc.SubmitQrAttendancePunchAsync(
                subjectEmpA, outletA, deviceEmpA, "CLOCK_IN", qrOutletB.QrPayload!, now.AddMinutes(5).AddSeconds(2), Guid.NewGuid());
            Assert.False(crossOutletScan.Accepted);
            Assert.Equal(403, crossOutletScan.HttpStatus);
            Assert.Equal("CROSS_OUTLET_QR_REJECTED", crossOutletScan.Code);

            // Proxy punch: Employee B uses Employee A's StrongBox-bound device -> 403 DEVICE_OWNER_MISMATCH
            var proxyPunch = await svc.SubmitQrAttendancePunchAsync(
                subjectEmpB, outletA, deviceEmpA, "CLOCK_IN", billerQr.QrPayload!, now.AddMinutes(5).AddSeconds(3), Guid.NewGuid());
            Assert.False(proxyPunch.Accepted);
            Assert.Equal(403, proxyPunch.HttpStatus);
            Assert.Equal("DEVICE_OWNER_MISMATCH", proxyPunch.Code);

            // Revoke delegation immediately blocks Biller QR generation -> 403
            Assert.True(await svc.RevokeBillerQrDelegationAsync(manager, outletA, granted.Grant!.GrantId, now.AddMinutes(6)));
            var afterRevoke = await svc.GenerateRotatingQrAsync(biller, outletA, terminalA, now.AddMinutes(7));
            Assert.False(afterRevoke.Allowed);
            Assert.Equal(403, afterRevoke.HttpStatus);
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
