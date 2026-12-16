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

using System.Data;
using System.Text.Json;
using Npgsql;
using Pinnacle.Domain.Security;

namespace Pinnacle.Data.Inventory;

public sealed record StockSnapshotItem(
    Guid StockItemId,
    string Sku,
    string Name,
    string BaseUnit,
    string PurchaseUnit,
    decimal CurrentQty,
    decimal MinLevelQty,
    decimal ParLevelQty,
    long UnitCostMinor,
    bool IsPerishable,
    DateTimeOffset? SoonestExpiryUtc);

public sealed record StockCountLineInput(Guid StockItemId, decimal CountedQty, string? Reason);

public sealed record SubmitStockCountRequest(
    Guid IdempotencyKey,
    Guid TenantId,
    Guid OutletId,
    AuthorizationSubject Actor,
    Guid ActorDeviceId,
    string? Notes,
    DateTimeOffset TrustedStoreTimestampUtc,
    IReadOnlyList<StockCountLineInput> Lines);

public sealed record StockCountPostedLine(
    Guid StockItemId,
    string Sku,
    string Name,
    decimal TheoreticalQty,
    decimal CountedQty,
    decimal VarianceQty,
    long VarianceCostMinor);

public sealed record StockCountSessionSummary(
    Guid CountSessionId,
    Guid OutletId,
    int ItemsCounted,
    long NetVarianceCostMinor,
    DateTimeOffset PostedAtUtc,
    IReadOnlyList<StockCountPostedLine> Lines,
    bool ReplayedFromIdempotency);

/// <summary>
/// Manages physical stock count sheets that write audited PHYSICAL_AUDIT_ADJ ledger movements feeding AvT variance.
/// </summary>
public sealed class StockCountService
{
    private readonly string _connectionString;

    public StockCountService(string connectionString) => _connectionString = connectionString;

    public async Task<IReadOnlyList<StockSnapshotItem>> ListStockSnapshotAsync(Guid outletId, CancellationToken ct = default)
    {
        var list = new List<StockSnapshotItem>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new NpgsqlCommand(
            @"SELECT s.stock_item_id, s.sku, s.name, s.base_unit, s.purchase_unit, s.current_qty, s.min_level_qty, s.par_level_qty, s.unit_cost_minor, s.is_perishable,
                     (SELECT MIN(b.expiry_utc) FROM public.stock_batches b WHERE b.stock_item_id = s.stock_item_id AND b.remaining_qty > 0) AS soonest_expiry
              FROM public.stock_items s
              WHERE s.outlet_id = @oid
              ORDER BY s.sku ASC;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new StockSnapshotItem(
                r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.GetDecimal(5), r.GetDecimal(6), r.GetDecimal(7), r.GetInt64(8), r.GetBoolean(9),
                r.IsDBNull(10) ? null : r.GetFieldValue<DateTimeOffset>(10)));
        }
        return list;
    }

    public async Task<StockCountSessionSummary> SubmitPhysicalStockCountAsync(
        SubmitStockCountRequest req,
        CancellationToken ct = default)
    {
        var dec = RbacPolicyEngine.Evaluate(req.Actor, req.OutletId, Permissions.InventoryManage, req.TrustedStoreTimestampUtc);
        if (!dec.Allowed)
            throw new UnauthorizedAccessException($"{dec.DenialCode}: {dec.Message}");
        if (req.Lines is null || req.Lines.Count == 0)
            throw new ArgumentException("At least one counted SKU line is required.", nameof(req));

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var dup = new NpgsqlCommand(
            "SELECT count_session_id, posted_at_utc FROM public.stock_count_sessions WHERE idempotency_key = @ik;",
            conn, tx))
        {
            dup.Parameters.AddWithValue("ik", req.IdempotencyKey);
            await using var dr = await dup.ExecuteReaderAsync(ct);
            if (await dr.ReadAsync(ct))
            {
                var sid = dr.GetGuid(0);
                var posted = dr.GetFieldValue<DateTimeOffset>(1);
                await dr.CloseAsync();
                var prevLines = await LoadPostedLinesAsync(conn, tx, sid, ct);
                await tx.CommitAsync(ct);
                return new StockCountSessionSummary(sid, req.OutletId, prevLines.Count, prevLines.Sum(l => l.VarianceCostMinor), posted, prevLines, ReplayedFromIdempotency: true);
            }
        }

        var sessionId = UuidV7.NewGuid();
        await using (var insSes = new NpgsqlCommand(
            @"INSERT INTO public.stock_count_sessions
              (count_session_id, outlet_id, counted_by_user_id, counted_by_device_id, status, notes, idempotency_key, created_at_utc, posted_at_utc)
              VALUES (@sid, @oid, @uid, @did, 'POSTED', @notes, @ik, @ts, @ts);",
            conn, tx))
        {
            insSes.Parameters.AddWithValue("sid", sessionId);
            insSes.Parameters.AddWithValue("oid", req.OutletId);
            insSes.Parameters.AddWithValue("uid", req.Actor.UserId);
            insSes.Parameters.AddWithValue("did", req.ActorDeviceId);
            insSes.Parameters.AddWithValue("notes", (object?)req.Notes ?? DBNull.Value);
            insSes.Parameters.AddWithValue("ik", req.IdempotencyKey);
            insSes.Parameters.AddWithValue("ts", req.TrustedStoreTimestampUtc.UtcDateTime);
            await insSes.ExecuteNonQueryAsync(ct);
        }

        var postedLines = new List<StockCountPostedLine>();
        foreach (var line in req.Lines)
        {
            if (line.CountedQty < 0)
                throw new ArgumentOutOfRangeException(nameof(req), "Counted physical quantity cannot be negative.");

            string sku, name;
            decimal theoretical;
            long unitCost;
            await using (var sel = new NpgsqlCommand(
                "SELECT sku, name, current_qty, unit_cost_minor FROM public.stock_items WHERE outlet_id = @oid AND stock_item_id = @stid FOR UPDATE;",
                conn, tx))
            {
                sel.Parameters.AddWithValue("oid", req.OutletId);
                sel.Parameters.AddWithValue("stid", line.StockItemId);
                await using var r = await sel.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                    throw new InvalidOperationException($"Stock item '{line.StockItemId}' not found in outlet.");
                sku = r.GetString(0);
                name = r.GetString(1);
                theoretical = r.GetDecimal(2);
                unitCost = r.GetInt64(3);
            }

            var varianceQty = line.CountedQty - theoretical;
            var varianceCost = (long)Math.Round(varianceQty * unitCost, MidpointRounding.AwayFromZero);

            await using (var upd = new NpgsqlCommand(
                "UPDATE public.stock_items SET current_qty = @cnt WHERE stock_item_id = @stid;",
                conn, tx))
            {
                upd.Parameters.AddWithValue("cnt", line.CountedQty);
                upd.Parameters.AddWithValue("stid", line.StockItemId);
                await upd.ExecuteNonQueryAsync(ct);
            }

            var lineId = UuidV7.NewGuid();
            await using (var insLine = new NpgsqlCommand(
                @"INSERT INTO public.stock_count_lines
                  (line_id, count_session_id, outlet_id, stock_item_id, theoretical_qty, counted_qty, variance_qty, unit_cost_minor, variance_cost_minor, reason)
                  VALUES (@lid, @csid, @oid, @stid, @theo, @cnt, @var, @uc, @vc, @rsn);",
                conn, tx))
            {
                insLine.Parameters.AddWithValue("lid", lineId);
                insLine.Parameters.AddWithValue("csid", sessionId);
                insLine.Parameters.AddWithValue("oid", req.OutletId);
                insLine.Parameters.AddWithValue("stid", line.StockItemId);
                insLine.Parameters.AddWithValue("theo", theoretical);
                insLine.Parameters.AddWithValue("cnt", line.CountedQty);
                insLine.Parameters.AddWithValue("var", varianceQty);
                insLine.Parameters.AddWithValue("uc", unitCost);
                insLine.Parameters.AddWithValue("vc", varianceCost);
                insLine.Parameters.AddWithValue("rsn", (object?)line.Reason ?? "PHYSICAL_COUNT");
                await insLine.ExecuteNonQueryAsync(ct);
            }

            var moveIdemp = DeriveIdempKey(req.IdempotencyKey, line.StockItemId);
            await using (var insMove = new NpgsqlCommand(
                @"INSERT INTO public.stock_movements
                  (movement_id, outlet_id, stock_item_id, batch_id, order_id, movement_type, delta_qty, unit_cost_minor, reason, idempotency_key, occurred_at_utc)
                  VALUES (@mid, @oid, @stid, NULL, NULL, 'PHYSICAL_AUDIT_ADJ', @dq, @uc, @rsn, @ik, @occ)
                  ON CONFLICT (idempotency_key) DO NOTHING;",
                conn, tx))
            {
                insMove.Parameters.AddWithValue("mid", UuidV7.NewGuid());
                insMove.Parameters.AddWithValue("oid", req.OutletId);
                insMove.Parameters.AddWithValue("stid", line.StockItemId);
                insMove.Parameters.AddWithValue("dq", varianceQty);
                insMove.Parameters.AddWithValue("uc", unitCost);
                insMove.Parameters.AddWithValue("rsn", string.IsNullOrWhiteSpace(line.Reason) ? "PHYSICAL_COUNT" : line.Reason.Trim());
                insMove.Parameters.AddWithValue("ik", moveIdemp);
                insMove.Parameters.AddWithValue("occ", req.TrustedStoreTimestampUtc.UtcDateTime);
                await insMove.ExecuteNonQueryAsync(ct);
            }

            postedLines.Add(new StockCountPostedLine(line.StockItemId, sku, name, theoretical, line.CountedQty, varianceQty, varianceCost));
        }

        var netVarianceCost = postedLines.Sum(l => l.VarianceCostMinor);
        await using (var aud = new NpgsqlCommand(
            @"INSERT INTO public.audit_events
              (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json, occurred_at_utc)
              VALUES (@eid, @tid, @oid, @uid, @did, 'STOCK_COUNT_POSTED', 'StockCountSession', @rid, @det::jsonb, @occ);",
            conn, tx))
        {
            aud.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            aud.Parameters.AddWithValue("tid", req.TenantId);
            aud.Parameters.AddWithValue("oid", req.OutletId);
            aud.Parameters.AddWithValue("uid", req.Actor.UserId);
            aud.Parameters.AddWithValue("did", req.ActorDeviceId);
            aud.Parameters.AddWithValue("rid", sessionId.ToString("D"));
            aud.Parameters.AddWithValue("det", JsonSerializer.Serialize(new
            {
                itemsCounted = postedLines.Count,
                netVarianceCostMinor = netVarianceCost,
                notes = req.Notes,
                trustedStoreTimestampUtc = req.TrustedStoreTimestampUtc
            }));
            aud.Parameters.AddWithValue("occ", req.TrustedStoreTimestampUtc.UtcDateTime);
            await aud.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new StockCountSessionSummary(sessionId, req.OutletId, postedLines.Count, netVarianceCost, req.TrustedStoreTimestampUtc, postedLines, ReplayedFromIdempotency: false);
    }

    private static async Task<IReadOnlyList<StockCountPostedLine>> LoadPostedLinesAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid sessionId,
        CancellationToken ct)
    {
        var list = new List<StockCountPostedLine>();
        await using var cmd = new NpgsqlCommand(
            @"SELECT l.stock_item_id, s.sku, s.name, l.theoretical_qty, l.counted_qty, l.variance_qty, l.variance_cost_minor
              FROM public.stock_count_lines l
              JOIN public.stock_items s ON s.stock_item_id = l.stock_item_id
              WHERE l.count_session_id = @csid;",
            conn, tx);
        cmd.Parameters.AddWithValue("csid", sessionId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new StockCountPostedLine(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetDecimal(4), r.GetDecimal(5), r.GetInt64(6)));
        }
        return list;
    }

    private static Guid DeriveIdempKey(Guid root, Guid itemId)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{root:N}:{itemId:N}"));
        Span<byte> b = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(b);
        b[6] = (byte)((b[6] & 0x0F) | 0x40);
        b[8] = (byte)((b[8] & 0x3F) | 0x80);
        return new Guid(b);
    }
}
