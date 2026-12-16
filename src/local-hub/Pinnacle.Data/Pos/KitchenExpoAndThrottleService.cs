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

using System.Text.Json;
using Npgsql;
using Pinnacle.Domain.Security;

namespace Pinnacle.Data.Pos;

public sealed record KitchenExpoTrayItem(
    Guid OrderId,
    string TableLabel,
    int CourseNumber,
    string PacingStatus,
    int LongestItemPrepSeconds,
    DateTimeOffset? FastItemsReleaseAfterUtc,
    int SecondsUntilFastRelease,
    DateTimeOffset? ReadyForWaiterPingAtUtc);

public sealed record KitchenStationThrottleConfig(
    Guid OutletId,
    string StationId,
    int MaxPendingKots,
    int ExtraPrepMinutes,
    bool AutoThrottleAggregators);

public sealed record StationLoadEvaluationResult(
    string StationId,
    int PendingKotCount,
    int MaxPendingKots,
    bool IsOverloaded,
    int RecommendedExtraPrepMinutes,
    bool AggregatorBusyExtended,
    DateTimeOffset? BusyUntilUtc);

public sealed record KitchenLoadSnapshot(
    Guid OutletId,
    DateTimeOffset EvaluatedAtUtc,
    bool AnyStationOverloaded,
    int TotalPendingKots,
    IReadOnlyList<StationLoadEvaluationResult> Stations);

/// <summary>
/// Phase 3 (#13 &amp; #14): Kitchen Expo Course Pacing (hold fast items until mains approach readiness + waiter tray-ready ping)
/// and Live Station Load Throttling (floor overload alerts + automatic aggregator busy-mode prep extensions).
/// </summary>
public sealed class KitchenExpoAndThrottleService
{
    private readonly string _connectionString;

    public KitchenExpoAndThrottleService(string connectionString)
    {
        _connectionString = connectionString;
    }

    public async Task<KitchenExpoTrayItem> RegisterCoursePacingPlanAsync(
        Guid outletId,
        Guid orderId,
        string tableLabel,
        int courseNumber,
        int longestItemPrepSeconds,
        int fastItemHoldWindowSeconds,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        var holdDelay = Math.Max(0, longestItemPrepSeconds - fastItemHoldWindowSeconds);
        var releaseAt = utcNow.AddSeconds(holdDelay);
        var status = holdDelay == 0 ? "RELEASED_TO_FIRE" : "HOLDING_FAST_ITEMS";

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.kitchen_expo_state (
                order_id, outlet_id, table_label, course_number, pacing_status,
                longest_item_prep_seconds, fast_items_release_after_utc, updated_at_utc)
            VALUES (@oid, @out, @lbl, @cn, @st, @longest, @rel, @now)
            ON CONFLICT (order_id) DO UPDATE
            SET table_label = EXCLUDED.table_label,
                course_number = EXCLUDED.course_number,
                pacing_status = EXCLUDED.pacing_status,
                longest_item_prep_seconds = EXCLUDED.longest_item_prep_seconds,
                fast_items_release_after_utc = EXCLUDED.fast_items_release_after_utc,
                updated_at_utc = EXCLUDED.updated_at_utc;
            """,
            conn,
            tx))
        {
            cmd.Parameters.AddWithValue("oid", orderId);
            cmd.Parameters.AddWithValue("out", outletId);
            cmd.Parameters.AddWithValue("lbl", tableLabel);
            cmd.Parameters.AddWithValue("cn", courseNumber);
            cmd.Parameters.AddWithValue("st", status);
            cmd.Parameters.AddWithValue("longest", longestItemPrepSeconds);
            cmd.Parameters.AddWithValue("rel", releaseAt);
            cmd.Parameters.AddWithValue("now", utcNow);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        if (holdDelay > 0)
        {
            await using var holdLines = new NpgsqlCommand(
                """
                UPDATE public.pos_order_lines
                SET course_hold_status = 'HELD'
                WHERE order_id = @oid AND course_number = @cn;
                """,
                conn,
                tx);
            holdLines.Parameters.AddWithValue("oid", orderId);
            holdLines.Parameters.AddWithValue("cn", courseNumber);
            await holdLines.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new KitchenExpoTrayItem(orderId, tableLabel, courseNumber, status, longestItemPrepSeconds, releaseAt, holdDelay, null);
    }

    public async Task<IReadOnlyList<KitchenExpoTrayItem>> EvaluateAndReleaseHeldFastItemsAsync(
        Guid outletId,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var released = new List<KitchenExpoTrayItem>();
        await using (var cmd = new NpgsqlCommand(
            """
            UPDATE public.kitchen_expo_state
            SET pacing_status = 'RELEASED_TO_FIRE', updated_at_utc = @now
            WHERE outlet_id = @out
              AND pacing_status = 'HOLDING_FAST_ITEMS'
              AND fast_items_release_after_utc IS NOT NULL
              AND fast_items_release_after_utc <= @now
            RETURNING order_id, table_label, course_number, longest_item_prep_seconds, fast_items_release_after_utc, ready_for_waiter_ping_at_utc;
            """,
            conn,
            tx))
        {
            cmd.Parameters.AddWithValue("out", outletId);
            cmd.Parameters.AddWithValue("now", utcNow);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                released.Add(new KitchenExpoTrayItem(
                    r.GetGuid(0),
                    r.GetString(1),
                    r.GetInt32(2),
                    "RELEASED_TO_FIRE",
                    r.GetInt32(3),
                    r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4),
                    0,
                    r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5)));
            }
        }

        foreach (var item in released)
        {
            await using var relCmd = new NpgsqlCommand(
                "UPDATE public.pos_order_lines SET course_hold_status = 'ACTIVE' WHERE order_id = @oid AND course_number = @cn;",
                conn,
                tx);
            relCmd.Parameters.AddWithValue("oid", item.OrderId);
            relCmd.Parameters.AddWithValue("cn", item.CourseNumber);
            await relCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return released;
    }

    public async Task<KitchenExpoTrayItem> MarkOrderTrayReadyForWaiterAsync(
        Guid tenantId,
        Guid outletId,
        Guid orderId,
        Guid actorUserId,
        Guid actorDeviceId,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        string tableLabel = "Table";
        int courseNum = 1;
        int longest = 480;
        DateTimeOffset? rel = null;

        await using (var up = new NpgsqlCommand(
            """
            UPDATE public.kitchen_expo_state
            SET pacing_status = 'READY_FOR_PICKUP',
                ready_for_waiter_ping_at_utc = @now,
                updated_at_utc = @now
            WHERE outlet_id = @out AND order_id = @oid
            RETURNING table_label, course_number, longest_item_prep_seconds, fast_items_release_after_utc;
            """,
            conn,
            tx))
        {
            up.Parameters.AddWithValue("now", utcNow);
            up.Parameters.AddWithValue("out", outletId);
            up.Parameters.AddWithValue("oid", orderId);
            await using var r = await up.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
            {
                await tx.RollbackAsync(ct);
                throw new InvalidOperationException("EXPO_ORDER_NOT_FOUND: Order does not have an active Expo record.");
            }
            tableLabel = r.GetString(0);
            courseNum = r.GetInt32(1);
            longest = r.GetInt32(2);
            rel = r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3);
        }

        await using (var actCmd = new NpgsqlCommand(
            "UPDATE public.pos_order_lines SET course_hold_status = 'ACTIVE' WHERE order_id = @oid;",
            conn,
            tx))
        {
            actCmd.Parameters.AddWithValue("oid", orderId);
            await actCmd.ExecuteNonQueryAsync(ct);
        }

        await using (var audit = new NpgsqlCommand(
            """
            INSERT INTO public.audit_events (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json, occurred_at_utc)
            VALUES (@eid, @tid, @oid, @uid, @did, 'WAITER_TRAY_READY_PING', 'ORDER', @rid, @det::jsonb, @now);
            """,
            conn,
            tx))
        {
            audit.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            audit.Parameters.AddWithValue("tid", tenantId);
            audit.Parameters.AddWithValue("oid", outletId);
            audit.Parameters.AddWithValue("uid", actorUserId);
            audit.Parameters.AddWithValue("did", actorDeviceId);
            audit.Parameters.AddWithValue("rid", orderId.ToString());
            audit.Parameters.AddWithValue("det", JsonSerializer.Serialize(new { tableLabel, courseNum }));
            audit.Parameters.AddWithValue("now", utcNow);
            await audit.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new KitchenExpoTrayItem(orderId, tableLabel, courseNum, "READY_FOR_PICKUP", longest, rel, 0, utcNow);
    }

    public async Task<IReadOnlyList<KitchenExpoTrayItem>> ListExpoPassBoardAsync(
        Guid outletId,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        var list = new List<KitchenExpoTrayItem>();
        await using var cmd = new NpgsqlCommand(
            """
            SELECT order_id, table_label, course_number, pacing_status, longest_item_prep_seconds,
                   fast_items_release_after_utc, ready_for_waiter_ping_at_utc
            FROM public.kitchen_expo_state
            WHERE outlet_id = @oid AND pacing_status <> 'SERVED'
            ORDER BY updated_at_utc DESC;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var releaseAt = r.IsDBNull(5) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(5);
            var secs = releaseAt.HasValue ? Math.Max(0, (int)Math.Ceiling((releaseAt.Value - utcNow).TotalSeconds)) : 0;
            list.Add(new KitchenExpoTrayItem(
                r.GetGuid(0),
                r.GetString(1),
                r.GetInt32(2),
                r.GetString(3),
                r.GetInt32(4),
                releaseAt,
                secs,
                r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6)));
        }
        return list;
    }

    public async Task ConfigureStationThrottleAsync(
        KitchenStationThrottleConfig config,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.kitchen_station_throttle_configs (
                outlet_id, station_id, max_pending_kots, extra_prep_minutes, auto_throttle_aggregators, updated_at_utc)
            VALUES (@oid, @sid, @max, @ext, @auto, NOW())
            ON CONFLICT (outlet_id, station_id) DO UPDATE
            SET max_pending_kots = EXCLUDED.max_pending_kots,
                extra_prep_minutes = EXCLUDED.extra_prep_minutes,
                auto_throttle_aggregators = EXCLUDED.auto_throttle_aggregators,
                updated_at_utc = NOW();
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", config.OutletId);
        cmd.Parameters.AddWithValue("sid", config.StationId);
        cmd.Parameters.AddWithValue("max", config.MaxPendingKots);
        cmd.Parameters.AddWithValue("ext", config.ExtraPrepMinutes);
        cmd.Parameters.AddWithValue("auto", config.AutoThrottleAggregators);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<KitchenLoadSnapshot> EvaluateStationLoadAsync(
        Guid outletId,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        var configs = new Dictionary<string, KitchenStationThrottleConfig>(StringComparer.OrdinalIgnoreCase);
        await using (var cCmd = new NpgsqlCommand(
            """
            SELECT station_id, max_pending_kots, extra_prep_minutes, auto_throttle_aggregators
            FROM public.kitchen_station_throttle_configs
            WHERE outlet_id = @oid;
            """,
            conn))
        {
            cCmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await cCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var sid = r.GetString(0);
                configs[sid] = new KitchenStationThrottleConfig(outletId, sid, r.GetInt32(1), r.GetInt32(2), r.GetBoolean(3));
            }
        }

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        await using (var kCmd = new NpgsqlCommand(
            """
            SELECT station_id, COUNT(*)::int
            FROM public.kitchen_tickets
            WHERE outlet_id = @oid AND status IN ('FIRED', 'PENDING', 'PREPARING')
            GROUP BY station_id;
            """,
            conn))
        {
            kCmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await kCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                counts[r.GetString(0)] = r.GetInt32(1);
            }
        }

        var allStations = configs.Keys.Union(counts.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
        var stationResults = new List<StationLoadEvaluationResult>();
        var totalPending = 0;

        foreach (var sid in allStations)
        {
            var pending = counts.GetValueOrDefault(sid, 0);
            totalPending += pending;
            var cfg = configs.TryGetValue(sid, out var found)
                ? found
                : new KitchenStationThrottleConfig(outletId, sid, 6, 15, true);

            var overloaded = pending > cfg.MaxPendingKots;
            DateTimeOffset? busyUntil = null;
            var aggregatorExtended = false;

            if (overloaded && cfg.AutoThrottleAggregators && cfg.ExtraPrepMinutes > 0)
            {
                busyUntil = utcNow.AddMinutes(cfg.ExtraPrepMinutes);
                await using var bCmd = new NpgsqlCommand(
                    """
                    UPDATE public.outlet_aggregator_settings
                    SET busy_mode_until_utc = GREATEST(COALESCE(busy_mode_until_utc, @now), @until),
                        updated_at_utc = @now
                    WHERE outlet_id = @oid AND is_enabled = TRUE;
                    """,
                    conn);
                bCmd.Parameters.AddWithValue("now", utcNow);
                bCmd.Parameters.AddWithValue("until", busyUntil.Value);
                bCmd.Parameters.AddWithValue("oid", outletId);
                var touched = await bCmd.ExecuteNonQueryAsync(ct);
                aggregatorExtended = touched > 0;
            }

            stationResults.Add(new StationLoadEvaluationResult(
                sid,
                pending,
                cfg.MaxPendingKots,
                overloaded,
                overloaded ? cfg.ExtraPrepMinutes : 0,
                aggregatorExtended,
                busyUntil));
        }

        return new KitchenLoadSnapshot(
            outletId,
            utcNow,
            stationResults.Any(s => s.IsOverloaded),
            totalPending,
            stationResults);
    }
}
