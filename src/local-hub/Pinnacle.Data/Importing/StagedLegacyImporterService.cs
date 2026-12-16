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
using Npgsql;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;

namespace Pinnacle.Data.Importing;

public enum ImportDomain
{
    Menu = 1,
    Customers = 2,
    Stock = 3,
    OpeningKhataBalances = 4,
    Employees = 5,
    Suppliers = 6
}

public sealed record ImportValidationError(int LineNumber, string ErrorCode, string Detail);

public sealed record ImportDryRunResult(
    bool Allowed,
    int HttpStatus,
    Guid? ImportBatchId,
    ImportDomain Domain,
    int ValidRowCount,
    int ErrorCount,
    IReadOnlyList<ImportValidationError> Errors,
    bool CanCommit);

public sealed record ImportCommitOutcome(bool Committed, int HttpStatus, string Code, Guid ImportBatchId, int RowsInserted);

public sealed record ImportRollbackOutcome(bool RolledBack, int HttpStatus, Guid ImportBatchId, int RowsDeleted);

public sealed record BulkMenuRowPatch(
    string Sku,
    string? Name = null,
    string? Category = null,
    long? PriceMinor = null,
    int? TaxRateBps = null,
    string? HsnSacCode = null,
    string? DietaryTag = null,
    IReadOnlyList<string>? Allergens = null,
    string? KitchenStation = null,
    bool? IsAvailable = null);

public sealed record BulkMenuOperationOutcome(
    bool Allowed,
    int HttpStatus,
    string Code,
    Guid? ImportBatchId,
    int AffectedRows,
    IReadOnlyList<ImportValidationError> Errors);

/// <summary>
/// Step 5.3 Owner-Only Staged CSV/Excel-TSV Legacy Migration Importer &amp; Bulk Menu Upload/Download/Edit/Remove Service.
/// </summary>
public sealed class StagedLegacyImporterService
{
    private readonly string _connectionString;
    private readonly Dictionary<Guid, (Guid OutletId, ImportDomain Domain, List<string[]> Rows, List<MenuBulkRow> MenuRows, bool Valid)> _stagedBatches = new();

    public StagedLegacyImporterService(string connectionString) => _connectionString = connectionString;

    public async Task ApplyImporterMigrationsAsync(string migrationsDir, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        foreach (var f in new[] { "001_OutletCoreSchema.sql", "015_ImportBatches.sql", "016_BulkMenuColumns.sql" })
        {
            var sql = await File.ReadAllTextAsync(Path.Combine(migrationsDir, f), ct);
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    public async Task<ImportDryRunResult> DryRunStageCsvAsync(
        AuthorizationSubject actor,
        Guid outletId,
        ImportDomain domain,
        string csvOrTsvContent,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        if (actor.Role != StaffRole.Owner)
        {
            return new ImportDryRunResult(false, 403, null, domain, 0, 1, [new(0, "OWNER_ONLY_IMPORT", "Legacy bulk import requires Owner role.")], false);
        }

        var rbac = RbacPolicyEngine.Evaluate(actor, outletId, Permissions.CatalogWrite, utcNow);
        if (!rbac.Allowed)
        {
            return new ImportDryRunResult(false, 403, null, domain, 0, 1, [new(0, rbac.DenialCode ?? "FORBIDDEN", rbac.Message ?? "Denied")], false);
        }

        var validRows = new List<string[]>();
        var validMenuRows = new List<MenuBulkRow>();
        var errors = new List<ImportValidationError>();

        if (domain == ImportDomain.Menu)
        {
            var parsedMenu = MenuBulkCsvCodec.ParseMenuSpreadsheet(csvOrTsvContent);
            validMenuRows.AddRange(parsedMenu.ValidRows);
            errors.AddRange(parsedMenu.Errors);
            foreach (var r in parsedMenu.ValidRows)
            {
                validRows.Add([r.Sku, r.Name, r.PriceMinor.ToString(CultureInfo.InvariantCulture), r.DietaryTag]);
            }
        }
        else
        {
            var lines = csvOrTsvContent.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            char sep = lines.Length > 0 && lines[0].Contains('\t') ? '\t' : ',';

            for (int idx = 0; idx < lines.Length; idx++)
            {
                if (idx == 0) continue; // header
                var cols = MenuBulkCsvCodec.ParseDelimitedLine(lines[idx], sep).ToArray();
                int lineNo = idx + 1;

                if (cols.Length < 3)
                {
                    errors.Add(new(lineNo, "TOO_FEW_COLUMNS", "Expected at least 3 columns."));
                    continue;
                }

                var key = cols[0].Trim();
                if (string.IsNullOrWhiteSpace(key) || !seenKeys.Add(key))
                {
                    errors.Add(new(lineNo, "DUPLICATE_OR_EMPTY_KEY", $"Key '{key}' missing or duplicated in import batch."));
                    continue;
                }

                switch (domain)
                {
                    case ImportDomain.Customers:
                        if (!long.TryParse(cols[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pts) || pts < 0)
                            errors.Add(new(lineNo, "INVALID_POINTS", "Loyalty points must be non-negative."));
                        else validRows.Add(cols);
                        break;
                    case ImportDomain.Stock:
                        if (cols.Length < 4 || !decimal.TryParse(cols[3].Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var qty) || qty < 0)
                            errors.Add(new(lineNo, "INVALID_STOCK_QTY", "Quantity on hand must be >= 0."));
                        else validRows.Add(cols);
                        break;
                    case ImportDomain.OpeningKhataBalances:
                        if (!long.TryParse(cols[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bal) || bal < 0)
                            errors.Add(new(lineNo, "INVALID_KHATA_BALANCE", "Opening Khata balance must be >= 0."));
                        else validRows.Add(cols);
                        break;
                    case ImportDomain.Employees:
                    case ImportDomain.Suppliers:
                        validRows.Add(cols);
                        break;
                }
            }
        }

        var batchId = UuidV7.NewGuid();
        bool passed = errors.Count == 0 && (domain == ImportDomain.Menu ? validMenuRows.Count > 0 : validRows.Count > 0);
        _stagedBatches[batchId] = (outletId, domain, validRows, validMenuRows, passed);

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.import_batches (
                import_batch_id, outlet_id, domain, status, valid_rows, error_rows, initiated_by_owner_id)
            VALUES (@bid, @oid, @dom, @st, @val, @err, @uid);
            """,
            conn);
        cmd.Parameters.AddWithValue("bid", batchId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("dom", domain.ToString());
        cmd.Parameters.AddWithValue("st", passed ? "DRY_RUN_PASSED" : "DRY_RUN_FAILED");
        cmd.Parameters.AddWithValue("val", validRows.Count);
        cmd.Parameters.AddWithValue("err", errors.Count);
        cmd.Parameters.AddWithValue("uid", actor.UserId);
        await cmd.ExecuteNonQueryAsync(ct);

        return new ImportDryRunResult(true, passed ? 200 : 422, batchId, domain, validRows.Count, errors.Count, errors, passed);
    }

    public async Task<ImportCommitOutcome> CommitBatchAsync(
        AuthorizationSubject actor,
        Guid outletId,
        Guid importBatchId,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        if (actor.Role != StaffRole.Owner)
        {
            return new ImportCommitOutcome(false, 403, "OWNER_ONLY_IMPORT", importBatchId, 0);
        }

        if (!_stagedBatches.TryGetValue(importBatchId, out var staged) || staged.OutletId != outletId || !staged.Valid)
        {
            return new ImportCommitOutcome(false, 400, "DRY_RUN_FAILED_OR_NOT_FOUND", importBatchId, 0);
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        int count = 0;
        if (staged.Domain == ImportDomain.Menu)
        {
            foreach (var row in staged.MenuRows)
            {
                count += await UpsertImportedMenuRowAsync(conn, tx, outletId, importBatchId, row, utcNow, ct);
            }
        }
        else
        {
            foreach (var c in staged.Rows)
            {
                count += await InsertDomainRowAsync(conn, tx, outletId, importBatchId, staged.Domain, c, ct);
            }
        }

        await using (var upd = new NpgsqlCommand(
            "UPDATE public.import_batches SET status = 'COMMITTED', committed_at_utc = @now WHERE import_batch_id = @bid;", conn, tx))
        {
            upd.Parameters.AddWithValue("bid", importBatchId);
            upd.Parameters.AddWithValue("now", utcNow);
            await upd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new ImportCommitOutcome(true, 200, "IMPORT_COMMITTED", importBatchId, count);
    }

    public async Task<ImportRollbackOutcome> RollbackBatchAtomicallyAsync(
        AuthorizationSubject actor,
        Guid outletId,
        Guid importBatchId,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        if (actor.Role != StaffRole.Owner)
        {
            return new ImportRollbackOutcome(false, 403, importBatchId, 0);
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        int deleted = 0;
        foreach (var table in new[]
        {
            "imported_menu_records",
            "imported_customer_records",
            "imported_stock_records",
            "imported_khata_opening_records",
            "imported_employee_records",
            "imported_supplier_records"
        })
        {
            await using var delCmd = new NpgsqlCommand($"DELETE FROM public.{table} WHERE outlet_id = @oid AND import_batch_id = @bid;", conn, tx);
            delCmd.Parameters.AddWithValue("oid", outletId);
            delCmd.Parameters.AddWithValue("bid", importBatchId);
            deleted += await delCmd.ExecuteNonQueryAsync(ct);
        }

        await using (var updCmd = new NpgsqlCommand(
            "UPDATE public.import_batches SET status = 'ROLLED_BACK', rolled_back_at_utc = @now WHERE import_batch_id = @bid AND outlet_id = @oid;", conn, tx))
        {
            updCmd.Parameters.AddWithValue("bid", importBatchId);
            updCmd.Parameters.AddWithValue("oid", outletId);
            updCmd.Parameters.AddWithValue("now", utcNow);
            await updCmd.ExecuteNonQueryAsync(ct);
        }

        await using (var aCmd = new NpgsqlCommand(
            """
            INSERT INTO public.audit_events (
                event_id, tenant_id, outlet_id, actor_user_id, actor_device_id,
                action, resource_type, resource_id, details_json, occurred_at_utc)
            VALUES (@eid, @tid, @oid, @uid, @did, 'IMPORT_BATCH_ROLLED_BACK', 'import_batch', @bid, @det::jsonb, @ts);
            """,
            conn,
            tx))
        {
            aCmd.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            aCmd.Parameters.AddWithValue("tid", actor.TenantId);
            aCmd.Parameters.AddWithValue("oid", outletId);
            aCmd.Parameters.AddWithValue("uid", actor.UserId);
            aCmd.Parameters.AddWithValue("did", Guid.Empty);
            aCmd.Parameters.AddWithValue("bid", importBatchId.ToString());
            aCmd.Parameters.AddWithValue("det", $"{{\"rows_deleted\":{deleted}}}");
            aCmd.Parameters.AddWithValue("ts", utcNow);
            await aCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new ImportRollbackOutcome(true, 200, importBatchId, deleted);
    }

    public async Task<(bool Allowed, int HttpStatus, string CsvContent, int RowCount)> ExportMenuCsvAsync(
        AuthorizationSubject actor,
        Guid outletId,
        DateTimeOffset utcNow,
        bool includeUtf8Bom = true,
        CancellationToken ct = default)
    {
        var rbac = RbacPolicyEngine.Evaluate(actor, outletId, Permissions.CatalogRead, utcNow);
        if (!rbac.Allowed)
        {
            return (false, 403, string.Empty, 0);
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new NpgsqlCommand(
            """
            SELECT record_id, sku, name, category, price_minor, tax_rate_bps, hsn_sac_code, dietary_tag, allergens_csv, kitchen_station, is_available
            FROM public.imported_menu_records
            WHERE outlet_id = @oid
            ORDER BY category, name, sku;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);

        var rows = new List<MenuBulkRow>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var allergensCsv = reader.GetString(8);
            var allergens = string.IsNullOrWhiteSpace(allergensCsv)
                ? Array.Empty<string>()
                : allergensCsv.Split([';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            rows.Add(new MenuBulkRow(
                Sku: reader.GetString(1),
                Name: reader.GetString(2),
                Category: reader.GetString(3),
                PriceMinor: reader.GetInt64(4),
                TaxRateBps: reader.GetInt32(5),
                HsnSacCode: reader.GetString(6),
                DietaryTag: reader.GetString(7),
                Allergens: allergens,
                KitchenStation: reader.GetString(9),
                IsAvailable: reader.GetBoolean(10),
                ItemId: reader.GetGuid(0)));
        }

        return (true, 200, MenuBulkCsvCodec.FormatMenuCsv(rows, includeUtf8Bom), rows.Count);
    }

    public async Task<BulkMenuOperationOutcome> BulkUpsertMenuCsvAsync(
        AuthorizationSubject actor,
        Guid outletId,
        string csvOrTsvContent,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        var dry = await DryRunStageCsvAsync(actor, outletId, ImportDomain.Menu, csvOrTsvContent, utcNow, ct);
        if (!dry.Allowed || !dry.CanCommit || !dry.ImportBatchId.HasValue)
        {
            return new BulkMenuOperationOutcome(dry.Allowed, dry.HttpStatus, dry.CanCommit ? "DENIED" : "VALIDATION_FAILED", dry.ImportBatchId, 0, dry.Errors);
        }

        var commit = await CommitBatchAsync(actor, outletId, dry.ImportBatchId.Value, utcNow, ct);
        return new BulkMenuOperationOutcome(commit.Committed, commit.HttpStatus, commit.Code, dry.ImportBatchId, commit.RowsInserted, []);
    }

    public async Task<BulkMenuOperationOutcome> BulkEditImportedMenuAsync(
        AuthorizationSubject actor,
        Guid outletId,
        IReadOnlyList<BulkMenuRowPatch> patches,
        decimal? priceAdjustPercent,
        long? priceAdjustMinor,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        if (actor.Role != StaffRole.Owner)
        {
            return new BulkMenuOperationOutcome(false, 403, "OWNER_ONLY_BULK_EDIT", null, 0, [new(0, "OWNER_ONLY_BULK_EDIT", "Bulk menu edits require Owner role.")]);
        }

        var rbac = RbacPolicyEngine.Evaluate(actor, outletId, Permissions.CatalogWrite, utcNow);
        if (!rbac.Allowed)
        {
            return new BulkMenuOperationOutcome(false, 403, rbac.DenialCode ?? "FORBIDDEN", null, 0, [new(0, rbac.DenialCode ?? "FORBIDDEN", rbac.Message ?? "Denied")]);
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        int updated = 0;
        foreach (var p in patches)
        {
            if (string.IsNullOrWhiteSpace(p.Sku)) continue;
            if (p.PriceMinor is < 0)
            {
                await tx.RollbackAsync(ct);
                return new BulkMenuOperationOutcome(true, 422, "INVALID_MENU_PRICE", null, 0, [new(0, "INVALID_MENU_PRICE", $"Price must be non-negative for SKU '{p.Sku}'.")]);
            }

            await using var cmd = new NpgsqlCommand(
                """
                UPDATE public.imported_menu_records
                SET name = COALESCE(@name, name),
                    category = COALESCE(@cat, category),
                    price_minor = GREATEST(0, ROUND(COALESCE(@pm, price_minor) * (1.0 + COALESCE(@pct, 0.0) / 100.0))::bigint + COALESCE(@delta, 0)),
                    tax_rate_bps = COALESCE(@tax, tax_rate_bps),
                    hsn_sac_code = COALESCE(@hsn, hsn_sac_code),
                    dietary_tag = COALESCE(@diet, dietary_tag),
                    allergens_csv = COALESCE(@alg, allergens_csv),
                    kitchen_station = COALESCE(@st, kitchen_station),
                    is_available = COALESCE(@avail, is_available),
                    updated_at_utc = @now
                WHERE outlet_id = @oid AND LOWER(sku) = LOWER(@sku);
                """,
                conn,
                tx);
            cmd.Parameters.AddWithValue("name", (object?)p.Name ?? DBNull.Value);
            cmd.Parameters.AddWithValue("cat", (object?)p.Category ?? DBNull.Value);
            cmd.Parameters.AddWithValue("pm", (object?)p.PriceMinor ?? DBNull.Value);
            cmd.Parameters.AddWithValue("pct", (object?)priceAdjustPercent ?? DBNull.Value);
            cmd.Parameters.AddWithValue("delta", (object?)priceAdjustMinor ?? DBNull.Value);
            cmd.Parameters.AddWithValue("tax", (object?)p.TaxRateBps ?? DBNull.Value);
            cmd.Parameters.AddWithValue("hsn", (object?)p.HsnSacCode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("diet", (object?)p.DietaryTag ?? DBNull.Value);
            cmd.Parameters.AddWithValue("alg", p.Allergens is not null ? string.Join(';', p.Allergens) : DBNull.Value);
            cmd.Parameters.AddWithValue("st", (object?)p.KitchenStation ?? DBNull.Value);
            cmd.Parameters.AddWithValue("avail", (object?)p.IsAvailable ?? DBNull.Value);
            cmd.Parameters.AddWithValue("now", utcNow);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("sku", p.Sku.Trim());
            updated += await cmd.ExecuteNonQueryAsync(ct);
        }

        await WriteAuditAsync(conn, tx, actor, outletId, "BULK_MENU_EDITED", "imported_menu_records", outletId.ToString(), $"{{\"rows_updated\":{updated}}}", utcNow, ct);
        await tx.CommitAsync(ct);
        return new BulkMenuOperationOutcome(true, 200, "BULK_MENU_EDITED", null, updated, []);
    }

    public async Task<BulkMenuOperationOutcome> BulkRemoveImportedMenuAsync(
        AuthorizationSubject actor,
        Guid outletId,
        IReadOnlyList<string> skus,
        bool removeAllForOutlet,
        DateTimeOffset utcNow,
        CancellationToken ct = default)
    {
        if (actor.Role != StaffRole.Owner)
        {
            return new BulkMenuOperationOutcome(false, 403, "OWNER_ONLY_BULK_REMOVE", null, 0, [new(0, "OWNER_ONLY_BULK_REMOVE", "Bulk menu removal requires Owner role.")]);
        }

        var rbac = RbacPolicyEngine.Evaluate(actor, outletId, Permissions.CatalogWrite, utcNow);
        if (!rbac.Allowed)
        {
            return new BulkMenuOperationOutcome(false, 403, rbac.DenialCode ?? "FORBIDDEN", null, 0, [new(0, rbac.DenialCode ?? "FORBIDDEN", rbac.Message ?? "Denied")]);
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        int deleted;
        if (removeAllForOutlet)
        {
            await using var cmd = new NpgsqlCommand("DELETE FROM public.imported_menu_records WHERE outlet_id = @oid;", conn, tx);
            cmd.Parameters.AddWithValue("oid", outletId);
            deleted = await cmd.ExecuteNonQueryAsync(ct);
        }
        else
        {
            var normalized = skus.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim().ToLowerInvariant()).Distinct().ToArray();
            if (normalized.Length == 0)
            {
                await tx.RollbackAsync(ct);
                return new BulkMenuOperationOutcome(true, 200, "NO_SKUS_SPECIFIED", null, 0, []);
            }

            await using var cmd = new NpgsqlCommand("DELETE FROM public.imported_menu_records WHERE outlet_id = @oid AND LOWER(sku) = ANY(@skus);", conn, tx);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("skus", normalized);
            deleted = await cmd.ExecuteNonQueryAsync(ct);
        }

        await WriteAuditAsync(conn, tx, actor, outletId, "BULK_MENU_REMOVED", "imported_menu_records", outletId.ToString(), $"{{\"rows_deleted\":{deleted},\"cleared_all\":{removeAllForOutlet.ToString().ToLowerInvariant()}}}", utcNow, ct);
        await tx.CommitAsync(ct);
        return new BulkMenuOperationOutcome(true, 200, "BULK_MENU_REMOVED", null, deleted, []);
    }

    private static async Task<int> UpsertImportedMenuRowAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid outletId,
        Guid batchId,
        MenuBulkRow row,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        var recId = row.ItemId ?? UuidV7.NewGuid();
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.imported_menu_records (
                record_id, outlet_id, import_batch_id, sku, name, price_minor, dietary_tag,
                category, tax_rate_bps, hsn_sac_code, allergens_csv, kitchen_station, is_available, updated_at_utc)
            VALUES (@id, @oid, @bid, @sku, @name, @pm, @diet, @cat, @tax, @hsn, @alg, @st, @avail, @now)
            ON CONFLICT (outlet_id, sku) DO UPDATE SET
                import_batch_id = EXCLUDED.import_batch_id,
                name = EXCLUDED.name,
                price_minor = EXCLUDED.price_minor,
                dietary_tag = EXCLUDED.dietary_tag,
                category = EXCLUDED.category,
                tax_rate_bps = EXCLUDED.tax_rate_bps,
                hsn_sac_code = EXCLUDED.hsn_sac_code,
                allergens_csv = EXCLUDED.allergens_csv,
                kitchen_station = EXCLUDED.kitchen_station,
                is_available = EXCLUDED.is_available,
                updated_at_utc = EXCLUDED.updated_at_utc;
            """,
            conn,
            tx);
        cmd.Parameters.AddWithValue("id", recId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("bid", batchId);
        cmd.Parameters.AddWithValue("sku", row.Sku);
        cmd.Parameters.AddWithValue("name", row.Name);
        cmd.Parameters.AddWithValue("pm", row.PriceMinor);
        cmd.Parameters.AddWithValue("diet", row.DietaryTag);
        cmd.Parameters.AddWithValue("cat", row.Category);
        cmd.Parameters.AddWithValue("tax", row.TaxRateBps);
        cmd.Parameters.AddWithValue("hsn", row.HsnSacCode);
        cmd.Parameters.AddWithValue("alg", string.Join(';', row.Allergens));
        cmd.Parameters.AddWithValue("st", row.KitchenStation);
        cmd.Parameters.AddWithValue("avail", row.IsAvailable);
        cmd.Parameters.AddWithValue("now", utcNow);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task WriteAuditAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        AuthorizationSubject actor,
        Guid outletId,
        string action,
        string resourceType,
        string resourceId,
        string detailsJson,
        DateTimeOffset utcNow,
        CancellationToken ct)
    {
        await using var aCmd = new NpgsqlCommand(
            """
            INSERT INTO public.audit_events (
                event_id, tenant_id, outlet_id, actor_user_id, actor_device_id,
                action, resource_type, resource_id, details_json, occurred_at_utc)
            VALUES (@eid, @tid, @oid, @uid, @did, @act, @rt, @rid, @det::jsonb, @ts);
            """,
            conn,
            tx);
        aCmd.Parameters.AddWithValue("eid", UuidV7.NewGuid());
        aCmd.Parameters.AddWithValue("tid", actor.TenantId);
        aCmd.Parameters.AddWithValue("oid", outletId);
        aCmd.Parameters.AddWithValue("uid", actor.UserId);
        aCmd.Parameters.AddWithValue("did", Guid.Empty);
        aCmd.Parameters.AddWithValue("act", action);
        aCmd.Parameters.AddWithValue("rt", resourceType);
        aCmd.Parameters.AddWithValue("rid", resourceId);
        aCmd.Parameters.AddWithValue("det", detailsJson);
        aCmd.Parameters.AddWithValue("ts", utcNow);
        await aCmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<int> InsertDomainRowAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid outletId,
        Guid batchId,
        ImportDomain domain,
        string[] cols,
        CancellationToken ct)
    {
        var recId = UuidV7.NewGuid();
        var cmd = domain switch
        {
            ImportDomain.Menu => new NpgsqlCommand(
                "INSERT INTO public.imported_menu_records (record_id, outlet_id, import_batch_id, sku, name, price_minor, dietary_tag) VALUES (@id, @oid, @bid, @c0, @c1, @c2, @c3);",
                conn, tx)
            {
                Parameters = { new("id", recId), new("oid", outletId), new("bid", batchId), new("c0", cols[0].Trim()), new("c1", cols[1].Trim()), new("c2", long.Parse(cols[2].Trim(), CultureInfo.InvariantCulture)), new("c3", cols[3].Trim()) }
            },
            ImportDomain.Customers => new NpgsqlCommand(
                "INSERT INTO public.imported_customer_records (record_id, outlet_id, import_batch_id, customer_code, display_name, loyalty_points) VALUES (@id, @oid, @bid, @c0, @c1, @c2);",
                conn, tx)
            {
                Parameters = { new("id", recId), new("oid", outletId), new("bid", batchId), new("c0", cols[0].Trim()), new("c1", cols[1].Trim()), new("c2", long.Parse(cols[2].Trim(), CultureInfo.InvariantCulture)) }
            },
            ImportDomain.Stock => new NpgsqlCommand(
                "INSERT INTO public.imported_stock_records (record_id, outlet_id, import_batch_id, ingredient_code, name, unit, qty_on_hand) VALUES (@id, @oid, @bid, @c0, @c1, @c2, @c3);",
                conn, tx)
            {
                Parameters = { new("id", recId), new("oid", outletId), new("bid", batchId), new("c0", cols[0].Trim()), new("c1", cols[1].Trim()), new("c2", cols[2].Trim()), new("c3", decimal.Parse(cols[3].Trim(), CultureInfo.InvariantCulture)) }
            },
            ImportDomain.OpeningKhataBalances => new NpgsqlCommand(
                "INSERT INTO public.imported_khata_opening_records (record_id, outlet_id, import_batch_id, customer_code, opening_balance_minor) VALUES (@id, @oid, @bid, @c0, @c1);",
                conn, tx)
            {
                Parameters = { new("id", recId), new("oid", outletId), new("bid", batchId), new("c0", cols[0].Trim()), new("c1", long.Parse(cols[1].Trim(), CultureInfo.InvariantCulture)) }
            },
            ImportDomain.Employees => new NpgsqlCommand(
                "INSERT INTO public.imported_employee_records (record_id, outlet_id, import_batch_id, emp_code, display_name, role_name) VALUES (@id, @oid, @bid, @c0, @c1, @c2);",
                conn, tx)
            {
                Parameters = { new("id", recId), new("oid", outletId), new("bid", batchId), new("c0", cols[0].Trim()), new("c1", cols[1].Trim()), new("c2", cols[2].Trim()) }
            },
            ImportDomain.Suppliers => new NpgsqlCommand(
                "INSERT INTO public.imported_supplier_records (record_id, outlet_id, import_batch_id, supplier_code, name, tax_ref) VALUES (@id, @oid, @bid, @c0, @c1, @c2);",
                conn, tx)
            {
                Parameters = { new("id", recId), new("oid", outletId), new("bid", batchId), new("c0", cols[0].Trim()), new("c1", cols[1].Trim()), new("c2", cols[2].Trim()) }
            },
            _ => throw new ArgumentOutOfRangeException(nameof(domain))
        };

        await using (cmd)
        {
            return await cmd.ExecuteNonQueryAsync(ct);
        }
    }
}
