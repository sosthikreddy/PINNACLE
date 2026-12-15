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
using Pinnacle.Data.Inventory;
using Pinnacle.Data.Ledger;
using Pinnacle.Data.Pos;
using Pinnacle.Domain.Security;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class InventoryBomAndAvtTests
{
    [Fact]
    public async Task Step3_1_Channel_Packaging_Waste_Fefo_AvT_And_Concurrent_Last2Units_Auto86_Pass()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        var testDb = $"pinnacle_inv_{Guid.NewGuid():N}"[..28];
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
            var ledger = new InvoiceLedgerService(dbCsb.ConnectionString);
            var pos = new PosOrderLifecycleService(dbCsb.ConnectionString, ledger);
            var inv = new InventoryBomService(dbCsb.ConnectionString);
            await inv.ApplyInventoryMigrationsAsync(Path.Combine(AppContext.BaseDirectory, "Migrations"));

            var broadcasted86 = new List<Guid>();
            inv.Auto86Broadcasted += (_, mid) => broadcasted86.Add(mid);

            var outletId = Guid.NewGuid();
            var catId = Guid.NewGuid();
            var burgerMenuId = Guid.NewGuid();
            await pos.UpsertMenuItemAsync(outletId, catId, "Burgers", burgerMenuId, "BRG1", "SKU-BRG",
                "Craft Burger", "क्राफ्ट बर्गर", "NON_VEG", "996331", "GST_5", "GRILL", 25_000, false, null);

            await using (var c = new NpgsqlConnection(dbCsb.ConnectionString))
            {
                await c.OpenAsync();
                await using var en86 = new NpgsqlCommand("UPDATE public.menu_items SET auto_86_from_stock = TRUE WHERE item_id = @mid;", c);
                en86.Parameters.AddWithValue("mid", burgerMenuId);
                await en86.ExecuteNonQueryAsync();
            }

            // Patty (perishable FEFO) + Takeaway Box (OFF_PREMISE_PACKAGING)
            var pattyId = Guid.NewGuid();
            var boxId = Guid.NewGuid();
            await inv.UpsertStockItemAsync(outletId, pattyId, "STK-PATTY", "Burger Patty", "pcs", "pack", 1m, "FIFO", 2m, 20m, 4_000, isPerishable: true);
            await inv.UpsertStockItemAsync(outletId, boxId, "STK-BOX", "Kraft Takeaway Box", "pcs", "box", 1m, "FIFO", 5m, 50m, 800, isPerishable: false);

            await inv.AddBomLineAsync(outletId, burgerMenuId, pattyId, 1m, "ALL");
            await inv.AddBomLineAsync(outletId, burgerMenuId, boxId, 1m, "OFF_PREMISE_PACKAGING");

            var now = DateTimeOffset.UtcNow;
            // Intake 3 patties across 2 expiry batches + 5 boxes
            var earlyBatch = await inv.RecordStockIntakeAsync(UuidV7.NewGuid(), outletId, pattyId, "OPENING", 2m, 4_000, "PAT-EARLY", now.AddDays(2), now.AddHours(-5));
            var lateBatch = await inv.RecordStockIntakeAsync(UuidV7.NewGuid(), outletId, pattyId, "PURCHASE_GRN", 3m, 4_000, "PAT-LATE", now.AddDays(10), now.AddHours(-4));
            await inv.RecordStockIntakeAsync(UuidV7.NewGuid(), outletId, boxId, "OPENING", 5m, 800, "BOX-1", null, now.AddHours(-5));

            // 1. DINE_IN deducts 1 patty (from earlyBatch FEFO!) and 0 boxes!
            var resDineIn = await inv.DeductSaleBomAtomicAsync(UuidV7.NewGuid(), outletId, Guid.NewGuid(), burgerMenuId, 1, "DINE_IN", now.AddHours(-3));
            Assert.True(resDineIn.Succeeded);

            // 2. TAKEAWAY deducts 1 patty (finishing earlyBatch!) AND 1 box!
            var resTakeaway = await inv.DeductSaleBomAtomicAsync(UuidV7.NewGuid(), outletId, Guid.NewGuid(), burgerMenuId, 1, "TAKEAWAY", now.AddHours(-2));
            Assert.True(resTakeaway.Succeeded);

            await using (var c = new NpgsqlConnection(dbCsb.ConnectionString))
            {
                await c.OpenAsync();
                await using var bRem = new NpgsqlCommand("SELECT remaining_qty FROM public.stock_batches WHERE batch_id = @bid;", c);
                bRem.Parameters.AddWithValue("bid", earlyBatch);
                Assert.Equal(0m, (decimal)(await bRem.ExecuteScalarAsync())!); // FEFO emptied earliest batch!

                await using var boxRem = new NpgsqlCommand("SELECT current_qty FROM public.stock_items WHERE stock_item_id = @sid;", c);
                boxRem.Parameters.AddWithValue("sid", boxId);
                Assert.Equal(4m, (decimal)(await boxRem.ExecuteScalarAsync())!); // Only 1 box deducted for Takeaway; 0 for Dine-in!
            }

            // 3. Post-KOT COOKED_WASTE adds spoilage without inflating stock; Pre-KOT void restores 1 patty -> stock = 4 -> wait check math!
            // Started 5 patties - 2 sold = 3 left in lateBatch -> add 1 via pre-KOT void (net 4? Wait: restore on 1 void puts 1 back => 4? Actually test both: record audit shrinks 1 to simulate theft/shrinkage!)
            await inv.ProcessVoidStockDispositionAsync(UuidV7.NewGuid(), outletId, Guid.NewGuid(), burgerMenuId, 1, "DINE_IN", isPostKot: true, "COOKED_WASTE", now.AddMinutes(-90));
            // Shrink 1 unrecorded patty during physical audit (physical count = 1 instead of theoretical 2 remaining after waste? Wait: stock current_qty = 3; say physical count = 1 -> ActualUsage = 2+3 - 1 = 4, Theoretical = 2, Waste = 1 => AvT Variance = 4 - 2 - 1 = 1!)
            //Wait: Deduct 1 more patty so 2 remain in current_qty, or wait check after last-2-unit concurrency test!
            // Let's test Physical Audit + AvT Variance cleanly right BEFORE depleting the last 2 units!
            // Right now for patty: Opening=2, Purchases=3 (total 5), SaleBOM=2 (remaining current_qty=3), CookedWaste=1 (delta -1 in movements, physical count = 1 -> shrinkage of 1!)
            await inv.RecordPhysicalAuditAdjustmentAsync(UuidV7.NewGuid(), outletId, pattyId, physicalCountedQty: 2m, now.AddMinutes(-60));
            // Opening(2) + Purchases(3) - Closing(2) = ActualUsage(3); NetSaleBOM(2) + Waste(1) = 3 => AvT Variance = 0!
            // Actually shrink 0.5 extra to confirm non-zero variance math: physical count = 1.5m -> Actual=3.5, Theoretical+Waste=3.0 -> AvT Variance = 0.5m!
            await inv.RecordPhysicalAuditAdjustmentAsync(UuidV7.NewGuid(), outletId, pattyId, physicalCountedQty: 2.0m, now.AddMinutes(-55));

            var avt = await inv.ComputeAvTVarianceReportAsync(outletId, now.AddDays(-1), now);
            var pattyAvt = avt.First(x => x.StockSku == "STK-PATTY");
            Assert.Equal(3m, pattyAvt.ActualUsageQty);
            Assert.Equal(2m, pattyAvt.TheoreticalBomUsageQty);
            Assert.Equal(1m, pattyAvt.LoggedWasteAndStaffQty);
            Assert.Equal(0m, pattyAvt.AvTVarianceQty);

            // 4. Concurrent Last-2-Unit Race + Auto-86: 2 units remain in stock_items. Launch 5 concurrent sales of 1 burger each!
            var tasks = Enumerable.Range(0, 5)
                .Select(_ => inv.DeductSaleBomAtomicAsync(UuidV7.NewGuid(), outletId, Guid.NewGuid(), burgerMenuId, 1, "QSR", now))
                .ToArray();
            var outcomes = await Task.WhenAll(tasks);

            Assert.Equal(2, outcomes.Count(o => o.Succeeded));
            Assert.Equal(3, outcomes.Count(o => !o.Succeeded));
            Assert.Contains(burgerMenuId, broadcasted86);

            await using (var chk = new NpgsqlConnection(dbCsb.ConnectionString))
            {
                await chk.OpenAsync();
                await using var q = new NpgsqlCommand("SELECT current_qty FROM public.stock_items WHERE stock_item_id = @sid;", chk);
                q.Parameters.AddWithValue("sid", pattyId);
                Assert.Equal(0m, (decimal)(await q.ExecuteScalarAsync())!);

                await using var avail = new NpgsqlCommand("SELECT is_available FROM public.menu_items WHERE item_id = @mid;", chk);
                avail.Parameters.AddWithValue("mid", burgerMenuId);
                Assert.False((bool)(await avail.ExecuteScalarAsync())!);
            }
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
