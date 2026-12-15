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
using Pinnacle.Domain.Analytics;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class ShiftAttendanceTests
{
    [Fact]
    public async Task Step3_3_SplitAndOvernightShifts_HubUtcClock_KioskPin_ManagerOverride_And_PayrollSplh_Pass()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var testDb = $"pinnacle_att_int_{Guid.NewGuid():N}"[..28];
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
            var outletId = Guid.NewGuid();
            var terminalId = Guid.NewGuid();
            var managerId = Guid.NewGuid();
            var empSplit = Guid.NewGuid();
            var empNight = Guid.NewGuid();
            var deviceSplit = Guid.NewGuid();

            var manager = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, managerId, tenantId, StaffRole.Manager, new HashSet<Guid> { outletId }, new HashSet<string>(), terminalId);
            var staffSplit = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, empSplit, tenantId, StaffRole.Captain, new HashSet<Guid> { outletId }, new HashSet<string>());

            await svc.BindEmployeeDeviceAsync(outletId, empSplit, deviceSplit, "SPKI-SPLIT-CAPTAIN", isStrongBoxBacked: true);

            // Split shift (09:00-20:00 with 120m split break = 9h net scheduled) & Overnight shift (22:00-06:00 +1 day = 8h)
            var splitTpl = await svc.CreateShiftTemplateAsync(outletId, "Split Dining", new TimeSpan(9, 0, 0), new TimeSpan(20, 0, 0), false, true, 120, 10, 480);
            var nightTpl = await svc.CreateShiftTemplateAsync(outletId, "Overnight Prep", new TimeSpan(22, 0, 0), new TimeSpan(6, 0, 0), true, false, 0, 10, 480);

            var day1 = new DateOnly(2026, 12, 10);
            var day1Start = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
            await svc.AssignShiftRosterAsync(outletId, empSplit, splitTpl, day1, day1Start, day1Start.AddHours(11), splitBreakMinutes: 120);

            var nightStart = new DateTimeOffset(2026, 12, 10, 22, 0, 0, TimeSpan.Zero);
            await svc.AssignShiftRosterAsync(outletId, empNight, nightTpl, day1, nightStart, nightStart.AddHours(8), splitBreakMinutes: 0);

            // Split shift employee punches in 15m late using QR (ignores spoofed client clock set to 08:30!)
            var qrIn = await svc.GenerateRotatingQrAsync(manager, outletId, terminalId, day1Start.AddMinutes(15));
            Assert.True(qrIn.Allowed);

            var punchIn = await svc.SubmitQrAttendancePunchAsync(
                staffSplit,
                outletId,
                deviceSplit,
                "CLOCK_IN",
                qrIn.QrPayload!,
                authoritativeHubUtcNow: day1Start.AddMinutes(15),
                idempotencyKey: Guid.NewGuid(),
                clientSuppliedFakeClock: day1Start.AddMinutes(-30));
            Assert.True(punchIn.Accepted);
            Assert.Equal(day1Start.AddMinutes(15), punchIn.AuthoritativeHubTimestampUtc);
            Assert.Equal(15, punchIn.LateMinutes);

            // Clock out 11h after day1Start -> gross 10.75h minus 2.0h split break = 8.75h
            var qrOut = await svc.GenerateRotatingQrAsync(manager, outletId, terminalId, day1Start.AddHours(11));
            var punchOut = await svc.SubmitQrAttendancePunchAsync(
                staffSplit, outletId, deviceSplit, "CLOCK_OUT", qrOut.QrPayload!, day1Start.AddHours(11), Guid.NewGuid());
            Assert.True(punchOut.Accepted);

            // Non-smartphone employee clocks in on Overnight shift via Kiosk PIN, misses out-punch -> Manager manual override
            var kioskIn = await svc.SubmitKioskFallbackPunchAsync(
                tenantId, outletId, empNight, "KIOSK_PIN", "CLOCK_IN", nightStart, Guid.NewGuid());
            Assert.True(kioskIn.Accepted);

            var managerOut = await svc.SubmitManagerMissedPunchOverrideAsync(
                manager, outletId, empNight, "CLOCK_OUT", nightStart.AddHours(8), "Employee forgot badge on morning exit", Guid.NewGuid());
            Assert.True(managerOut.Accepted);

            // Verify monthly payroll aggregation across both overnight rollover + split break deduction + SPLH
            var payroll = await svc.ComputeAndExportMonthlyPayrollAsync(outletId, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));
            var splitSummary = payroll.Employees.Single(e => e.EmployeeUserId == empSplit);
            var nightSummary = payroll.Employees.Single(e => e.EmployeeUserId == empNight);

            Assert.Equal(8.75, splitSummary.WorkedHours);
            Assert.Equal(1, splitSummary.LateCount);
            Assert.Equal(8.00, nightSummary.WorkedHours);
            Assert.Equal(16.75, payroll.TotalWorkedHours);
            Assert.Contains(empNight.ToString(), payroll.CsvContent);

            var splh = BusinessOptimizationEngine.ComputeSplh(1_675_000, (decimal)payroll.TotalWorkedHours);
            Assert.Equal(1000.00m, splh);

            // Verify Manager override emitted audit_events row
            await using var conn = new NpgsqlConnection(dbCsb.ConnectionString);
            await conn.OpenAsync();
            await using var aCmd = new NpgsqlCommand("SELECT COUNT(*)::int FROM public.audit_events WHERE outlet_id = @oid AND action = 'ATTENDANCE_MISSED_PUNCH_OVERRIDE';", conn);
            aCmd.Parameters.AddWithValue("oid", outletId);
            Assert.Equal(1, (int)(await aCmd.ExecuteScalarAsync())!);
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
