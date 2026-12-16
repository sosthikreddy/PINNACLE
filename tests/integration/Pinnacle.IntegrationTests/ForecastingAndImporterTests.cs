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
using Pinnacle.Data.Importing;
using Pinnacle.Domain.Analytics;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class ForecastingAndImporterTests
{
    [Fact]
    public async Task Step5_3_OfflineZeroPiiForecast_And_StagedCsvDryRunAbortCommitRollback_Pass()
    {
        // 1. Offline Zero-PII 7-Day Forecast (zero external network calls)
        var asOf = new DateOnly(2026, 12, 15);
        var history = new List<DailyItemSalesAggregate>();
        for (int i = 28; i >= 1; i--)
        {
            var dt = asOf.AddDays(-i);
            decimal qty = dt.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 60m : 30m;
            int covers = dt.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 120 : 60;
            history.Add(new DailyItemSalesAggregate("Butter Naan", dt, qty, covers));
        }

        var forecast = OfflineForecastingEngine.Generate7DayForecast(
            asOf,
            history,
            [new IngredientBomRatio("Butter Naan", "Refined Flour", "kg", 0.150m, 10.000m)]);

        Assert.True(forecast.ExecutedCompletelyOfflineZeroPii);
        Assert.Equal(7, forecast.PrepPlan.Count);
        Assert.Single(forecast.SuggestedPurchaseOrders);
        Assert.True(forecast.SuggestedPurchaseOrders[0].SuggestedOrderQty > 0m);
        Assert.Equal(7, forecast.StaffingPlan.Count);

        // 2. Staged Importer Dry-Run Abort, Multi-Domain Commit, and Atomic import_batch_id Rollback against PG16
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var testDb = $"pinnacle_imp_{Guid.NewGuid():N}"[..26];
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
            var importer = new StagedLegacyImporterService(dbCsb.ConnectionString);
            await importer.ApplyImporterMigrationsAsync(Path.Combine(AppContext.BaseDirectory, "Migrations"));

            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var owner = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, Guid.NewGuid(), tenantId, StaffRole.Owner, new HashSet<Guid> { outletId }, new HashSet<string>());
            var now = DateTimeOffset.UtcNow;

            // Pre-existing baseline menu item (must NEVER be touched by subsequent batch rollback)
            await using (var bc = new NpgsqlConnection(dbCsb.ConnectionString))
            {
                await bc.OpenAsync();
                await using var bCmd = new NpgsqlCommand(
                    "INSERT INTO public.imported_menu_records (record_id, outlet_id, import_batch_id, sku, name, price_minor, dietary_tag) VALUES (@id, @oid, NULL, 'BASE-01', 'Baseline Item', 10000, 'VEG');",
                    bc);
                bCmd.Parameters.AddWithValue("id", Guid.NewGuid());
                bCmd.Parameters.AddWithValue("oid", outletId);
                await bCmd.ExecuteNonQueryAsync();
            }

            // A) Bad CSV fails Dry-Run Sandbox (duplicate key & negative price) -> Commit aborted cleanly (0 inserted)
            var badMenuCsv = "sku,name,price_minor,dietary_tag\nSKU-1,Dosa,-500,VEG\nSKU-1,Duplicate,10000,VEG";
            var badDry = await importer.DryRunStageCsvAsync(owner, outletId, ImportDomain.Menu, badMenuCsv, now);
            Assert.False(badDry.CanCommit);
            Assert.Equal(2, badDry.ErrorCount);
            var abortedCommit = await importer.CommitBatchAsync(owner, outletId, badDry.ImportBatchId!.Value, now);
            Assert.False(abortedCommit.Committed);

            // B) Clean Menu, Stock & Opening Khata CSV commits cleanly -> atomic rollback removes batch rows while keeping BASE-01!
            var cleanMenuCsv = "sku,name,price_minor,dietary_tag\nIMP-01,Paneer Lababdar,32000,VEG\nIMP-02,Dal Makhani,28000,VEG";
            var dryMenu = await importer.DryRunStageCsvAsync(owner, outletId, ImportDomain.Menu, cleanMenuCsv, now);
            Assert.True(dryMenu.CanCommit);
            var comMenu = await importer.CommitBatchAsync(owner, outletId, dryMenu.ImportBatchId!.Value, now);
            Assert.True(comMenu.Committed);
            Assert.Equal(2, comMenu.RowsInserted);

            // Verify 3 menu rows exist (1 baseline + 2 imported)
            await using (var qc = new NpgsqlConnection(dbCsb.ConnectionString))
            {
                await qc.OpenAsync();
                await using var cnt1 = new NpgsqlCommand("SELECT COUNT(*)::int FROM public.imported_menu_records WHERE outlet_id = @oid;", qc);
                cnt1.Parameters.AddWithValue("oid", outletId);
                Assert.Equal(3, (int)(await cnt1.ExecuteScalarAsync())!);
            }

            // Atomic Rollback by import_batch_id deletes ONLY IMP-01 & IMP-02, preserves BASE-01, writes audit event!
            var rb = await importer.RollbackBatchAtomicallyAsync(owner, outletId, dryMenu.ImportBatchId!.Value, now.AddMinutes(1));
            Assert.True(rb.RolledBack);
            Assert.Equal(2, rb.RowsDeleted);

            await using (var qc2 = new NpgsqlConnection(dbCsb.ConnectionString))
            {
                await qc2.OpenAsync();
                await using var cnt2 = new NpgsqlCommand("SELECT COUNT(*)::int FROM public.imported_menu_records WHERE outlet_id = @oid;", qc2);
                cnt2.Parameters.AddWithValue("oid", outletId);
                Assert.Equal(1, (int)(await cnt2.ExecuteScalarAsync())!);

                await using var ac = new NpgsqlCommand("SELECT COUNT(*)::int FROM public.audit_events WHERE outlet_id = @oid AND action = 'IMPORT_BATCH_ROLLED_BACK';", qc2);
                ac.Parameters.AddWithValue("oid", outletId);
                Assert.Equal(1, (int)(await ac.ExecuteScalarAsync())!);
            }

            // Also verify Excel-TSV Suppliers domain commits cleanly
            var supplierTsv = "supplier_code\tname\ttax_ref\nSUP-1\tFresh Farms\t27AAAFF1234A1Z1";
            var drySup = await importer.DryRunStageCsvAsync(owner, outletId, ImportDomain.Suppliers, supplierTsv, now);
            Assert.True(drySup.CanCommit);
            var comSup = await importer.CommitBatchAsync(owner, outletId, drySup.ImportBatchId!.Value, now);
            Assert.True(comSup.Committed);

            // C) Owner Bulk Menu Upsert, Download CSV, Bulk Edit (+10% & category), and Bulk Remove against PG16
            var richMenuCsv = "sku,name,category,price_major,tax_rate_percent,dietary_tag,allergens,kitchen_station,is_available\n"
                + "PAN-01,Smoked Paneer Tikka,Starters,350.00,5,VEG,CONTAINS_DAIRY,Tandoor,true\n"
                + "BIR-02,\"Hyderabadi Biryani, Special\",Mains,400.00,5,NON_VEG,,Handi,true";
            var bulkUpsert = await importer.BulkUpsertMenuCsvAsync(owner, outletId, richMenuCsv, now);
            Assert.True(bulkUpsert.Allowed);
            Assert.Equal(2, bulkUpsert.AffectedRows);

            var downloaded = await importer.ExportMenuCsvAsync(owner, outletId, now);
            Assert.True(downloaded.Allowed);
            Assert.Contains("PAN-01", downloaded.CsvContent);
            Assert.Contains("\"Hyderabadi Biryani, Special\"", downloaded.CsvContent);

            var edited = await importer.BulkEditImportedMenuAsync(
                owner,
                outletId,
                [new BulkMenuRowPatch("PAN-01", Category: "Grill"), new BulkMenuRowPatch("BIR-02", IsAvailable: false)],
                priceAdjustPercent: 10m,
                priceAdjustMinor: null,
                now);
            Assert.True(edited.Allowed);
            Assert.Equal(2, edited.AffectedRows);

            var downloadedEdited = await importer.ExportMenuCsvAsync(owner, outletId, now);
            Assert.Contains("PAN-01,Smoked Paneer Tikka,Grill,385.00,38500", downloadedEdited.CsvContent);

            var removed = await importer.BulkRemoveImportedMenuAsync(owner, outletId, ["BIR-02"], removeAllForOutlet: false, now);
            Assert.True(removed.Allowed);
            Assert.Equal(1, removed.AffectedRows);
            var afterRemove = await importer.ExportMenuCsvAsync(owner, outletId, now);
            Assert.Contains("PAN-01", afterRemove.CsvContent);
            Assert.DoesNotContain("BIR-02", afterRemove.CsvContent);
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
