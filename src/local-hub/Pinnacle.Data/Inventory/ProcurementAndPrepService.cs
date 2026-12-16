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

public sealed record VendorRecord(Guid VendorId, Guid OutletId, string Name, string? TaxGstin, string? PhoneMasked, string? Email, int PaymentTermsDays);
public sealed record PoLineInput(Guid StockItemId, decimal OrderedQty, long UnitCostMinor);
public sealed record PurchaseOrderSummary(Guid PoId, string PoNumber, Guid VendorId, string Status, long TotalExpectedMinor);

public sealed record GrnLineInput(
    Guid StockItemId,
    decimal OrderedQty,
    decimal DeliveredQty,
    decimal AcceptedQty,
    long UnitCostMinor,
    string BatchCode,
    DateTimeOffset? ExpiryUtc,
    string? VarianceNote);

public sealed record GrnReceiptResult(
    Guid GrnId,
    string GrnNumber,
    int BatchesCreated,
    IReadOnlyList<DishMarginAlertRecord> TriggeredMarginAlerts,
    bool ReplayedFromIdempotency);

public sealed record DishMarginAlertRecord(
    Guid AlertId,
    Guid MenuItemId,
    string DishName,
    long FoodCostMinor,
    long SellPriceMinor,
    int ActualMarginBps,
    int TargetMarginBps);

public sealed record PrepProductionResult(
    Guid ProductionBatchId,
    Guid OutputStockItemId,
    Guid OutputBatchId,
    decimal ProducedQty,
    long TotalBatchCostMinor,
    long UnitCostMinor,
    DateTimeOffset ExpiryUtc,
    bool ReplayedFromIdempotency);

public sealed record TransferLineInput(Guid FromStockItemId, Guid ToStockItemId, string Sku, string ItemName, decimal RequestedQty, long UnitCostMinor);

public sealed record TransferReceiptOutcome(Guid TransferId, string TransferNumber, string Status, decimal TotalDiscrepancyQty);

/// <summary>
/// Phase 2 #7–#10: Vendors, Auto/Manual POs, GRN Batch Receiving, Live Dish Costing &amp; Margin Alerts,
/// Sub-Recipes / Prep Production Batches (FEFO raw -> short-shelf-life batch), and Inter-Outlet Stock Transfers.
/// </summary>
public sealed class ProcurementAndPrepService
{
    private readonly string _connectionString;

    public ProcurementAndPrepService(string connectionString) => _connectionString = connectionString;

    public async Task<VendorRecord> UpsertVendorAsync(
        Guid outletId,
        string name,
        string? taxGstin,
        string? phoneMasked,
        string? email,
        int paymentTermsDays = 15,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Vendor name is required.", nameof(name));
        var vid = UuidV7.NewGuid();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO public.vendors (vendor_id, outlet_id, name, tax_gstin, phone_masked, email, payment_terms_days, is_active)
              VALUES (@vid, @oid, @nm, @gst, @ph, @em, @pt, TRUE)
              ON CONFLICT (outlet_id, name) DO UPDATE SET
                tax_gstin = EXCLUDED.tax_gstin, phone_masked = EXCLUDED.phone_masked, email = EXCLUDED.email, payment_terms_days = EXCLUDED.payment_terms_days
              RETURNING vendor_id;",
            conn);
        cmd.Parameters.AddWithValue("vid", vid);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("nm", name.Trim());
        cmd.Parameters.AddWithValue("gst", (object?)taxGstin?.Trim().ToUpperInvariant() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("ph", (object?)phoneMasked ?? DBNull.Value);
        cmd.Parameters.AddWithValue("em", (object?)email ?? DBNull.Value);
        cmd.Parameters.AddWithValue("pt", paymentTermsDays);
        vid = (Guid)(await cmd.ExecuteScalarAsync(ct))!;

        return new VendorRecord(vid, outletId, name.Trim(), taxGstin?.Trim().ToUpperInvariant(), phoneMasked, email, paymentTermsDays);
    }

    public async Task<PurchaseOrderSummary> CreatePurchaseOrderAsync(
        Guid outletId,
        Guid vendorId,
        Guid actorUserId,
        IReadOnlyList<PoLineInput> lines,
        bool issueImmediately = true,
        CancellationToken ct = default)
    {
        if (lines is null || lines.Count == 0) throw new ArgumentException("PO requires at least one item.", nameof(lines));
        var poId = UuidV7.NewGuid();
        var poNumber = $"PO-{DateTimeOffset.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        var status = issueImmediately ? "ISSUED" : "DRAFT";
        var total = lines.Sum(l => (long)Math.Round(l.OrderedQty * l.UnitCostMinor, MidpointRounding.AwayFromZero));

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var insPo = new NpgsqlCommand(
            @"INSERT INTO public.purchase_orders (po_id, outlet_id, vendor_id, po_number, status, total_expected_minor, created_by_user_id, issued_at_utc)
              VALUES (@pid, @oid, @vid, @num, @st, @tot, @uid, @iss);",
            conn, tx))
        {
            insPo.Parameters.AddWithValue("pid", poId);
            insPo.Parameters.AddWithValue("oid", outletId);
            insPo.Parameters.AddWithValue("vid", vendorId);
            insPo.Parameters.AddWithValue("num", poNumber);
            insPo.Parameters.AddWithValue("st", status);
            insPo.Parameters.AddWithValue("tot", total);
            insPo.Parameters.AddWithValue("uid", actorUserId);
            insPo.Parameters.AddWithValue("iss", issueImmediately ? DateTimeOffset.UtcNow.UtcDateTime : DBNull.Value);
            await insPo.ExecuteNonQueryAsync(ct);
        }

        foreach (var l in lines)
        {
            await using var insLine = new NpgsqlCommand(
                @"INSERT INTO public.purchase_order_lines (po_line_id, po_id, stock_item_id, ordered_qty, unit_cost_minor)
                  VALUES (@lid, @pid, @sid, @qty, @uc);",
                conn, tx);
            insLine.Parameters.AddWithValue("lid", UuidV7.NewGuid());
            insLine.Parameters.AddWithValue("pid", poId);
            insLine.Parameters.AddWithValue("sid", l.StockItemId);
            insLine.Parameters.AddWithValue("qty", l.OrderedQty);
            insLine.Parameters.AddWithValue("uc", l.UnitCostMinor);
            await insLine.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new PurchaseOrderSummary(poId, poNumber, vendorId, status, total);
    }

    public async Task<PurchaseOrderSummary?> ConvertDraftPosToPurchaseOrderAsync(
        Guid outletId,
        Guid vendorId,
        Guid actorUserId,
        CancellationToken ct = default)
    {
        var drafts = new List<PoLineInput>();
        var draftIds = new List<Guid>();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using (var cmd = new NpgsqlCommand(
            @"SELECT d.draft_po_id, d.stock_item_id, d.suggested_qty, s.unit_cost_minor
              FROM public.draft_purchase_orders d
              JOIN public.stock_items s ON s.stock_item_id = d.stock_item_id
              WHERE d.outlet_id = @oid AND d.status = 'DRAFT';",
            conn))
        {
            cmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                draftIds.Add(r.GetGuid(0));
                drafts.Add(new PoLineInput(r.GetGuid(1), r.GetDecimal(2), r.GetInt64(3)));
            }
        }

        if (drafts.Count == 0) return null;
        var po = await CreatePurchaseOrderAsync(outletId, vendorId, actorUserId, drafts, issueImmediately: true, ct);
        await using (var upd = new NpgsqlCommand(
            "UPDATE public.draft_purchase_orders SET status = 'CONVERTED' WHERE draft_po_id = ANY(@ids);",
            conn))
        {
            upd.Parameters.AddWithValue("ids", draftIds.ToArray());
            await upd.ExecuteNonQueryAsync(ct);
        }
        return po;
    }

    public async Task<GrnReceiptResult> ReceiveGrnAsync(
        Guid idempotencyKey,
        Guid tenantId,
        Guid outletId,
        Guid vendorId,
        Guid? poId,
        string vendorInvoiceNo,
        Guid actorUserId,
        Guid actorDeviceId,
        IReadOnlyList<GrnLineInput> lines,
        DateTimeOffset receivedAtUtc,
        CancellationToken ct = default)
    {
        if (lines is null || lines.Count == 0) throw new ArgumentException("GRN requires at least one line.", nameof(lines));
        if (string.IsNullOrWhiteSpace(vendorInvoiceNo)) throw new ArgumentException("Vendor invoice/challan number is required.", nameof(vendorInvoiceNo));

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var dup = new NpgsqlCommand(
            "SELECT grn_id, grn_number FROM public.grn_receipts WHERE idempotency_key = @ik;", conn, tx))
        {
            dup.Parameters.AddWithValue("ik", idempotencyKey);
            await using var r = await dup.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                var gid = r.GetGuid(0);
                var gnum = r.GetString(1);
                await r.CloseAsync();
                await tx.CommitAsync(ct);
                return new GrnReceiptResult(gid, gnum, 0, Array.Empty<DishMarginAlertRecord>(), ReplayedFromIdempotency: true);
            }
        }

        var grnId = UuidV7.NewGuid();
        var grnNum = $"GRN-{receivedAtUtc:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

        await using (var insGrn = new NpgsqlCommand(
            @"INSERT INTO public.grn_receipts (grn_id, outlet_id, po_id, vendor_id, grn_number, vendor_invoice_no, received_by_user_id, idempotency_key, received_at_utc)
              VALUES (@gid, @oid, @pid, @vid, @num, @vinv, @uid, @ik, @rec);",
            conn, tx))
        {
            insGrn.Parameters.AddWithValue("gid", grnId);
            insGrn.Parameters.AddWithValue("oid", outletId);
            insGrn.Parameters.AddWithValue("pid", (object?)poId ?? DBNull.Value);
            insGrn.Parameters.AddWithValue("vid", vendorId);
            insGrn.Parameters.AddWithValue("num", grnNum);
            insGrn.Parameters.AddWithValue("vinv", vendorInvoiceNo.Trim());
            insGrn.Parameters.AddWithValue("uid", actorUserId);
            insGrn.Parameters.AddWithValue("ik", idempotencyKey);
            insGrn.Parameters.AddWithValue("rec", receivedAtUtc.UtcDateTime);
            await insGrn.ExecuteNonQueryAsync(ct);
        }

        var touchedStockIds = new HashSet<Guid>();
        foreach (var line in lines)
        {
            await using (var insLine = new NpgsqlCommand(
                @"INSERT INTO public.grn_lines
                  (grn_line_id, grn_id, stock_item_id, ordered_qty, delivered_qty, accepted_qty, unit_cost_minor, batch_code, expiry_utc, variance_note)
                  VALUES (@glid, @gid, @sid, @oq, @dq, @aq, @uc, @bc, @exp, @vn);",
                conn, tx))
            {
                insLine.Parameters.AddWithValue("glid", UuidV7.NewGuid());
                insLine.Parameters.AddWithValue("gid", grnId);
                insLine.Parameters.AddWithValue("sid", line.StockItemId);
                insLine.Parameters.AddWithValue("oq", line.OrderedQty);
                insLine.Parameters.AddWithValue("dq", line.DeliveredQty);
                insLine.Parameters.AddWithValue("aq", line.AcceptedQty);
                insLine.Parameters.AddWithValue("uc", line.UnitCostMinor);
                insLine.Parameters.AddWithValue("bc", line.BatchCode);
                insLine.Parameters.AddWithValue("exp", line.ExpiryUtc.HasValue ? line.ExpiryUtc.Value.UtcDateTime : DBNull.Value);
                insLine.Parameters.AddWithValue("vn", (object?)line.VarianceNote ?? DBNull.Value);
                await insLine.ExecuteNonQueryAsync(ct);
            }

            if (line.AcceptedQty > 0)
            {
                decimal conv;
                await using (var sCmd = new NpgsqlCommand(
                    "SELECT conversion_factor FROM public.stock_items WHERE stock_item_id = @sid FOR UPDATE;", conn, tx))
                {
                    sCmd.Parameters.AddWithValue("sid", line.StockItemId);
                    conv = (decimal)(await sCmd.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("Stock item not found."));
                }

                var baseQty = line.AcceptedQty * conv;
                var baseUnitCost = conv == 1m ? line.UnitCostMinor : (long)Math.Round(line.UnitCostMinor / conv, MidpointRounding.AwayFromZero);
                var batchId = UuidV7.NewGuid();

                await using (var insBatch = new NpgsqlCommand(
                    @"INSERT INTO public.stock_batches (batch_id, outlet_id, stock_item_id, batch_code, received_qty, remaining_qty, unit_cost_minor, expiry_utc, received_at_utc)
                      VALUES (@bid, @oid, @sid, @bc, @qty, @qty, @uc, @exp, @rec);",
                    conn, tx))
                {
                    insBatch.Parameters.AddWithValue("bid", batchId);
                    insBatch.Parameters.AddWithValue("oid", outletId);
                    insBatch.Parameters.AddWithValue("sid", line.StockItemId);
                    insBatch.Parameters.AddWithValue("bc", line.BatchCode);
                    insBatch.Parameters.AddWithValue("qty", baseQty);
                    insBatch.Parameters.AddWithValue("uc", baseUnitCost);
                    insBatch.Parameters.AddWithValue("exp", line.ExpiryUtc.HasValue ? line.ExpiryUtc.Value.UtcDateTime : DBNull.Value);
                    insBatch.Parameters.AddWithValue("rec", receivedAtUtc.UtcDateTime);
                    await insBatch.ExecuteNonQueryAsync(ct);
                }

                await using (var updItem = new NpgsqlCommand(
                    "UPDATE public.stock_items SET current_qty = current_qty + @qty, unit_cost_minor = @uc WHERE stock_item_id = @sid;",
                    conn, tx))
                {
                    updItem.Parameters.AddWithValue("qty", baseQty);
                    updItem.Parameters.AddWithValue("uc", baseUnitCost);
                    updItem.Parameters.AddWithValue("sid", line.StockItemId);
                    await updItem.ExecuteNonQueryAsync(ct);
                }

                await InsertMovementAsync(conn, tx, outletId, line.StockItemId, batchId, null, "PURCHASE_GRN", baseQty, baseUnitCost, grnNum, DeriveKey(idempotencyKey, line.StockItemId, batchId), receivedAtUtc, ct);
                touchedStockIds.Add(line.StockItemId);
            }

            if (poId.HasValue)
            {
                await using var updPoLine = new NpgsqlCommand(
                    "UPDATE public.purchase_order_lines SET received_qty = received_qty + @aq WHERE po_id = @pid AND stock_item_id = @sid;",
                    conn, tx);
                updPoLine.Parameters.AddWithValue("aq", line.AcceptedQty);
                updPoLine.Parameters.AddWithValue("pid", poId.Value);
                updPoLine.Parameters.AddWithValue("sid", line.StockItemId);
                await updPoLine.ExecuteNonQueryAsync(ct);
            }
        }

        if (poId.HasValue)
        {
            await using var updPo = new NpgsqlCommand(
                @"UPDATE public.purchase_orders
                  SET status = CASE
                    WHEN NOT EXISTS (SELECT 1 FROM public.purchase_order_lines WHERE po_id = @pid AND received_qty < ordered_qty) THEN 'RECEIVED'
                    ELSE 'PARTIAL' END
                  WHERE po_id = @pid;",
                conn, tx);
            updPo.Parameters.AddWithValue("pid", poId.Value);
            await updPo.ExecuteNonQueryAsync(ct);
        }

        var alerts = await EvaluateAffectedDishesMarginLockedAsync(conn, tx, outletId, touchedStockIds, grnNum, ct);

        await AppendAuditAsync(conn, tx, tenantId, outletId, actorUserId, actorDeviceId, "GRN_RECEIVED", grnNum, new
        {
            grnId, poId, vendorId, vendorInvoiceNo, linesCount = lines.Count, alertsTriggered = alerts.Count
        }, receivedAtUtc, ct);

        await tx.CommitAsync(ct);
        return new GrnReceiptResult(grnId, grnNum, touchedStockIds.Count, alerts, ReplayedFromIdempotency: false);
    }

    public async Task<Guid> DefinePrepRecipeAsync(
        Guid outletId,
        Guid outputSemiFinishedStockItemId,
        string name,
        decimal yieldQty,
        int shelfLifeHours,
        IReadOnlyList<(Guid RawStockItemId, decimal QtyRequired)> ingredients,
        CancellationToken ct = default)
    {
        if (ingredients is null || ingredients.Count == 0)
            throw new ArgumentException("Sub-recipe requires at least one raw ingredient.", nameof(ingredients));

        var recipeId = UuidV7.NewGuid();
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var markSemi = new NpgsqlCommand(
            "UPDATE public.stock_items SET is_semi_finished_prep = TRUE, is_perishable = TRUE WHERE stock_item_id = @sid AND outlet_id = @oid;",
            conn, tx))
        {
            markSemi.Parameters.AddWithValue("sid", outputSemiFinishedStockItemId);
            markSemi.Parameters.AddWithValue("oid", outletId);
            await markSemi.ExecuteNonQueryAsync(ct);
        }

        await using (var insRec = new NpgsqlCommand(
            @"INSERT INTO public.prep_recipes (prep_recipe_id, outlet_id, output_stock_item_id, name, yield_qty, shelf_life_hours, is_active)
              VALUES (@rid, @oid, @out, @nm, @yld, @sl, TRUE);",
            conn, tx))
        {
            insRec.Parameters.AddWithValue("rid", recipeId);
            insRec.Parameters.AddWithValue("oid", outletId);
            insRec.Parameters.AddWithValue("out", outputSemiFinishedStockItemId);
            insRec.Parameters.AddWithValue("nm", name.Trim());
            insRec.Parameters.AddWithValue("yld", yieldQty);
            insRec.Parameters.AddWithValue("sl", shelfLifeHours);
            await insRec.ExecuteNonQueryAsync(ct);
        }

        foreach (var (rawId, qtyReq) in ingredients)
        {
            await using var insIng = new NpgsqlCommand(
                "INSERT INTO public.prep_recipe_ingredients (ingredient_id, prep_recipe_id, raw_stock_item_id, qty_required) VALUES (@iid, @rid, @raw, @q);",
                conn, tx);
            insIng.Parameters.AddWithValue("iid", UuidV7.NewGuid());
            insIng.Parameters.AddWithValue("rid", recipeId);
            insIng.Parameters.AddWithValue("raw", rawId);
            insIng.Parameters.AddWithValue("q", qtyReq);
            await insIng.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return recipeId;
    }

    public async Task<PrepProductionResult> ProducePrepBatchAsync(
        Guid idempotencyKey,
        Guid tenantId,
        Guid outletId,
        Guid prepRecipeId,
        decimal multiplier,
        Guid actorUserId,
        Guid actorDeviceId,
        DateTimeOffset producedAtUtc,
        CancellationToken ct = default)
    {
        if (multiplier <= 0) throw new ArgumentOutOfRangeException(nameof(multiplier));

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var dup = new NpgsqlCommand(
            @"SELECT p.production_batch_id, r.output_stock_item_id, p.output_batch_id, p.produced_qty, p.total_batch_cost_minor, p.expiry_utc
              FROM public.prep_production_batches p
              JOIN public.prep_recipes r ON r.prep_recipe_id = p.prep_recipe_id
              WHERE p.idempotency_key = @ik;",
            conn, tx))
        {
            dup.Parameters.AddWithValue("ik", idempotencyKey);
            await using var dr = await dup.ExecuteReaderAsync(ct);
            if (await dr.ReadAsync(ct))
            {
                var pqty = dr.GetDecimal(3);
                var pcost = dr.GetInt64(4);
                var existing = new PrepProductionResult(dr.GetGuid(0), dr.GetGuid(1), dr.GetGuid(2), pqty, pcost, (long)Math.Round(pcost / pqty, MidpointRounding.AwayFromZero), dr.GetFieldValue<DateTimeOffset>(5), true);
                await dr.CloseAsync();
                await tx.CommitAsync(ct);
                return existing;
            }
        }

        Guid outputStockId;
        decimal yieldQty;
        int shelfHours;
        string recipeName;
        await using (var qRec = new NpgsqlCommand(
            "SELECT output_stock_item_id, yield_qty, shelf_life_hours, name FROM public.prep_recipes WHERE prep_recipe_id = @rid AND outlet_id = @oid;",
            conn, tx))
        {
            qRec.Parameters.AddWithValue("rid", prepRecipeId);
            qRec.Parameters.AddWithValue("oid", outletId);
            await using var r = await qRec.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("PREP_RECIPE_NOT_FOUND");
            outputStockId = r.GetGuid(0);
            yieldQty = r.GetDecimal(1);
            shelfHours = r.GetInt32(2);
            recipeName = r.GetString(3);
        }

        var ingredients = new List<(Guid RawId, decimal QtyReq)>();
        await using (var qIng = new NpgsqlCommand(
            "SELECT raw_stock_item_id, qty_required FROM public.prep_recipe_ingredients WHERE prep_recipe_id = @rid ORDER BY raw_stock_item_id;",
            conn, tx))
        {
            qIng.Parameters.AddWithValue("rid", prepRecipeId);
            await using var r = await qIng.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) ingredients.Add((r.GetGuid(0), r.GetDecimal(1)));
        }

        long totalCostMinor = 0;
        foreach (var (rawId, qtyReq) in ingredients)
        {
            var reqTotal = qtyReq * multiplier;
            totalCostMinor += await DeductStockFefoLockedAsync(conn, tx, outletId, rawId, reqTotal, "PREP_RAW_CONSUMED", recipeName, idempotencyKey, producedAtUtc, ct);
        }

        var producedQty = yieldQty * multiplier;
        var unitCost = (long)Math.Round(totalCostMinor / producedQty, MidpointRounding.AwayFromZero);
        var expiryUtc = producedAtUtc.AddHours(shelfHours);
        var outputBatchId = UuidV7.NewGuid();
        var batchCode = $"PREP-{producedAtUtc:MMddHHmm}";

        await using (var insOutBatch = new NpgsqlCommand(
            @"INSERT INTO public.stock_batches (batch_id, outlet_id, stock_item_id, batch_code, received_qty, remaining_qty, unit_cost_minor, expiry_utc, received_at_utc)
              VALUES (@bid, @oid, @sid, @bc, @qty, @qty, @uc, @exp, @rec);",
            conn, tx))
        {
            insOutBatch.Parameters.AddWithValue("bid", outputBatchId);
            insOutBatch.Parameters.AddWithValue("oid", outletId);
            insOutBatch.Parameters.AddWithValue("sid", outputStockId);
            insOutBatch.Parameters.AddWithValue("bc", batchCode);
            insOutBatch.Parameters.AddWithValue("qty", producedQty);
            insOutBatch.Parameters.AddWithValue("uc", unitCost);
            insOutBatch.Parameters.AddWithValue("exp", expiryUtc.UtcDateTime);
            insOutBatch.Parameters.AddWithValue("rec", producedAtUtc.UtcDateTime);
            await insOutBatch.ExecuteNonQueryAsync(ct);
        }

        await using (var updOut = new NpgsqlCommand(
            "UPDATE public.stock_items SET current_qty = current_qty + @qty, unit_cost_minor = @uc WHERE stock_item_id = @sid;",
            conn, tx))
        {
            updOut.Parameters.AddWithValue("qty", producedQty);
            updOut.Parameters.AddWithValue("uc", unitCost);
            updOut.Parameters.AddWithValue("sid", outputStockId);
            await updOut.ExecuteNonQueryAsync(ct);
        }

        await InsertMovementAsync(conn, tx, outletId, outputStockId, outputBatchId, null, "PREP_BATCH_PRODUCED", producedQty, unitCost, batchCode, DeriveKey(idempotencyKey, outputStockId, outputBatchId), producedAtUtc, ct);

        var prodBatchId = UuidV7.NewGuid();
        await using (var insProd = new NpgsqlCommand(
            @"INSERT INTO public.prep_production_batches
              (production_batch_id, outlet_id, prep_recipe_id, output_batch_id, produced_qty, total_batch_cost_minor, expiry_utc, produced_by_user_id, idempotency_key, produced_at_utc)
              VALUES (@pbid, @oid, @rid, @obid, @qty, @cost, @exp, @uid, @ik, @occ);",
            conn, tx))
        {
            insProd.Parameters.AddWithValue("pbid", prodBatchId);
            insProd.Parameters.AddWithValue("oid", outletId);
            insProd.Parameters.AddWithValue("rid", prepRecipeId);
            insProd.Parameters.AddWithValue("obid", outputBatchId);
            insProd.Parameters.AddWithValue("qty", producedQty);
            insProd.Parameters.AddWithValue("cost", totalCostMinor);
            insProd.Parameters.AddWithValue("exp", expiryUtc.UtcDateTime);
            insProd.Parameters.AddWithValue("uid", actorUserId);
            insProd.Parameters.AddWithValue("ik", idempotencyKey);
            insProd.Parameters.AddWithValue("occ", producedAtUtc.UtcDateTime);
            await insProd.ExecuteNonQueryAsync(ct);
        }

        await AppendAuditAsync(conn, tx, tenantId, outletId, actorUserId, actorDeviceId, "PREP_BATCH_PRODUCED", batchCode, new
        {
            prodBatchId, recipeName, producedQty, unitCost, expiryUtc
        }, producedAtUtc, ct);

        await tx.CommitAsync(ct);
        return new PrepProductionResult(prodBatchId, outputStockId, outputBatchId, producedQty, totalCostMinor, unitCost, expiryUtc, ReplayedFromIdempotency: false);
    }

    public async Task<Guid> CreateInterOutletTransferIndentAsync(
        Guid fromOutletId,
        Guid toOutletId,
        Guid requestedByUserId,
        IReadOnlyList<TransferLineInput> lines,
        CancellationToken ct = default)
    {
        if (fromOutletId == toOutletId) throw new ArgumentException("Source and destination outlets must differ.");
        if (lines is null || lines.Count == 0) throw new ArgumentException("Transfer requires lines.", nameof(lines));

        var txId = UuidV7.NewGuid();
        var txNum = $"XFER-{DateTimeOffset.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        await using (var ins = new NpgsqlCommand(
            @"INSERT INTO public.inter_outlet_transfers (transfer_id, from_outlet_id, to_outlet_id, transfer_number, status, requested_by_user_id)
              VALUES (@tid, @from, @to, @num, 'INDENTED', @uid);",
            conn, tx))
        {
            ins.Parameters.AddWithValue("tid", txId);
            ins.Parameters.AddWithValue("from", fromOutletId);
            ins.Parameters.AddWithValue("to", toOutletId);
            ins.Parameters.AddWithValue("num", txNum);
            ins.Parameters.AddWithValue("uid", requestedByUserId);
            await ins.ExecuteNonQueryAsync(ct);
        }

        foreach (var l in lines)
        {
            await using var insL = new NpgsqlCommand(
                @"INSERT INTO public.inter_outlet_transfer_lines
                  (line_id, transfer_id, from_stock_item_id, to_stock_item_id, sku, item_name, requested_qty, unit_cost_minor)
                  VALUES (@lid, @tid, @fsid, @tsid, @sku, @nm, @rq, @uc);",
                conn, tx);
            insL.Parameters.AddWithValue("lid", UuidV7.NewGuid());
            insL.Parameters.AddWithValue("tid", txId);
            insL.Parameters.AddWithValue("fsid", l.FromStockItemId);
            insL.Parameters.AddWithValue("tsid", l.ToStockItemId);
            insL.Parameters.AddWithValue("sku", l.Sku);
            insL.Parameters.AddWithValue("nm", l.ItemName);
            insL.Parameters.AddWithValue("rq", l.RequestedQty);
            insL.Parameters.AddWithValue("uc", l.UnitCostMinor);
            await insL.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return txId;
    }

    public async Task DispatchInterOutletTransferAsync(
        Guid idempotencyKey,
        Guid transferId,
        Guid dispatchedByUserId,
        DateTimeOffset dispatchedAtUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        Guid fromOutletId;
        string num;
        await using (var q = new NpgsqlCommand(
            "SELECT from_outlet_id, transfer_number, status FROM public.inter_outlet_transfers WHERE transfer_id = @tid FOR UPDATE;",
            conn, tx))
        {
            q.Parameters.AddWithValue("tid", transferId);
            await using var r = await q.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("TRANSFER_NOT_FOUND");
            if (r.GetString(2) != "INDENTED") throw new InvalidOperationException("TRANSFER_ALREADY_DISPATCHED");
            fromOutletId = r.GetGuid(0);
            num = r.GetString(1);
        }

        var lines = new List<(Guid LineId, Guid FromStockId, decimal ReqQty)>();
        await using (var ql = new NpgsqlCommand(
            "SELECT line_id, from_stock_item_id, requested_qty FROM public.inter_outlet_transfer_lines WHERE transfer_id = @tid;",
            conn, tx))
        {
            ql.Parameters.AddWithValue("tid", transferId);
            await using var r = await ql.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) lines.Add((r.GetGuid(0), r.GetGuid(1), r.GetDecimal(2)));
        }

        foreach (var (lid, fsid, rqty) in lines)
        {
            await DeductStockFefoLockedAsync(conn, tx, fromOutletId, fsid, rqty, "TRANSFER_OUT", num, DeriveKey(idempotencyKey, lid, Guid.Empty), dispatchedAtUtc, ct);
            await using var updL = new NpgsqlCommand(
                "UPDATE public.inter_outlet_transfer_lines SET dispatched_qty = @dq WHERE line_id = @lid;", conn, tx);
            updL.Parameters.AddWithValue("dq", rqty);
            updL.Parameters.AddWithValue("lid", lid);
            await updL.ExecuteNonQueryAsync(ct);
        }

        await using (var updT = new NpgsqlCommand(
            "UPDATE public.inter_outlet_transfers SET status = 'DISPATCHED_IN_TRANSIT', dispatched_by_user_id = @uid, dispatched_at_utc = @dt WHERE transfer_id = @tid;",
            conn, tx))
        {
            updT.Parameters.AddWithValue("uid", dispatchedByUserId);
            updT.Parameters.AddWithValue("dt", dispatchedAtUtc.UtcDateTime);
            updT.Parameters.AddWithValue("tid", transferId);
            await updT.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task<TransferReceiptOutcome> ReceiveInterOutletTransferAsync(
        Guid idempotencyKey,
        Guid tenantId,
        Guid transferId,
        Guid receivedByUserId,
        Guid actorDeviceId,
        IReadOnlyDictionary<Guid, (decimal ReceivedQty, string? DiscrepancyReason)> receivedByLineId,
        DateTimeOffset receivedAtUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        Guid toOutletId;
        string num;
        await using (var q = new NpgsqlCommand(
            "SELECT to_outlet_id, transfer_number, status FROM public.inter_outlet_transfers WHERE transfer_id = @tid FOR UPDATE;",
            conn, tx))
        {
            q.Parameters.AddWithValue("tid", transferId);
            await using var r = await q.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("TRANSFER_NOT_FOUND");
            if (r.GetString(2) != "DISPATCHED_IN_TRANSIT") throw new InvalidOperationException("TRANSFER_NOT_IN_TRANSIT");
            toOutletId = r.GetGuid(0);
            num = r.GetString(1);
        }

        var lines = new List<(Guid LineId, Guid ToStockId, decimal DispatchedQty, long UnitCost)>();
        await using (var ql = new NpgsqlCommand(
            "SELECT line_id, to_stock_item_id, dispatched_qty, unit_cost_minor FROM public.inter_outlet_transfer_lines WHERE transfer_id = @tid;",
            conn, tx))
        {
            ql.Parameters.AddWithValue("tid", transferId);
            await using var r = await ql.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) lines.Add((r.GetGuid(0), r.GetGuid(1), r.GetDecimal(2), r.GetInt64(3)));
        }

        decimal totalDisc = 0m;
        foreach (var (lid, toSid, dispQty, uc) in lines)
        {
            receivedByLineId.TryGetValue(lid, out var recInput);
            var recQty = recInput.ReceivedQty;
            var disc = recQty - dispQty;
            totalDisc += Math.Abs(disc);

            var batchId = UuidV7.NewGuid();
            await using (var insBatch = new NpgsqlCommand(
                @"INSERT INTO public.stock_batches (batch_id, outlet_id, stock_item_id, batch_code, received_qty, remaining_qty, unit_cost_minor, received_at_utc)
                  VALUES (@bid, @oid, @sid, @bc, @qty, @qty, @uc, @rec);",
                conn, tx))
            {
                insBatch.Parameters.AddWithValue("bid", batchId);
                insBatch.Parameters.AddWithValue("oid", toOutletId);
                insBatch.Parameters.AddWithValue("sid", toSid);
                insBatch.Parameters.AddWithValue("bc", num);
                insBatch.Parameters.AddWithValue("qty", recQty);
                insBatch.Parameters.AddWithValue("uc", uc);
                insBatch.Parameters.AddWithValue("rec", receivedAtUtc.UtcDateTime);
                await insBatch.ExecuteNonQueryAsync(ct);
            }

            await using (var updS = new NpgsqlCommand(
                "UPDATE public.stock_items SET current_qty = current_qty + @q WHERE stock_item_id = @sid AND outlet_id = @oid;",
                conn, tx))
            {
                updS.Parameters.AddWithValue("q", recQty);
                updS.Parameters.AddWithValue("sid", toSid);
                updS.Parameters.AddWithValue("oid", toOutletId);
                await updS.ExecuteNonQueryAsync(ct);
            }

            await InsertMovementAsync(conn, tx, toOutletId, toSid, batchId, null, "TRANSFER_IN", recQty, uc, num, DeriveKey(idempotencyKey, lid, batchId), receivedAtUtc, ct);

            await using var updL = new NpgsqlCommand(
                "UPDATE public.inter_outlet_transfer_lines SET received_qty = @rq, discrepancy_qty = @dq, discrepancy_reason = @rsn WHERE line_id = @lid;",
                conn, tx);
            updL.Parameters.AddWithValue("rq", recQty);
            updL.Parameters.AddWithValue("dq", disc);
            updL.Parameters.AddWithValue("rsn", (object?)recInput.DiscrepancyReason ?? DBNull.Value);
            updL.Parameters.AddWithValue("lid", lid);
            await updL.ExecuteNonQueryAsync(ct);
        }

        var nextStatus = totalDisc == 0m ? "RECEIVED_EXACT" : "RECEIVED_DISCREPANCY";
        await using (var updT = new NpgsqlCommand(
            "UPDATE public.inter_outlet_transfers SET status = @st, received_by_user_id = @uid, received_at_utc = @dt WHERE transfer_id = @tid;",
            conn, tx))
        {
            updT.Parameters.AddWithValue("st", nextStatus);
            updT.Parameters.AddWithValue("uid", receivedByUserId);
            updT.Parameters.AddWithValue("dt", receivedAtUtc.UtcDateTime);
            updT.Parameters.AddWithValue("tid", transferId);
            await updT.ExecuteNonQueryAsync(ct);
        }

        await AppendAuditAsync(conn, tx, tenantId, toOutletId, receivedByUserId, actorDeviceId,
            totalDisc == 0m ? "INTER_OUTLET_TRANSFER_RECEIVED" : "INTER_OUTLET_TRANSFER_DISCREPANCY",
            num, new { transferId, nextStatus, totalDisc }, receivedAtUtc, ct);

        await tx.CommitAsync(ct);
        return new TransferReceiptOutcome(transferId, num, nextStatus, totalDisc);
    }

    private static async Task<long> DeductStockFefoLockedAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid outletId,
        Guid stockItemId,
        decimal requiredQty,
        string movementType,
        string reason,
        Guid rootKey,
        DateTimeOffset occurredAtUtc,
        CancellationToken ct)
    {
        decimal currentQty;
        long fallbackCost;
        await using (var sel = new NpgsqlCommand(
            "SELECT current_qty, unit_cost_minor FROM public.stock_items WHERE outlet_id = @oid AND stock_item_id = @sid FOR UPDATE;",
            conn, tx))
        {
            sel.Parameters.AddWithValue("oid", outletId);
            sel.Parameters.AddWithValue("sid", stockItemId);
            await using var r = await sel.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("STOCK_ITEM_MISSING");
            currentQty = r.GetDecimal(0);
            fallbackCost = r.GetInt64(1);
        }

        if (currentQty < requiredQty)
            throw new InvalidOperationException($"INSUFFICIENT_STOCK: Item '{stockItemId}' has {currentQty} < required {requiredQty}.");

        var batches = new List<(Guid BatchId, decimal Remaining, long Cost)>();
        await using (var bCmd = new NpgsqlCommand(
            "SELECT batch_id, remaining_qty, unit_cost_minor FROM public.stock_batches WHERE stock_item_id = @sid AND remaining_qty > 0 ORDER BY expiry_utc ASC NULLS LAST, received_at_utc ASC FOR UPDATE;",
            conn, tx))
        {
            bCmd.Parameters.AddWithValue("sid", stockItemId);
            await using var r = await bCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) batches.Add((r.GetGuid(0), r.GetDecimal(1), r.GetInt64(2)));
        }

        var rem = requiredQty;
        long consumedCost = 0;
        foreach (var (bid, bRem, bCost) in batches)
        {
            if (rem <= 0) break;
            var take = Math.Min(bRem, rem);
            await using var updB = new NpgsqlCommand("UPDATE public.stock_batches SET remaining_qty = remaining_qty - @t WHERE batch_id = @bid;", conn, tx);
            updB.Parameters.AddWithValue("t", take);
            updB.Parameters.AddWithValue("bid", bid);
            await updB.ExecuteNonQueryAsync(ct);

            var batchCost = bCost > 0 ? bCost : fallbackCost;
            consumedCost += (long)Math.Round(take * batchCost, MidpointRounding.AwayFromZero);
            await InsertMovementAsync(conn, tx, outletId, stockItemId, bid, null, movementType, -take, batchCost, reason, DeriveKey(rootKey, stockItemId, bid), occurredAtUtc, ct);
            rem -= take;
        }

        await using (var updS = new NpgsqlCommand("UPDATE public.stock_items SET current_qty = current_qty - @req WHERE stock_item_id = @sid;", conn, tx))
        {
            updS.Parameters.AddWithValue("req", requiredQty);
            updS.Parameters.AddWithValue("sid", stockItemId);
            await updS.ExecuteNonQueryAsync(ct);
        }

        return consumedCost;
    }

    private static async Task<IReadOnlyList<DishMarginAlertRecord>> EvaluateAffectedDishesMarginLockedAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid outletId,
        HashSet<Guid> touchedStockIds,
        string triggerSource,
        CancellationToken ct)
    {
        var alerts = new List<DishMarginAlertRecord>();
        if (touchedStockIds.Count == 0) return alerts;

        var dishes = new List<(Guid ItemId, string Name, long SellPrice, int TargetMarginBps, long FoodCost)>();
        await using (var q = new NpgsqlCommand(
            @"SELECT m.item_id, m.name_guest_lang, m.base_price_minor, m.target_margin_bps,
                     COALESCE(SUM(b.quantity_base_units * s.unit_cost_minor), 0)::bigint AS food_cost
              FROM public.menu_items m
              JOIN public.menu_boms b ON b.menu_item_id = m.item_id
              JOIN public.stock_items s ON s.stock_item_id = b.stock_item_id
              WHERE m.outlet_id = @oid
                AND m.item_id IN (SELECT menu_item_id FROM public.menu_boms WHERE stock_item_id = ANY(@sids))
              GROUP BY m.item_id, m.name_guest_lang, m.base_price_minor, m.target_margin_bps;",
            conn, tx))
        {
            q.Parameters.AddWithValue("oid", outletId);
            q.Parameters.AddWithValue("sids", touchedStockIds.ToArray());
            await using var r = await q.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                dishes.Add((r.GetGuid(0), r.GetString(1), r.GetInt64(2), r.GetInt32(3), r.GetInt64(4)));
            }
        }

        foreach (var (itemId, name, sellPrice, targetBps, foodCost) in dishes)
        {
            if (sellPrice <= 0) continue;
            var actualMarginBps = (int)Math.Round(((decimal)(sellPrice - foodCost) / sellPrice) * 10_000m, MidpointRounding.AwayFromZero);
            if (actualMarginBps < targetBps)
            {
                var aid = UuidV7.NewGuid();
                await using var ins = new NpgsqlCommand(
                    @"INSERT INTO public.dish_margin_alerts
                      (alert_id, outlet_id, menu_item_id, food_cost_minor, sell_price_minor, actual_margin_bps, target_margin_bps, trigger_source)
                      VALUES (@aid, @oid, @iid, @fc, @sp, @am, @tm, @src);",
                    conn, tx);
                ins.Parameters.AddWithValue("aid", aid);
                ins.Parameters.AddWithValue("oid", outletId);
                ins.Parameters.AddWithValue("iid", itemId);
                ins.Parameters.AddWithValue("fc", foodCost);
                ins.Parameters.AddWithValue("sp", sellPrice);
                ins.Parameters.AddWithValue("am", actualMarginBps);
                ins.Parameters.AddWithValue("tm", targetBps);
                ins.Parameters.AddWithValue("src", triggerSource);
                await ins.ExecuteNonQueryAsync(ct);
                alerts.Add(new DishMarginAlertRecord(aid, itemId, name, foodCost, sellPrice, actualMarginBps, targetBps));
            }
        }

        return alerts;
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
        cmd.Parameters.AddWithValue("occ", occurredAtUtc.UtcDateTime);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task AppendAuditAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid tenantId, Guid outletId, Guid actorUserId, Guid actorDeviceId,
        string action, string resourceId, object details, DateTimeOffset occurredAtUtc, CancellationToken ct)
    {
        await using var aud = new NpgsqlCommand(
            @"INSERT INTO public.audit_events
              (event_id, tenant_id, outlet_id, actor_user_id, actor_device_id, action, resource_type, resource_id, details_json, occurred_at_utc)
              VALUES (@eid, @tid, @oid, @uid, @did, @act, 'InventoryProcurement', @rid, @det::jsonb, @occ);",
            conn, tx);
        aud.Parameters.AddWithValue("eid", UuidV7.NewGuid());
        aud.Parameters.AddWithValue("tid", tenantId);
        aud.Parameters.AddWithValue("oid", outletId);
        aud.Parameters.AddWithValue("uid", actorUserId);
        aud.Parameters.AddWithValue("did", actorDeviceId);
        aud.Parameters.AddWithValue("act", action);
        aud.Parameters.AddWithValue("rid", resourceId);
        aud.Parameters.AddWithValue("det", JsonSerializer.Serialize(details));
        aud.Parameters.AddWithValue("occ", occurredAtUtc.UtcDateTime);
        await aud.ExecuteNonQueryAsync(ct);
    }

    private static Guid DeriveKey(Guid rootKey, Guid a, Guid b)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{rootKey:N}:{a:N}:{b:N}"));
        Span<byte> bytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(bytes);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }
}
