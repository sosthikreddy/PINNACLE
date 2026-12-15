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
using Npgsql;
using Pinnacle.Domain.Security;

namespace Pinnacle.Data.Inventory;

public sealed record SaleBomDeductionResult(
    bool Succeeded,
    IReadOnlyList<Guid> Auto86MenuItemIds);

public sealed record AvTVarianceLine(
    Guid StockItemId,
    string StockSku,
    decimal OpeningQty,
    decimal PurchasesQty,
    decimal TransfersInQty,
    decimal TransfersOutQty,
    decimal ClosingAuditedQty,
    decimal ActualUsageQty,
    decimal TheoreticalBomUsageQty,
    decimal LoggedWasteAndStaffQty,
    decimal AvTVarianceQty,
    long AvTVarianceCostMinor);

/// <summary>
/// Section 10.2 FEFO Inventory, Channel-Aware Packaging BOM Auto-Deduction, Post-KOT Waste &amp; AvT Variance Engine.
/// </summary>
public sealed class InventoryBomService
{
    private readonly string _connectionString;

    public event Action<Guid, Guid>? Auto86Broadcasted;

    public InventoryBomService(string connectionString) => _connectionString = connectionString;

    public async Task ApplyInventoryMigrationsAsync(string migrationsDir, CancellationToken ct = default)
    {
        var files = new[]
        {
            "001_OutletCoreSchema.sql",
            "002_MenuAndOrdersSchema.sql",
            "008_InventoryBomAndAvt.sql"
        };
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        foreach (var f in files)
        {
            var sql = await File.ReadAllTextAsync(Path.Combine(migrationsDir, f), ct);
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    public async Task UpsertStockItemAsync(
        Guid outletId,
        Guid stockItemId,
        string sku,
        string name,
        string baseUnit,
        string purchaseUnit,
        decimal conversionFactor,
        string valuationMethod,
        decimal minLevelQty,
        decimal parLevelQty,
        long unitCostMinor,
        bool isPerishable,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO public.stock_items
              (stock_item_id, outlet_id, sku, name, base_unit, purchase_unit, conversion_factor, valuation_method, min_level_qty, par_level_qty, unit_cost_minor, is_perishable)
              VALUES (@id, @oid, @sku, @nm, @bu, @pu, @cf, @vm, @min, @par, @uc, @per)
              ON CONFLICT (stock_item_id) DO UPDATE SET min_level_qty = EXCLUDED.min_level_qty, par_level_qty = EXCLUDED.par_level_qty;",
            conn);
        cmd.Parameters.AddWithValue("id", stockItemId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("sku", sku);
        cmd.Parameters.AddWithValue("nm", name);
        cmd.Parameters.AddWithValue("bu", baseUnit);
        cmd.Parameters.AddWithValue("pu", purchaseUnit);
        cmd.Parameters.AddWithValue("cf", conversionFactor);
        cmd.Parameters.AddWithValue("vm", valuationMethod);
        cmd.Parameters.AddWithValue("min", minLevelQty);
        cmd.Parameters.AddWithValue("par", parLevelQty);
        cmd.Parameters.AddWithValue("uc", unitCostMinor);
        cmd.Parameters.AddWithValue("per", isPerishable);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task AddBomLineAsync(
        Guid outletId,
        Guid menuItemId,
        Guid stockItemId,
        decimal quantityBaseUnits,
        string channelFilter = "ALL",
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO public.menu_boms (bom_id, outlet_id, menu_item_id, stock_item_id, quantity_base_units, channel_filter)
              VALUES (@bid, @oid, @mid, @sid, @qty, @ch);",
            conn);
        cmd.Parameters.AddWithValue("bid", UuidV7.NewGuid());
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("mid", menuItemId);
        cmd.Parameters.AddWithValue("sid", stockItemId);
        cmd.Parameters.AddWithValue("qty", quantityBaseUnits);
        cmd.Parameters.AddWithValue("ch", channelFilter);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<Guid> RecordStockIntakeAsync(
        Guid idempotencyKey,
        Guid outletId,
        Guid stockItemId,
        string movementType,
        decimal purchaseUnitsQty,
        long unitCostMinor,
        string batchCode,
        DateTimeOffset? expiryUtc,
        DateTimeOffset occurredAtUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        decimal convFactor;
        await using (var sel = new NpgsqlCommand(
            "SELECT conversion_factor FROM public.stock_items WHERE stock_item_id = @sid AND outlet_id = @oid FOR UPDATE;",
            conn, tx))
        {
            sel.Parameters.AddWithValue("sid", stockItemId);
            sel.Parameters.AddWithValue("oid", outletId);
            convFactor = (decimal)(await sel.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("Stock item not found."));
        }

        var baseQty = purchaseUnitsQty * convFactor;
        var batchId = UuidV7.NewGuid();
        await using (var insBatch = new NpgsqlCommand(
            @"INSERT INTO public.stock_batches (batch_id, outlet_id, stock_item_id, batch_code, received_qty, remaining_qty, unit_cost_minor, expiry_utc, received_at_utc)
              VALUES (@bid, @oid, @sid, @bc, @q, @q, @uc, @exp, @rec);",
            conn, tx))
        {
            insBatch.Parameters.AddWithValue("bid", batchId);
            insBatch.Parameters.AddWithValue("oid", outletId);
            insBatch.Parameters.AddWithValue("sid", stockItemId);
            insBatch.Parameters.AddWithValue("bc", batchCode);
            insBatch.Parameters.AddWithValue("q", baseQty);
            insBatch.Parameters.AddWithValue("uc", unitCostMinor);
            insBatch.Parameters.AddWithValue("exp", (object?)expiryUtc ?? DBNull.Value);
            insBatch.Parameters.AddWithValue("rec", occurredAtUtc);
            await insBatch.ExecuteNonQueryAsync(ct);
        }

        await using (var updItem = new NpgsqlCommand(
            "UPDATE public.stock_items SET current_qty = current_qty + @q, unit_cost_minor = @uc WHERE stock_item_id = @sid;",
            conn, tx))
        {
            updItem.Parameters.AddWithValue("q", baseQty);
            updItem.Parameters.AddWithValue("uc", unitCostMinor);
            updItem.Parameters.AddWithValue("sid", stockItemId);
            await updItem.ExecuteNonQueryAsync(ct);
        }

        await InsertMovementAsync(conn, tx, outletId, stockItemId, batchId, null, movementType, baseQty, unitCostMinor, batchCode, idempotencyKey, occurredAtUtc, ct);
        await tx.CommitAsync(ct);
        return batchId;
    }

    public async Task<SaleBomDeductionResult> DeductSaleBomAtomicAsync(
        Guid idempotencyKey,
        Guid outletId,
        Guid orderId,
        Guid menuItemId,
        int itemQuantity,
        string channel,
        DateTimeOffset occurredAtUtc,
        CancellationToken ct = default)
    {
        var isOffPremise = channel is "TAKEAWAY" or "DELIVERY" or "AGGREGATOR";
        const int maxRetries = 40;

        for (var attempt = 0; attempt < maxRetries; attempt++)
        {
            try
            {
                await using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync(ct);
                await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

                var bomLines = new List<(Guid StockItemId, decimal QtyPerItem, string Filter)>();
                await using (var bomCmd = new NpgsqlCommand(
                    "SELECT stock_item_id, quantity_base_units, channel_filter FROM public.menu_boms WHERE outlet_id = @oid AND menu_item_id = @mid ORDER BY stock_item_id;",
                    conn, tx))
                {
                    bomCmd.Parameters.AddWithValue("oid", outletId);
                    bomCmd.Parameters.AddWithValue("mid", menuItemId);
                    await using var r = await bomCmd.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct))
                    {
                        var filter = r.GetString(2);
                        if (filter == "OFF_PREMISE_PACKAGING" && !isOffPremise) continue;
                        if (filter != "ALL" && filter != "OFF_PREMISE_PACKAGING" && !string.Equals(filter, channel, StringComparison.OrdinalIgnoreCase)) continue;
                        bomLines.Add((r.GetGuid(0), r.GetDecimal(1), filter));
                    }
                }

                var auto86List = new List<Guid>();
                foreach (var (stockId, qtyPerItem, _) in bomLines)
                {
                    var requiredTotal = qtyPerItem * itemQuantity;
                    decimal currentQty, minLevel, parLevel;
                    long unitCost;

                    await using (var lockItem = new NpgsqlCommand(
                        "SELECT current_qty, min_level_qty, par_level_qty, unit_cost_minor FROM public.stock_items WHERE stock_item_id = @sid FOR UPDATE;",
                        conn, tx))
                    {
                        lockItem.Parameters.AddWithValue("sid", stockId);
                        await using var r = await lockItem.ExecuteReaderAsync(ct);
                        if (!await r.ReadAsync(ct)) throw new InvalidOperationException("BOM stock item missing.");
                        currentQty = r.GetDecimal(0);
                        minLevel = r.GetDecimal(1);
                        parLevel = r.GetDecimal(2);
                        unitCost = r.GetInt64(3);
                    }

                    if (currentQty < requiredTotal)
                    {
                        return new SaleBomDeductionResult(false, Array.Empty<Guid>());
                    }

                    // Strict FEFO batch deduction
                    var batches = new List<(Guid BatchId, decimal Remaining)>();
                    await using (var bCmd = new NpgsqlCommand(
                        "SELECT batch_id, remaining_qty FROM public.stock_batches WHERE stock_item_id = @sid AND remaining_qty > 0 ORDER BY expiry_utc ASC NULLS LAST, received_at_utc ASC FOR UPDATE;",
                        conn, tx))
                    {
                        bCmd.Parameters.AddWithValue("sid", stockId);
                        await using var r = await bCmd.ExecuteReaderAsync(ct);
                        while (await r.ReadAsync(ct)) batches.Add((r.GetGuid(0), r.GetDecimal(1)));
                    }

                    var remToDeduct = requiredTotal;
                    foreach (var (batchId, batchRem) in batches)
                    {
                        if (remToDeduct <= 0) break;
                        var take = Math.Min(batchRem, remToDeduct);
                        await using var updB = new NpgsqlCommand("UPDATE public.stock_batches SET remaining_qty = remaining_qty - @t WHERE batch_id = @bid;", conn, tx);
                        updB.Parameters.AddWithValue("t", take);
                        updB.Parameters.AddWithValue("bid", batchId);
                        await updB.ExecuteNonQueryAsync(ct);
                        remToDeduct -= take;

                        var moveIdemp = DeriveMovementIdempKey(idempotencyKey, stockId, batchId);
                        await InsertMovementAsync(conn, tx, outletId, stockId, batchId, orderId, "SALE_BOM_DEDUCTION", -take, unitCost, channel, moveIdemp, occurredAtUtc, ct);
                    }

                    var nextQty = currentQty - requiredTotal;
                    await using (var updS = new NpgsqlCommand("UPDATE public.stock_items SET current_qty = @nq WHERE stock_item_id = @sid;", conn, tx))
                    {
                        updS.Parameters.AddWithValue("nq", nextQty);
                        updS.Parameters.AddWithValue("sid", stockId);
                        await updS.ExecuteNonQueryAsync(ct);
                    }

                    if (nextQty <= minLevel && parLevel > nextQty)
                    {
                        await using var poCmd = new NpgsqlCommand(
                            "INSERT INTO public.draft_purchase_orders (draft_po_id, outlet_id, stock_item_id, suggested_qty) VALUES (@pid, @oid, @sid, @qty);",
                            conn, tx);
                        poCmd.Parameters.AddWithValue("pid", UuidV7.NewGuid());
                        poCmd.Parameters.AddWithValue("oid", outletId);
                        poCmd.Parameters.AddWithValue("sid", stockId);
                        poCmd.Parameters.AddWithValue("qty", parLevel - nextQty);
                        await poCmd.ExecuteNonQueryAsync(ct);
                    }

                    if (nextQty < qtyPerItem)
                    {
                        await using var autoCmd = new NpgsqlCommand(
                            @"UPDATE public.menu_items
                              SET is_available = FALSE
                              WHERE outlet_id = @oid AND auto_86_from_stock = TRUE
                                AND item_id IN (SELECT menu_item_id FROM public.menu_boms WHERE stock_item_id = @sid)
                              RETURNING item_id;",
                            conn, tx);
                        autoCmd.Parameters.AddWithValue("oid", outletId);
                        autoCmd.Parameters.AddWithValue("sid", stockId);
                        await using var r = await autoCmd.ExecuteReaderAsync(ct);
                        while (await r.ReadAsync(ct)) auto86List.Add(r.GetGuid(0));
                    }
                }

                await tx.CommitAsync(ct);
                foreach (var mid in auto86List.Distinct()) Auto86Broadcasted?.Invoke(outletId, mid);
                return new SaleBomDeductionResult(true, auto86List.Distinct().ToArray());
            }
            catch (PostgresException ex) when (ex.SqlState is "40001" or "40P01")
            {
                await Task.Delay(5, ct);
            }
        }

        throw new InvalidOperationException("SERIALIZATION_RETRY_EXHAUSTED");
    }

    public async Task ProcessVoidStockDispositionAsync(
        Guid idempotencyKey,
        Guid outletId,
        Guid orderId,
        Guid menuItemId,
        int quantity,
        string channel,
        bool isPostKot,
        string postKotDisposition,
        DateTimeOffset occurredAtUtc,
        CancellationToken ct = default)
    {
        var restoreStock = !isPostKot || string.Equals(postKotDisposition, "UNPREPARED_RESTOCK", StringComparison.OrdinalIgnoreCase);
        var isOffPremise = channel is "TAKEAWAY" or "DELIVERY" or "AGGREGATOR";

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        var bomLines = new List<(Guid StockId, decimal Qty)>();
        await using (var bomCmd = new NpgsqlCommand(
            "SELECT stock_item_id, quantity_base_units, channel_filter FROM public.menu_boms WHERE outlet_id = @oid AND menu_item_id = @mid;",
            conn, tx))
        {
            bomCmd.Parameters.AddWithValue("oid", outletId);
            bomCmd.Parameters.AddWithValue("mid", menuItemId);
            await using var r = await bomCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var filter = r.GetString(2);
                if (filter == "OFF_PREMISE_PACKAGING" && !isOffPremise) continue;
                bomLines.Add((r.GetGuid(0), r.GetDecimal(1) * quantity));
            }
        }

        foreach (var (stockId, qty) in bomLines)
        {
            long uc;
            await using (var c = new NpgsqlCommand("SELECT unit_cost_minor FROM public.stock_items WHERE stock_item_id = @sid FOR UPDATE;", conn, tx))
            {
                c.Parameters.AddWithValue("sid", stockId);
                uc = (long)(await c.ExecuteScalarAsync(ct) ?? 0L);
            }

            if (restoreStock)
            {
                await using var upd = new NpgsqlCommand("UPDATE public.stock_items SET current_qty = current_qty + @q WHERE stock_item_id = @sid;", conn, tx);
                upd.Parameters.AddWithValue("q", qty);
                upd.Parameters.AddWithValue("sid", stockId);
                await upd.ExecuteNonQueryAsync(ct);

                await InsertMovementAsync(conn, tx, outletId, stockId, null, orderId, "VOID_RESTORE", qty, uc, postKotDisposition, DeriveMovementIdempKey(idempotencyKey, stockId, Guid.Empty), occurredAtUtc, ct);
            }
            else
            {
                // COOKED_WASTE logs spoilage without false restock (food already left usable inventory during cooking)
                await InsertMovementAsync(conn, tx, outletId, stockId, null, orderId, "WASTE_SPOILAGE", -qty, uc, "POST_KOT_COOKED_WASTE", DeriveMovementIdempKey(idempotencyKey, stockId, Guid.Empty), occurredAtUtc, ct);
            }
        }

        await tx.CommitAsync(ct);
    }

    public async Task RecordPhysicalAuditAdjustmentAsync(
        Guid idempotencyKey,
        Guid outletId,
        Guid stockItemId,
        decimal physicalCountedQty,
        DateTimeOffset auditTimestampUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        decimal currentQty;
        long unitCost;
        await using (var sel = new NpgsqlCommand("SELECT current_qty, unit_cost_minor FROM public.stock_items WHERE stock_item_id = @sid FOR UPDATE;", conn, tx))
        {
            sel.Parameters.AddWithValue("sid", stockItemId);
            await using var r = await sel.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("Stock item not found.");
            currentQty = r.GetDecimal(0);
            unitCost = r.GetInt64(1);
        }

        var varianceAdj = physicalCountedQty - currentQty;
        await using (var upd = new NpgsqlCommand("UPDATE public.stock_items SET current_qty = @cnt WHERE stock_item_id = @sid;", conn, tx))
        {
            upd.Parameters.AddWithValue("cnt", physicalCountedQty);
            upd.Parameters.AddWithValue("sid", stockItemId);
            await upd.ExecuteNonQueryAsync(ct);
        }

        await InsertMovementAsync(conn, tx, outletId, stockItemId, null, null, "PHYSICAL_AUDIT_ADJ", varianceAdj, unitCost, "PHYSICAL_COUNT", idempotencyKey, auditTimestampUtc, ct);
        await tx.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<AvTVarianceLine>> ComputeAvTVarianceReportAsync(
        Guid outletId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken ct = default)
    {
        var results = new List<AvTVarianceLine>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        var items = new List<(Guid StockId, string Sku, decimal ClosingQty, long UnitCost)>();
        await using (var ic = new NpgsqlCommand(
            "SELECT stock_item_id, sku, current_qty, unit_cost_minor FROM public.stock_items WHERE outlet_id = @oid ORDER BY sku;",
            conn))
        {
            ic.Parameters.AddWithValue("oid", outletId);
            await using var r = await ic.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) items.Add((r.GetGuid(0), r.GetString(1), r.GetDecimal(2), r.GetInt64(3)));
        }

        foreach (var (stockId, sku, closingQty, unitCost) in items)
        {
            decimal SumMovement(string typesSql, bool negate = false)
            {
                using var cmd = new NpgsqlCommand(
                    $"SELECT COALESCE(SUM(delta_qty), 0)::numeric(18,4) FROM public.stock_movements WHERE outlet_id = @oid AND stock_item_id = @sid AND movement_type IN ({typesSql}) AND occurred_at_utc >= @f AND occurred_at_utc <= @t;",
                    conn);
                cmd.Parameters.AddWithValue("oid", outletId);
                cmd.Parameters.AddWithValue("sid", stockId);
                cmd.Parameters.AddWithValue("f", fromUtc);
                cmd.Parameters.AddWithValue("t", toUtc);
                var val = (decimal)(cmd.ExecuteScalar() ?? 0m);
                return negate ? -val : val;
            }

            var opening = SumMovement("'OPENING'");
            var purchases = SumMovement("'PURCHASE_GRN'");
            var txIn = SumMovement("'TRANSFER_IN'");
            var txOut = SumMovement("'TRANSFER_OUT'", negate: true);
            var wasteAndStaff = SumMovement("'WASTE_SPOILAGE', 'STAFF_MEAL'", negate: true);
            var netSaleBom = SumMovement("'SALE_BOM_DEDUCTION'", negate: true) - SumMovement("'VOID_RESTORE'");

            // Section 10.2 exact formulas:
            var actualUsage = opening + purchases + txIn - txOut - closingQty;
            var avtVariance = actualUsage - netSaleBom - wasteAndStaff;
            var varianceCost = (long)Math.Round(avtVariance * unitCost, MidpointRounding.AwayFromZero);

            results.Add(new AvTVarianceLine(
                stockId, sku, opening, purchases, txIn, txOut, closingQty,
                actualUsage, netSaleBom, wasteAndStaff, avtVariance, varianceCost));
        }

        return results;
    }

    private static async Task InsertMovementAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid outletId, Guid stockItemId, Guid? batchId, Guid? orderId,
        string movementType, decimal deltaQty, long unitCostMinor, string? reason, Guid idempotencyKey, DateTimeOffset occurredAtUtc, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO public.stock_movements
              (movement_id, outlet_id, stock_item_id, batch_id, order_id, movement_type, delta_qty, unit_cost_minor, reason, idempotency_key, occurred_at_utc)
              VALUES (@mid, @oid, @sid, @bid, @ord, @mt, @dq, @uc, @rsn, @ik, @occ)
              ON CONFLICT (idempotency_key) DO NOTHING;",
            conn, tx);
        cmd.Parameters.AddWithValue("mid", UuidV7.NewGuid());
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("sid", stockItemId);
        cmd.Parameters.AddWithValue("bid", (object?)batchId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("ord", (object?)orderId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("mt", movementType);
        cmd.Parameters.AddWithValue("dq", deltaQty);
        cmd.Parameters.AddWithValue("uc", unitCostMinor);
        cmd.Parameters.AddWithValue("rsn", (object?)reason ?? DBNull.Value);
        cmd.Parameters.AddWithValue("ik", idempotencyKey);
        cmd.Parameters.AddWithValue("occ", occurredAtUtc);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static Guid DeriveMovementIdempKey(Guid rootKey, Guid stockId, Guid batchId)
    {
        var input = System.Text.Encoding.UTF8.GetBytes($"{rootKey:N}:{stockId:N}:{batchId:N}");
        var hash = System.Security.Cryptography.SHA256.HashData(input);
        Span<byte> bytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(bytes);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }
}
