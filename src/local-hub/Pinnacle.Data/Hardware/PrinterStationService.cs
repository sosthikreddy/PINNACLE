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

using System.Net;
using System.Text.Json;
using Npgsql;
using Pinnacle.Domain.Security;
using Pinnacle.Hal.Contracts;
using Pinnacle.Hal.EscPos;

namespace Pinnacle.Data.Hardware;

public sealed record PrinterDeviceInput(
    Guid? PrinterId,
    string FriendlyName,
    string ConnectionType,
    string IpAddress,
    int Port,
    int PaperWidthMm,
    string PrinterProfile,
    bool IsEnabled);

public sealed record PrinterDeviceRecord(
    Guid PrinterId,
    Guid OutletId,
    string FriendlyName,
    string ConnectionType,
    string IpAddress,
    int Port,
    int PaperWidthMm,
    string PrinterProfile,
    bool IsEnabled,
    string LastTestStatus,
    DateTimeOffset? LastTestedAtUtc);

public sealed record StationPrinterRouteInput(
    string RouteType,
    string StationOrCounterKey,
    Guid PrimaryPrinterId,
    Guid? FallbackPrinterId,
    int Copies,
    bool AutoCut);

public sealed record StationPrinterRouteRecord(
    Guid RouteId,
    Guid OutletId,
    string RouteType,
    string StationOrCounterKey,
    Guid PrimaryPrinterId,
    Guid? FallbackPrinterId,
    int Copies,
    bool AutoCut);

public sealed record TestPrintOutcome(
    Guid PrinterId,
    string FriendlyName,
    string Status,
    int PayloadBytesCount,
    DateTimeOffset TestedAtUtc,
    string Detail);

/// <summary>
/// Manages persistent thermal KOT/receipt printer IPs and kitchen-station / counter routing without manual config files.
/// </summary>
public sealed class PrinterStationService
{
    private readonly string _connectionString;

    public PrinterStationService(string connectionString) => _connectionString = connectionString;

    public async Task<PrinterDeviceRecord> UpsertPrinterAsync(
        Guid tenantId,
        Guid outletId,
        Guid actorUserId,
        Guid actorDeviceId,
        PrinterDeviceInput input,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(input.FriendlyName))
            throw new ArgumentException("Printer name is required.", nameof(input));
        var connType = (input.ConnectionType ?? "LAN_TCP_9100").Trim().ToUpperInvariant();
        if (connType is not ("LAN_TCP_9100" or "USB" or "WINDOWS_SPOOLER"))
            throw new ArgumentException($"Unsupported printer connection type '{connType}'.", nameof(input));
        if (input.Port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(input), "Printer TCP port must be between 1 and 65535.");
        if (input.PaperWidthMm is not (58 or 80))
            throw new ArgumentOutOfRangeException(nameof(input), "Paper width must be 58mm or 80mm.");

        var ip = (input.IpAddress ?? string.Empty).Trim();
        if (connType == "LAN_TCP_9100" && !IPAddress.TryParse(ip, out _))
            throw new ArgumentException($"Invalid LAN printer IP address '{ip}'.", nameof(input));

        var printerId = input.PrinterId ?? UuidV7.NewGuid();
        var profile = string.IsNullOrWhiteSpace(input.PrinterProfile) ? "EPSON_ESC_POS" : input.PrinterProfile.Trim().ToUpperInvariant();

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using (var cmd = new NpgsqlCommand(
            @"INSERT INTO public.printer_devices
              (printer_id, outlet_id, friendly_name, connection_type, ip_address, port, paper_width_mm, printer_profile, is_enabled, updated_at_utc)
              VALUES (@pid, @oid, @name, @ct, @ip, @port, @pw, @prof, @en, NOW())
              ON CONFLICT (printer_id) DO UPDATE SET
                friendly_name = EXCLUDED.friendly_name,
                connection_type = EXCLUDED.connection_type,
                ip_address = EXCLUDED.ip_address,
                port = EXCLUDED.port,
                paper_width_mm = EXCLUDED.paper_width_mm,
                printer_profile = EXCLUDED.printer_profile,
                is_enabled = EXCLUDED.is_enabled,
                updated_at_utc = NOW();",
            conn))
        {
            cmd.Parameters.AddWithValue("pid", printerId);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("name", input.FriendlyName.Trim());
            cmd.Parameters.AddWithValue("ct", connType);
            cmd.Parameters.AddWithValue("ip", ip);
            cmd.Parameters.AddWithValue("port", input.Port);
            cmd.Parameters.AddWithValue("pw", input.PaperWidthMm);
            cmd.Parameters.AddWithValue("prof", profile);
            cmd.Parameters.AddWithValue("en", input.IsEnabled);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await AppendAuditAsync(conn, tenantId, outletId, actorUserId, actorDeviceId, "PRINTER_DEVICE_SAVED", printerId.ToString("D"), new
        {
            friendlyName = input.FriendlyName.Trim(),
            connType,
            ip,
            input.Port,
            input.PaperWidthMm
        }, ct);

        return new PrinterDeviceRecord(printerId, outletId, input.FriendlyName.Trim(), connType, ip, input.Port, input.PaperWidthMm, profile, input.IsEnabled, "UNTESTED", null);
    }

    public async Task<StationPrinterRouteRecord> UpsertStationRouteAsync(
        Guid tenantId,
        Guid outletId,
        Guid actorUserId,
        Guid actorDeviceId,
        StationPrinterRouteInput input,
        CancellationToken ct = default)
    {
        var routeType = (input.RouteType ?? string.Empty).Trim().ToUpperInvariant();
        if (routeType is not ("KDS_KOT_STATION" or "BILLING_COUNTER"))
            throw new ArgumentException("RouteType must be 'KDS_KOT_STATION' or 'BILLING_COUNTER'.", nameof(input));
        if (string.IsNullOrWhiteSpace(input.StationOrCounterKey))
            throw new ArgumentException("Station or counter key is required.", nameof(input));

        var routeId = UuidV7.NewGuid();
        var stationKey = input.StationOrCounterKey.Trim();
        var copies = Math.Clamp(input.Copies, 1, 5);

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using (var cmd = new NpgsqlCommand(
            @"INSERT INTO public.station_printer_routes
              (route_id, outlet_id, route_type, station_or_counter_key, primary_printer_id, fallback_printer_id, copies, auto_cut, updated_at_utc)
              VALUES (@rid, @oid, @rt, @key, @pri, @fb, @cp, @cut, NOW())
              ON CONFLICT (outlet_id, route_type, station_or_counter_key) DO UPDATE SET
                primary_printer_id = EXCLUDED.primary_printer_id,
                fallback_printer_id = EXCLUDED.fallback_printer_id,
                copies = EXCLUDED.copies,
                auto_cut = EXCLUDED.auto_cut,
                updated_at_utc = NOW()
              RETURNING route_id;",
            conn))
        {
            cmd.Parameters.AddWithValue("rid", routeId);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("rt", routeType);
            cmd.Parameters.AddWithValue("key", stationKey);
            cmd.Parameters.AddWithValue("pri", input.PrimaryPrinterId);
            cmd.Parameters.AddWithValue("fb", (object?)input.FallbackPrinterId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("cp", copies);
            cmd.Parameters.AddWithValue("cut", input.AutoCut);
            routeId = (Guid)(await cmd.ExecuteScalarAsync(ct))!;
        }

        await AppendAuditAsync(conn, tenantId, outletId, actorUserId, actorDeviceId, "PRINTER_MAPPING_UPDATED", $"{routeType}:{stationKey}", new
        {
            routeId,
            routeType,
            stationKey,
            input.PrimaryPrinterId,
            input.FallbackPrinterId,
            copies,
            input.AutoCut
        }, ct);

        return new StationPrinterRouteRecord(routeId, outletId, routeType, stationKey, input.PrimaryPrinterId, input.FallbackPrinterId, copies, input.AutoCut);
    }

    public async Task<(IReadOnlyList<PrinterDeviceRecord> Printers, IReadOnlyList<StationPrinterRouteRecord> Routes)> ListPrintersAndRoutesAsync(
        Guid outletId,
        CancellationToken ct = default)
    {
        var printers = new List<PrinterDeviceRecord>();
        var routes = new List<StationPrinterRouteRecord>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using (var pCmd = new NpgsqlCommand(
            @"SELECT printer_id, friendly_name, connection_type, ip_address, port, paper_width_mm, printer_profile, is_enabled, last_test_status, last_tested_at_utc
              FROM public.printer_devices
              WHERE outlet_id = @oid
              ORDER BY friendly_name ASC;",
            conn))
        {
            pCmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await pCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                printers.Add(new PrinterDeviceRecord(
                    r.GetGuid(0), outletId, r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4),
                    r.GetInt32(5), r.GetString(6), r.GetBoolean(7), r.GetString(8),
                    r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9)));
            }
        }

        await using (var rCmd = new NpgsqlCommand(
            @"SELECT route_id, route_type, station_or_counter_key, primary_printer_id, fallback_printer_id, copies, auto_cut
              FROM public.station_printer_routes
              WHERE outlet_id = @oid
              ORDER BY route_type ASC, station_or_counter_key ASC;",
            conn))
        {
            rCmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await rCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                routes.Add(new StationPrinterRouteRecord(
                    r.GetGuid(0), outletId, r.GetString(1), r.GetString(2), r.GetGuid(3),
                    r.IsDBNull(4) ? null : r.GetGuid(4), r.GetInt32(5), r.GetBoolean(6)));
            }
        }

        return (printers, routes);
    }

    public async Task<TestPrintOutcome> RunTestPrintAsync(
        Guid outletId,
        Guid printerId,
        string outletName,
        bool simulateOnly = false,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        string name, connType, ip;
        int port;
        await using (var q = new NpgsqlCommand(
            "SELECT friendly_name, connection_type, ip_address, port FROM public.printer_devices WHERE outlet_id = @oid AND printer_id = @pid;",
            conn))
        {
            q.Parameters.AddWithValue("oid", outletId);
            q.Parameters.AddWithValue("pid", printerId);
            await using var r = await q.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                throw new InvalidOperationException("PRINTER_NOT_FOUND");
            name = r.GetString(0);
            connType = r.GetString(1);
            ip = r.GetString(2);
            port = r.GetInt32(3);
        }

        var testDoc = new KotPrintDocument(
            Guid.NewGuid(),
            name,
            "TEST-PRINT",
            outletName,
            "en",
            false,
            new[] { new PrintLineItem("PINNACLE ESC/POS Printer Test OK", "PINNACLE ESC/POS TEST OK", 1, "0.00", [$"Host {ip}:{port}"]) });
        var escBytes = EscPosCommandBuilder.BuildKot(testDoc);

        string status;
        string detail;
        if (simulateOnly || connType != "LAN_TCP_9100")
        {
            status = "ESC_POS_VERIFIED_DRY_RUN";
            detail = $"Generated {escBytes.Length} ESC/POS bytes for {name} ({connType}).";
        }
        else
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(900));
            try
            {
                var transport = new TcpEscPosTransport(ip, port);
                await transport.SendAsync(testDoc.TicketId, escBytes, timeoutCts.Token);
                status = "ONLINE_TEST_PRINTED";
                detail = $"Dispatched {escBytes.Length} ESC/POS bytes directly to {ip}:{port}.";
            }
            catch (Exception ex)
            {
                status = "UNREACHABLE_CHECK_LAN";
                detail = $"Printer {ip}:{port} did not respond on TCP 9100 ({ex.Message}). {escBytes.Length}-byte ESC/POS payload built cleanly.";
            }
        }

        var testedAt = DateTimeOffset.UtcNow;
        await using (var upd = new NpgsqlCommand(
            "UPDATE public.printer_devices SET last_test_status = @st, last_tested_at_utc = @ts WHERE printer_id = @pid;",
            conn))
        {
            upd.Parameters.AddWithValue("st", status);
            upd.Parameters.AddWithValue("ts", testedAt.UtcDateTime);
            upd.Parameters.AddWithValue("pid", printerId);
            await upd.ExecuteNonQueryAsync(ct);
        }

        return new TestPrintOutcome(printerId, name, status, escBytes.Length, testedAt, detail);
    }

    private static async Task AppendAuditAsync(
        NpgsqlConnection conn,
        Guid tenantId,
        Guid outletId,
        Guid actorUserId,
        Guid actorDeviceId,
        string action,
        string resourceId,
        object details,
        CancellationToken ct)
    {
        await using var aud = new NpgsqlCommand(
            @"INSERT INTO public.audit_events
              (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json)
              VALUES (@eid, @tid, @oid, @uid, @did, @act, 'PrinterStation', @rid, @det::jsonb);",
            conn);
        aud.Parameters.AddWithValue("eid", UuidV7.NewGuid());
        aud.Parameters.AddWithValue("tid", tenantId);
        aud.Parameters.AddWithValue("oid", outletId);
        aud.Parameters.AddWithValue("uid", actorUserId);
        aud.Parameters.AddWithValue("did", actorDeviceId);
        aud.Parameters.AddWithValue("act", action);
        aud.Parameters.AddWithValue("rid", resourceId);
        aud.Parameters.AddWithValue("det", JsonSerializer.Serialize(details));
        await aud.ExecuteNonQueryAsync(ct);
    }
}
