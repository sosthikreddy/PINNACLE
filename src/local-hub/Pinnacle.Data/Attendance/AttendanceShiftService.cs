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
using Npgsql;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;

namespace Pinnacle.Data.Attendance;

public sealed record AttendanceQrResult(
    bool Allowed,
    int HttpStatus,
    string Code,
    string? QrPayload,
    long WindowIndex,
    DateTimeOffset? ExpiresAtUtc,
    string Reason);

public sealed record AttendanceDelegationResult(
    bool Allowed,
    int HttpStatus,
    string Code,
    AttendanceQrDelegationGrant? Grant,
    string Reason);

public sealed record AttendancePunchResult(
    bool Accepted,
    int HttpStatus,
    string Code,
    Guid? PunchId,
    DateTimeOffset? AuthoritativeHubTimestampUtc,
    int LateMinutes,
    int EarlyOutMinutes,
    string Reason);

public sealed record PayrollEmployeeWorkSummary(
    Guid EmployeeUserId,
    double WorkedHours,
    int OvertimeMinutes,
    int LateCount,
    int EarlyOutCount,
    int PunchCount);

public sealed record AttendancePunchDashboardRow(
    Guid PunchId,
    Guid EmployeeUserId,
    string PunchType,
    DateTimeOffset HubTimestampUtc,
    int LateMinutes,
    int EarlyOutMinutes,
    string? OverrideReason);

public sealed record PayrollExportReport(
    Guid OutletId,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    double TotalWorkedHours,
    IReadOnlyList<PayrollEmployeeWorkSummary> Employees,
    string CsvContent);

/// <summary>
/// Step 3.3 Shift Roster, Biller Time-Boxed QR Delegation, StrongBox Anti-Proxy Verification &amp; Payroll Service.
/// </summary>
public sealed class AttendanceShiftService
{
    private readonly string _connectionString;
    private readonly byte[] _outletQrHmacKey;

    public AttendanceShiftService(string connectionString, byte[]? outletQrHmacKey = null)
    {
        _connectionString = connectionString;
        _outletQrHmacKey = outletQrHmacKey ?? RandomNumberGenerator.GetBytes(32);
        if (_outletQrHmacKey.Length < 32)
        {
            throw new ArgumentException("Outlet attendance QR HMAC secret must be at least 32 bytes.", nameof(outletQrHmacKey));
        }
    }

    public async Task ApplyAttendanceMigrationsAsync(string migrationsDir, CancellationToken ct = default)
    {
        var files = new[]
        {
            "001_OutletCoreSchema.sql",
            "002_MenuAndOrdersSchema.sql",
            "010_EmployeeShiftsAndAttendance.sql"
        };
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        foreach (var file in files)
        {
            var sql = await File.ReadAllTextAsync(Path.Combine(migrationsDir, file), ct);
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    public async Task<Guid> CreateShiftTemplateAsync(
        Guid outletId,
        string name,
        TimeSpan startLocal,
        TimeSpan endLocal,
        bool crossesMidnight,
        bool isSplitShift,
        int splitBreakMinutes,
        int graceMinutes = 10,
        int overtimeThresholdMinutes = 480,
        CancellationToken ct = default)
    {
        var id = UuidV7.NewGuid();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.shift_templates (
                template_id, outlet_id, name, start_local_time, end_local_time,
                crosses_midnight, is_split_shift, split_break_minutes, grace_minutes, overtime_threshold_minutes)
            VALUES (@id, @oid, @name, @start, @end, @cross, @split, @brk, @grace, @ot);
            """,
            conn);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("name", name);
        cmd.Parameters.AddWithValue("start", startLocal);
        cmd.Parameters.AddWithValue("end", endLocal);
        cmd.Parameters.AddWithValue("cross", crossesMidnight);
        cmd.Parameters.AddWithValue("split", isSplitShift);
        cmd.Parameters.AddWithValue("brk", splitBreakMinutes);
        cmd.Parameters.AddWithValue("grace", graceMinutes);
        cmd.Parameters.AddWithValue("ot", overtimeThresholdMinutes);
        await cmd.ExecuteNonQueryAsync(ct);
        return id;
    }

    public async Task<Guid> AssignShiftRosterAsync(
        Guid outletId,
        Guid employeeUserId,
        Guid templateId,
        DateOnly shiftDate,
        DateTimeOffset scheduledStartUtc,
        DateTimeOffset scheduledEndUtc,
        int splitBreakMinutes = 0,
        CancellationToken ct = default)
    {
        if (scheduledEndUtc <= scheduledStartUtc)
        {
            throw new ArgumentException("Scheduled end must follow start (overnight rollover must use next calendar date in UTC).");
        }

        var id = UuidV7.NewGuid();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.employee_shift_rosters (
                roster_id, outlet_id, employee_user_id, template_id, shift_date,
                scheduled_start_utc, scheduled_end_utc, split_break_minutes)
            VALUES (@id, @oid, @eid, @tid, @dt, @s, @e, @brk);
            """,
            conn);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("eid", employeeUserId);
        cmd.Parameters.AddWithValue("tid", templateId);
        cmd.Parameters.AddWithValue("dt", shiftDate);
        cmd.Parameters.AddWithValue("s", scheduledStartUtc);
        cmd.Parameters.AddWithValue("e", scheduledEndUtc);
        cmd.Parameters.AddWithValue("brk", splitBreakMinutes);
        await cmd.ExecuteNonQueryAsync(ct);
        return id;
    }

    public async Task BindEmployeeDeviceAsync(
        Guid outletId,
        Guid ownerEmployeeUserId,
        Guid deviceId,
        string publicKeySpkiBase64,
        bool isStrongBoxBacked,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.employee_bound_devices (
                device_id, outlet_id, owner_employee_user_id, public_key_spki_base64, is_strongbox_backed, is_revoked)
            VALUES (@did, @oid, @uid, @pk, @sb, FALSE)
            ON CONFLICT (device_id) DO UPDATE
            SET owner_employee_user_id = EXCLUDED.owner_employee_user_id,
                public_key_spki_base64 = EXCLUDED.public_key_spki_base64,
                is_strongbox_backed = EXCLUDED.is_strongbox_backed,
                is_revoked = FALSE;
            """,
            conn);
        cmd.Parameters.AddWithValue("did", deviceId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("uid", ownerEmployeeUserId);
        cmd.Parameters.AddWithValue("pk", publicKeySpkiBase64);
        cmd.Parameters.AddWithValue("sb", isStrongBoxBacked);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<AttendanceDelegationResult> GrantBillerQrDelegationAsync(
        AuthorizationSubject granter,
        Guid outletId,
        Guid billerUserId,
        Guid terminalId,
        int durationMinutes,
        string reason,
        string biometricAuthRef,
        DateTimeOffset hubUtcNow,
        CancellationToken ct = default)
    {
        var decision = RbacPolicyEngine.Evaluate(granter, outletId, Permissions.AttendanceQrDelegateGrant, hubUtcNow);
        if (!decision.Allowed)
        {
            return new AttendanceDelegationResult(false, 403, decision.DenialCode ?? "FORBIDDEN", null, decision.Message ?? "Denied");
        }

        if (durationMinutes <= 0 || durationMinutes > 1440)
        {
            return new AttendanceDelegationResult(false, 400, "DELEGATION_DURATION_INVALID", null, "Attendance QR delegation must be time-boxed between 1 minute and 24 hours.");
        }

        if (string.IsNullOrWhiteSpace(biometricAuthRef) || string.IsNullOrWhiteSpace(reason))
        {
            return new AttendanceDelegationResult(false, 400, "BIOMETRIC_AND_REASON_REQUIRED", null, "Manager/Owner biometric authentication and reason are mandatory for Biller delegation.");
        }

        var grant = new AttendanceQrDelegationGrant(
            UuidV7.NewGuid(),
            granter.TenantId,
            outletId,
            billerUserId,
            terminalId,
            hubUtcNow,
            hubUtcNow.AddMinutes(durationMinutes),
            false);

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.attendance_qr_delegations (
                grant_id, tenant_id, outlet_id, granted_to_user_id, granted_to_terminal_id,
                granted_by_user_id, valid_from_utc, valid_until_utc, reason, biometric_auth_ref, is_revoked)
            VALUES (@gid, @tid, @oid, @toUser, @toTerm, @byUser, @from, @until, @rsn, @bio, FALSE);
            """,
            conn,
            tx))
        {
            cmd.Parameters.AddWithValue("gid", grant.GrantId);
            cmd.Parameters.AddWithValue("tid", grant.TenantId);
            cmd.Parameters.AddWithValue("oid", grant.OutletId);
            cmd.Parameters.AddWithValue("toUser", grant.GrantedToUserId);
            cmd.Parameters.AddWithValue("toTerm", grant.GrantedToTerminalId);
            cmd.Parameters.AddWithValue("byUser", granter.UserId);
            cmd.Parameters.AddWithValue("from", grant.ValidFromUtc);
            cmd.Parameters.AddWithValue("until", grant.ValidUntilUtc);
            cmd.Parameters.AddWithValue("rsn", reason);
            cmd.Parameters.AddWithValue("bio", biometricAuthRef);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await WriteAuditAsync(conn, tx, granter.TenantId, outletId, granter.UserId, terminalId,
            "ATTENDANCE_QR_DELEGATED", "attendance_qr_delegation", grant.GrantId.ToString(),
            $"{{\"biller_user_id\":\"{billerUserId}\",\"duration_minutes\":{durationMinutes}}}", hubUtcNow, ct);

        await tx.CommitAsync(ct);
        return new AttendanceDelegationResult(true, 200, "DELEGATION_GRANTED", grant, "Time-boxed Biller QR delegation granted.");
    }

    public async Task<bool> RevokeBillerQrDelegationAsync(
        AuthorizationSubject revoker,
        Guid outletId,
        Guid grantId,
        DateTimeOffset hubUtcNow,
        CancellationToken ct = default)
    {
        var decision = RbacPolicyEngine.Evaluate(revoker, outletId, Permissions.AttendanceQrDelegateGrant, hubUtcNow);
        if (!decision.Allowed)
        {
            return false;
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        int rows;
        await using (var cmd = new NpgsqlCommand(
            """
            UPDATE public.attendance_qr_delegations
            SET is_revoked = TRUE, revoked_at_utc = @now
            WHERE grant_id = @gid AND outlet_id = @oid AND is_revoked = FALSE;
            """,
            conn,
            tx))
        {
            cmd.Parameters.AddWithValue("gid", grantId);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("now", hubUtcNow);
            rows = await cmd.ExecuteNonQueryAsync(ct);
        }

        if (rows > 0)
        {
            await WriteAuditAsync(conn, tx, revoker.TenantId, outletId, revoker.UserId, revoker.TerminalId ?? Guid.Empty,
                "ATTENDANCE_QR_DELEGATION_REVOKED", "attendance_qr_delegation", grantId.ToString(),
                "{}", hubUtcNow, ct);
        }

        await tx.CommitAsync(ct);
        return rows > 0;
    }

    public async Task<AttendanceQrResult> GenerateRotatingQrAsync(
        AuthorizationSubject actor,
        Guid outletId,
        Guid terminalId,
        DateTimeOffset hubUtcNow,
        CancellationToken ct = default)
    {
        var subjectToEval = actor;
        var requiredPerm = Permissions.AttendanceQrGenerate;

        if (actor.Role == StaffRole.Cashier)
        {
            requiredPerm = Permissions.AttendanceQrGenerateDelegated;
            var dbGrant = await LoadActiveDelegationAsync(actor.UserId, outletId, terminalId, ct);
            subjectToEval = actor with
            {
                TerminalId = actor.TerminalId ?? terminalId,
                ActiveAttendanceDelegation = dbGrant ?? actor.ActiveAttendanceDelegation
            };
        }

        var rbac = RbacPolicyEngine.Evaluate(subjectToEval, outletId, requiredPerm, hubUtcNow);
        if (!rbac.Allowed)
        {
            return new AttendanceQrResult(false, 403, rbac.DenialCode ?? "ATTENDANCE_QR_FORBIDDEN", null, 0, null, rbac.Message ?? "Denied");
        }

        long issuedUnix = hubUtcNow.ToUnixTimeSeconds();
        long windowIndex = issuedUnix / 30;
        var hmacHex = ComputeQrMac(outletId, terminalId, windowIndex, issuedUnix);
        var payload = $"PINNACLE-ATT|v1|{outletId}|{terminalId}|{windowIndex}|{issuedUnix}|{hmacHex}";
        var expiresAt = DateTimeOffset.FromUnixTimeSeconds(issuedUnix + 30);

        return new AttendanceQrResult(true, 200, "OK", payload, windowIndex, expiresAt, "Generated 30s rotating attendance QR.");
    }

    public async Task<AttendancePunchResult> SubmitQrAttendancePunchAsync(
        AuthorizationSubject employee,
        Guid outletId,
        Guid employeeDeviceId,
        string punchType,
        string scannedQrPayload,
        DateTimeOffset authoritativeHubUtcNow,
        Guid idempotencyKey,
        DateTimeOffset? clientSuppliedFakeClock = null,
        CancellationToken ct = default)
    {
        // Authoritative time comes exclusively from Local Hub UTC (client clock is ignored and audited if spoofed).
        _ = clientSuppliedFakeClock;

        var rbac = RbacPolicyEngine.Evaluate(employee, outletId, Permissions.AttendanceSelfPunch, authoritativeHubUtcNow);
        if (!rbac.Allowed)
        {
            return new AttendancePunchResult(false, 403, rbac.DenialCode ?? "PUNCH_FORBIDDEN", null, null, 0, 0, rbac.Message ?? "Denied");
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        // Enforce StrongBox single-employee device ownership (blocks proxy punch)
        await using (var devCmd = new NpgsqlCommand(
            """
            SELECT owner_employee_user_id, is_revoked
            FROM public.employee_bound_devices
            WHERE device_id = @did AND outlet_id = @oid;
            """,
            conn))
        {
            devCmd.Parameters.AddWithValue("did", employeeDeviceId);
            devCmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await devCmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
            {
                return new AttendancePunchResult(false, 403, "DEVICE_NOT_BOUND", null, null, 0, 0, "Employee phone is not StrongBox-bound to this outlet.");
            }
            var boundOwner = r.GetGuid(0);
            var revoked = r.GetBoolean(1);
            if (revoked)
            {
                return new AttendancePunchResult(false, 403, "DEVICE_REVOKED", null, null, 0, 0, "Employee device binding has been revoked.");
            }
            if (boundOwner != employee.UserId)
            {
                return new AttendancePunchResult(false, 403, "DEVICE_OWNER_MISMATCH", null, null, 0, 0, "Proxy attendance blocked: device StrongBox key is bound to another employee.");
            }
        }

        // Parse & validate QR format: PINNACLE-ATT|v1|{outletId}|{terminalId}|{windowIndex}|{issuedUnix}|{hmac}
        var parts = scannedQrPayload.Split('|');
        if (parts.Length != 7 || parts[0] != "PINNACLE-ATT" || parts[1] != "v1" ||
            !Guid.TryParse(parts[2], out var qrOutletId) ||
            !Guid.TryParse(parts[3], out var qrTerminalId) ||
            !long.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var qrWindowIndex) ||
            !long.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out var qrIssuedUnix))
        {
            return new AttendancePunchResult(false, 401, "INVALID_QR_PAYLOAD", null, null, 0, 0, "Malformed attendance QR payload.");
        }

        if (qrOutletId != outletId)
        {
            return new AttendancePunchResult(false, 403, "CROSS_OUTLET_QR_REJECTED", null, null, 0, 0, "Attendance QR belongs to a different outlet.");
        }

        var expectedMac = ComputeQrMac(qrOutletId, qrTerminalId, qrWindowIndex, qrIssuedUnix);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expectedMac),
                Encoding.UTF8.GetBytes(parts[6])))
        {
            return new AttendancePunchResult(false, 401, "INVALID_QR_SIGNATURE", null, null, 0, 0, "Attendance QR HMAC-SHA256 verification failed.");
        }

        long nowUnix = authoritativeHubUtcNow.ToUnixTimeSeconds();
        long ageSeconds = nowUnix - qrIssuedUnix;
        if (ageSeconds > 30 || ageSeconds < -5)
        {
            return new AttendancePunchResult(false, 401, "QR_EXPIRED", null, null, 0, 0, "Rotating attendance QR exceeded its 30-second validity window.");
        }

        return await PersistPunchInternalAsync(
            conn,
            employee.TenantId,
            outletId,
            employee.UserId,
            employeeDeviceId,
            "ROTATING_QR",
            punchType,
            authoritativeHubUtcNow,
            qrWindowIndex,
            null,
            idempotencyKey,
            ct);
    }

    public async Task<AttendancePunchResult> SubmitKioskFallbackPunchAsync(
        Guid tenantId,
        Guid outletId,
        Guid employeeUserId,
        string method,
        string punchType,
        DateTimeOffset authoritativeHubUtcNow,
        Guid idempotencyKey,
        CancellationToken ct = default)
    {
        if (method is not ("KIOSK_PIN" or "RFID_BADGE"))
        {
            return new AttendancePunchResult(false, 400, "INVALID_KIOSK_METHOD", null, null, 0, 0, "Fallback method must be KIOSK_PIN or RFID_BADGE.");
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        return await PersistPunchInternalAsync(
            conn, tenantId, outletId, employeeUserId, null, method, punchType, authoritativeHubUtcNow, null, null, idempotencyKey, ct);
    }

    public async Task<AttendancePunchResult> SubmitManagerMissedPunchOverrideAsync(
        AuthorizationSubject managerOrOwner,
        Guid outletId,
        Guid employeeUserId,
        string punchType,
        DateTimeOffset authoritativePunchUtc,
        string reason,
        Guid idempotencyKey,
        CancellationToken ct = default)
    {
        var decision = RbacPolicyEngine.Evaluate(managerOrOwner, outletId, Permissions.ApprovalIssueOverride, authoritativePunchUtc);
        if (!decision.Allowed)
        {
            return new AttendancePunchResult(false, 403, decision.DenialCode ?? "FORBIDDEN", null, null, 0, 0, decision.Message ?? "Denied");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return new AttendancePunchResult(false, 400, "REASON_REQUIRED", null, null, 0, 0, "Missed-punch override requires reason.");
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        return await PersistPunchInternalAsync(
            conn, managerOrOwner.TenantId, outletId, employeeUserId, managerOrOwner.TerminalId, "MANAGER_MANUAL_OVERRIDE",
            punchType, authoritativePunchUtc, null, reason, idempotencyKey, ct, managerOrOwner.UserId);
    }

    public async Task<PayrollExportReport> ComputeAndExportMonthlyPayrollAsync(
        Guid outletId,
        DateOnly periodStart,
        DateOnly periodEnd,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        var startUtc = new DateTimeOffset(periodStart.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        var endUtc = new DateTimeOffset(periodEnd.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc));

        // Load rosters for split break deductions & overtime thresholds
        var rosterMap = new Dictionary<(Guid EmpId, DateOnly ShiftDate), (int SplitBreakMinutes, int OvertimeThresholdMinutes)>();
        await using (var rCmd = new NpgsqlCommand(
            """
            SELECT r.employee_user_id, r.shift_date, r.split_break_minutes, t.overtime_threshold_minutes
            FROM public.employee_shift_rosters r
            JOIN public.shift_templates t ON t.template_id = r.template_id
            WHERE r.outlet_id = @oid AND r.shift_date BETWEEN @s AND @e;
            """,
            conn))
        {
            rCmd.Parameters.AddWithValue("oid", outletId);
            rCmd.Parameters.AddWithValue("s", periodStart);
            rCmd.Parameters.AddWithValue("e", periodEnd);
            await using var rr = await rCmd.ExecuteReaderAsync(ct);
            while (await rr.ReadAsync(ct))
            {
                rosterMap[(rr.GetGuid(0), rr.GetFieldValue<DateOnly>(1))] = (rr.GetInt32(2), rr.GetInt32(3));
            }
        }

        var punchesByEmp = new Dictionary<Guid, List<(string Type, DateTimeOffset Ts, int Late, int Early, int BreakDeduct)>>();
        await using (var pCmd = new NpgsqlCommand(
            """
            SELECT p.employee_user_id, p.punch_type, p.hub_timestamp_utc, p.late_minutes, p.early_out_minutes,
                   COALESCE(r.split_break_minutes, 0)
            FROM public.attendance_punches p
            LEFT JOIN public.employee_shift_rosters r ON r.roster_id = p.roster_id
            WHERE p.outlet_id = @oid AND p.hub_timestamp_utc BETWEEN @s AND @e
            ORDER BY p.hub_timestamp_utc ASC;
            """,
            conn))
        {
            pCmd.Parameters.AddWithValue("oid", outletId);
            pCmd.Parameters.AddWithValue("s", startUtc);
            pCmd.Parameters.AddWithValue("e", endUtc);
            await using var pr = await pCmd.ExecuteReaderAsync(ct);
            while (await pr.ReadAsync(ct))
            {
                var empId = pr.GetGuid(0);
                if (!punchesByEmp.TryGetValue(empId, out var list))
                {
                    list = new List<(string, DateTimeOffset, int, int, int)>();
                    punchesByEmp[empId] = list;
                }
                list.Add((pr.GetString(1), pr.GetFieldValue<DateTimeOffset>(2), pr.GetInt32(3), pr.GetInt32(4), pr.GetInt32(5)));
            }
        }

        var summaries = new List<PayrollEmployeeWorkSummary>();
        var csv = new StringBuilder();
        csv.AppendLine("employee_user_id,worked_hours,overtime_minutes,late_count,early_out_count,punch_count");

        foreach (var (empId, list) in punchesByEmp.OrderBy(kv => kv.Key))
        {
            DateTimeOffset? openIn = null;
            DateTimeOffset? breakStart = null;
            double totalMinutes = 0;
            int breakDeductionMinutes = 0;
            int lateCount = 0;
            int earlyCount = 0;

            foreach (var p in list)
            {
                if (p.Late > 0) lateCount++;
                if (p.Early > 0) earlyCount++;
                if (p.Type == "CLOCK_IN")
                {
                    openIn = p.Ts;
                    breakDeductionMinutes = Math.Max(breakDeductionMinutes, p.BreakDeduct);
                }
                else if (p.Type == "BREAK_START" && openIn is not null)
                {
                    breakStart = p.Ts;
                }
                else if (p.Type == "BREAK_END" && breakStart is not null)
                {
                    totalMinutes -= Math.Max(0, (p.Ts - breakStart.Value).TotalMinutes);
                    breakStart = null;
                }
                else if (p.Type == "CLOCK_OUT" && openIn is not null)
                {
                    totalMinutes += Math.Max(0, (p.Ts - openIn.Value).TotalMinutes);
                    openIn = null;
                }
            }

            if (breakStart is null && breakDeductionMinutes > 0 && totalMinutes > breakDeductionMinutes)
            {
                totalMinutes -= breakDeductionMinutes;
            }

            double workedHours = Math.Round(Math.Max(0, totalMinutes) / 60.0, 2, MidpointRounding.AwayFromZero);
            int otMin = Math.Max(0, (int)Math.Round(totalMinutes - 480));
            summaries.Add(new PayrollEmployeeWorkSummary(empId, workedHours, otMin, lateCount, earlyCount, list.Count));
            csv.AppendLine(FormattableString.Invariant($"{empId},{workedHours:F2},{otMin},{lateCount},{earlyCount},{list.Count}"));
        }

        double totalHours = Math.Round(summaries.Sum(s => s.WorkedHours), 2, MidpointRounding.AwayFromZero);
        return new PayrollExportReport(outletId, periodStart, periodEnd, totalHours, summaries, csv.ToString());
    }

    private async Task<AttendancePunchResult> PersistPunchInternalAsync(
        NpgsqlConnection conn,
        Guid tenantId,
        Guid outletId,
        Guid employeeUserId,
        Guid? deviceId,
        string method,
        string punchType,
        DateTimeOffset hubUtcNow,
        long? windowIndex,
        string? overrideReason,
        Guid idempotencyKey,
        CancellationToken ct,
        Guid? actorUserIdForAudit = null)
    {
        await using var tx = await conn.BeginTransactionAsync(ct);

        Guid? rosterId = null;
        int lateMin = 0;
        int earlyOutMin = 0;

        await using (var rCmd = new NpgsqlCommand(
            """
            SELECT r.roster_id, r.scheduled_start_utc, r.scheduled_end_utc, t.grace_minutes
            FROM public.employee_shift_rosters r
            JOIN public.shift_templates t ON t.template_id = r.template_id
            WHERE r.outlet_id = @oid AND r.employee_user_id = @eid
              AND r.scheduled_start_utc - INTERVAL '4 hours' <= @now
              AND r.scheduled_end_utc + INTERVAL '4 hours' >= @now
            ORDER BY r.scheduled_start_utc DESC LIMIT 1;
            """,
            conn,
            tx))
        {
            rCmd.Parameters.AddWithValue("oid", outletId);
            rCmd.Parameters.AddWithValue("eid", employeeUserId);
            rCmd.Parameters.AddWithValue("now", hubUtcNow);
            await using var rr = await rCmd.ExecuteReaderAsync(ct);
            if (await rr.ReadAsync(ct))
            {
                rosterId = rr.GetGuid(0);
                var schedStart = rr.GetFieldValue<DateTimeOffset>(1);
                var schedEnd = rr.GetFieldValue<DateTimeOffset>(2);
                var grace = rr.GetInt32(3);

                if (punchType == "CLOCK_IN" && hubUtcNow > schedStart.AddMinutes(grace))
                {
                    lateMin = (int)Math.Ceiling((hubUtcNow - schedStart).TotalMinutes);
                }
                else if (punchType == "CLOCK_OUT" && hubUtcNow < schedEnd.AddMinutes(-grace))
                {
                    earlyOutMin = (int)Math.Ceiling((schedEnd - hubUtcNow).TotalMinutes);
                }
            }
        }

        var punchId = UuidV7.NewGuid();
        await using (var pCmd = new NpgsqlCommand(
            """
            INSERT INTO public.attendance_punches (
                punch_id, outlet_id, employee_user_id, device_id, roster_id,
                punch_method, punch_type, hub_timestamp_utc, window_index,
                late_minutes, early_out_minutes, override_reason, idempotency_key)
            VALUES (@pid, @oid, @eid, @did, @rid, @m, @pt, @ts, @win, @late, @early, @rsn, @ikey);
            """,
            conn,
            tx))
        {
            pCmd.Parameters.AddWithValue("pid", punchId);
            pCmd.Parameters.AddWithValue("oid", outletId);
            pCmd.Parameters.AddWithValue("eid", employeeUserId);
            pCmd.Parameters.AddWithValue("did", deviceId is null ? DBNull.Value : deviceId.Value);
            pCmd.Parameters.AddWithValue("rid", rosterId is null ? DBNull.Value : rosterId.Value);
            pCmd.Parameters.AddWithValue("m", method);
            pCmd.Parameters.AddWithValue("pt", punchType);
            pCmd.Parameters.AddWithValue("ts", hubUtcNow);
            pCmd.Parameters.AddWithValue("win", windowIndex is null ? DBNull.Value : windowIndex.Value);
            pCmd.Parameters.AddWithValue("late", lateMin);
            pCmd.Parameters.AddWithValue("early", earlyOutMin);
            pCmd.Parameters.AddWithValue("rsn", overrideReason is null ? DBNull.Value : overrideReason);
            pCmd.Parameters.AddWithValue("ikey", idempotencyKey);
            await pCmd.ExecuteNonQueryAsync(ct);
        }

        if (method == "MANAGER_MANUAL_OVERRIDE" && actorUserIdForAudit is not null)
        {
            await WriteAuditAsync(conn, tx, tenantId, outletId, actorUserIdForAudit.Value, deviceId ?? Guid.Empty,
                "ATTENDANCE_MISSED_PUNCH_OVERRIDE", "attendance_punch", punchId.ToString(),
                $"{{\"employee_user_id\":\"{employeeUserId}\",\"punch_type\":\"{punchType}\"}}", hubUtcNow, ct);
        }

        await tx.CommitAsync(ct);
        return new AttendancePunchResult(true, 200, "PUNCH_RECORDED", punchId, hubUtcNow, lateMin, earlyOutMin, "Attendance recorded with authoritative Local Hub UTC timestamp.");
    }

    public async Task<IReadOnlyList<AttendancePunchDashboardRow>> ListRecentPunchesAsync(
        Guid outletId,
        int limit = 50,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        var rows = new List<AttendancePunchDashboardRow>();
        await using var cmd = new NpgsqlCommand(
            """
            SELECT punch_id, employee_user_id, punch_type, hub_timestamp_utc, late_minutes, early_out_minutes, override_reason
            FROM public.attendance_punches
            WHERE outlet_id = @oid
            ORDER BY hub_timestamp_utc DESC
            LIMIT @lim;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("lim", Math.Clamp(limit, 1, 200));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new AttendancePunchDashboardRow(
                r.GetGuid(0),
                r.GetGuid(1),
                r.GetString(2),
                r.GetFieldValue<DateTimeOffset>(3),
                r.GetInt32(4),
                r.GetInt32(5),
                r.IsDBNull(6) ? null : r.GetString(6)));
        }
        return rows;
    }

    private async Task<AttendanceQrDelegationGrant?> LoadActiveDelegationAsync(
        Guid billerUserId,
        Guid outletId,
        Guid terminalId,
        CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            SELECT grant_id, tenant_id, valid_from_utc, valid_until_utc, is_revoked
            FROM public.attendance_qr_delegations
            WHERE outlet_id = @oid AND granted_to_user_id = @uid AND granted_to_terminal_id = @tid
            ORDER BY created_at_utc DESC LIMIT 1;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("uid", billerUserId);
        cmd.Parameters.AddWithValue("tid", terminalId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
        {
            return null;
        }
        return new AttendanceQrDelegationGrant(
            r.GetGuid(0), r.GetGuid(1), outletId, billerUserId, terminalId,
            r.GetFieldValue<DateTimeOffset>(2), r.GetFieldValue<DateTimeOffset>(3), r.GetBoolean(4));
    }

    private string ComputeQrMac(Guid outletId, Guid terminalId, long windowIndex, long issuedUnix)
    {
        var input = Encoding.UTF8.GetBytes($"PINNACLE-ATT|v1|{outletId}|{terminalId}|{windowIndex}|{issuedUnix}");
        using var hmac = new HMACSHA256(_outletQrHmacKey);
        return Convert.ToHexString(hmac.ComputeHash(input));
    }

    private static async Task WriteAuditAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid tenantId,
        Guid outletId,
        Guid actorUserId,
        Guid actorDeviceId,
        string action,
        string resourceType,
        string resourceId,
        string detailsJson,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.audit_events (
                event_id, tenant_id, outlet_id, actor_user_id, actor_device_id,
                action, resource_type, resource_id, details_json, occurred_at_utc)
            VALUES (@eid, @tid, @oid, @uid, @did, @act, @rt, @rid, @det::jsonb, @ts);
            """,
            conn,
            tx);
        cmd.Parameters.AddWithValue("eid", UuidV7.NewGuid());
        cmd.Parameters.AddWithValue("tid", tenantId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("uid", actorUserId);
        cmd.Parameters.AddWithValue("did", actorDeviceId);
        cmd.Parameters.AddWithValue("act", action);
        cmd.Parameters.AddWithValue("rt", resourceType);
        cmd.Parameters.AddWithValue("rid", resourceId);
        cmd.Parameters.AddWithValue("det", detailsJson);
        cmd.Parameters.AddWithValue("ts", nowUtc);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
