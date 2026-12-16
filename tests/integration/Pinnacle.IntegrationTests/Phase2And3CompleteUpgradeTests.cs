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
using System.Text;
using Npgsql;
using Pinnacle.Data.Aggregators;
using Pinnacle.Data.Attendance;
using Pinnacle.Data.Customers;
using Pinnacle.Data.EBills;
using Pinnacle.Data.Inventory;
using Pinnacle.Data.Khata;
using Pinnacle.Data.Ledger;
using Pinnacle.Data.Migrations;
using Pinnacle.Data.Orders;
using Pinnacle.Data.Pos;
using Pinnacle.Data.Reporting;
using Pinnacle.Data.Security;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.Domain.Tax;
using Pinnacle.Hal.Contracts;
using Xunit;

namespace Pinnacle.IntegrationTests;

public sealed class Phase2And3CompleteUpgradeTests
{
    private sealed class FixedScaleStub : IWeighingScale
    {
        private readonly decimal _grams;
        public FixedScaleStub(decimal grams) => _grams = grams;
        public Task<decimal> ReadWeightGramsAsync(CancellationToken ct = default) => Task.FromResult(_grams);
    }

    private static async Task<(string MaintConn, string DbName, string DbConn)> CreateIsolatedDbAsync()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");
        var dbName = $"pinnacle_ph23_{Guid.NewGuid():N}"[..29];
        var maintCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = "postgres" };
        var dbCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = dbName };

        await using (var conn = new NpgsqlConnection(maintCsb.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{dbName}\";", conn);
            await cmd.ExecuteNonQueryAsync();
        }

        await OutletSchemaBootstrapper.ApplyAllOutletMigrationsAsync(
            dbCsb.ConnectionString,
            Path.Combine(LocateRepoRoot(), "src", "local-hub", "Pinnacle.Data", "Migrations"));

        return (maintCsb.ConnectionString, dbName, dbCsb.ConnectionString);
    }

    private static async Task DropDbAsync(string maintConn, string dbName)
    {
        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection(maintConn);
        await conn.OpenAsync();
        await using (var term = new NpgsqlCommand(
            "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @db AND pid <> pg_backend_pid();",
            conn))
        {
            term.Parameters.AddWithValue("db", dbName);
            await term.ExecuteNonQueryAsync();
        }
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{dbName}\";", conn);
        await drop.ExecuteNonQueryAsync();
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Pinnacle.sln"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Pinnacle.sln");
    }

    private static async Task<(Guid CatId, Guid ItemId)> SeedCategoryAndItemAsync(
        string connStr, Guid outletId, string sku, string name, long priceMinor, bool available = true)
    {
        var catId = UuidV7.NewGuid();
        var itemId = UuidV7.NewGuid();
        await using var conn = new NpgsqlConnection(connStr);
        await conn.OpenAsync();
        await using (var c = new NpgsqlCommand(
            "INSERT INTO public.menu_categories (category_id, outlet_id, name_guest_lang, name_kitchen_lang) VALUES (@cid, @oid, 'Mains', 'Mains') ON CONFLICT DO NOTHING;",
            conn))
        {
            c.Parameters.AddWithValue("cid", catId);
            c.Parameters.AddWithValue("oid", outletId);
            await c.ExecuteNonQueryAsync();
        }
        await using (var m = new NpgsqlCommand(
            """
            INSERT INTO public.menu_items (
                item_id, outlet_id, category_id, short_code, sku, name_guest_lang, name_kitchen_lang,
                dietary_type, tax_group_id, hsn_sac_code, kitchen_station_id, base_price_minor, is_available)
            VALUES (@iid, @oid, @cid, @sc, @sku, @nm, @nm, 'VEG', 'GST_5', '996331', 'Tandoor', @pr, @av);
            """,
            conn))
        {
            m.Parameters.AddWithValue("iid", itemId);
            m.Parameters.AddWithValue("oid", outletId);
            m.Parameters.AddWithValue("cid", catId);
            m.Parameters.AddWithValue("sc", sku[..Math.Min(6, sku.Length)]);
            m.Parameters.AddWithValue("sku", sku);
            m.Parameters.AddWithValue("nm", name);
            m.Parameters.AddWithValue("pr", priceMinor);
            m.Parameters.AddWithValue("av", available);
            await m.ExecuteNonQueryAsync();
        }
        return (catId, itemId);
    }

    [Fact]
    public async Task Phase2_PricingDepth_Procurement_PrepBatches_And_Transfers_Verify_Fefo_And_MarginAlerts()
    {
        var (maintConn, dbName, connStr) = await CreateIsolatedDbAsync();
        try
        {
            var tenantId = UuidV7.NewGuid();
            var outletA = UuidV7.NewGuid();
            var outletB = UuidV7.NewGuid();
            var managerId = UuidV7.NewGuid();
            var deviceId = UuidV7.NewGuid();
            var manager = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, managerId, tenantId, StaffRole.Manager, new HashSet<Guid> { outletA }, new HashSet<string>());
            var now = DateTimeOffset.UtcNow;

            var invBom = new InventoryBomService(connStr);
            var pricing = new MenuPricingDepthService(connStr, new FixedScaleStub(1250m)); // 1.25 KG
            var proc = new ProcurementAndPrepService(connStr);

            // Seed stock items & BOM recipes for Paneer Tikka + Combo + Base Gravy prep
            var rawPaneerA = UuidV7.NewGuid();
            var rawTomatoA = UuidV7.NewGuid();
            var semiGravyA = UuidV7.NewGuid();
            var paneerB = UuidV7.NewGuid();
            await invBom.UpsertStockItemAsync(outletA, rawPaneerA, "STK-PAN", "Paneer", "GM", "KG", 1000m, "WEIGHTED_AVG", 500, 2000, 35, true);
            await invBom.UpsertStockItemAsync(outletA, rawTomatoA, "STK-TOM", "Tomato Puree", "GM", "KG", 1000m, "WEIGHTED_AVG", 500, 2000, 10, true);
            await invBom.UpsertStockItemAsync(outletA, semiGravyA, "PREP-GRV", "Makhani Base Gravy", "GM", "KG", 1000m, "WEIGHTED_AVG", 200, 1000, 15, true);
            await invBom.UpsertStockItemAsync(outletB, paneerB, "STK-PAN", "Paneer", "GM", "KG", 1000m, "WEIGHTED_AVG", 500, 2000, 35, true);

            // Initial GRN batch via Vendor + PO (1 KG = 1000 GM, INR 300/KG = 30,000 minor/KG => 30 minor/GM)
            var vendor = await proc.UpsertVendorAsync(outletA, "Fresh Dairy Co", "29AAAAA0000A1Z5", "9876543210", "supply@fresh.test");
            var po = await proc.CreatePurchaseOrderAsync(outletA, vendor.VendorId, managerId, [new PoLineInput(rawPaneerA, 1m, 30_000)]);
            var grn1 = await proc.ReceiveGrnAsync(UuidV7.NewGuid(), tenantId, outletA, vendor.VendorId, po.PoId, "CH-001", managerId, deviceId,
                [
                    new GrnLineInput(rawPaneerA, 1m, 1m, 1m, 30_000, "B-PAN-1", now.AddDays(5), null),
                    new GrnLineInput(rawTomatoA, 1m, 1m, 1m, 10_000, "B-TOM-1", now.AddDays(5), null)
                ], now);
            Assert.Equal(2, grn1.BatchesCreated);

            // Menu items + BOM + Combo Builder (#6)
            var (_, paneerDishId) = await SeedCategoryAndItemAsync(connStr, outletA, "PAN-01", "Paneer Tikka", 30_000);
            var (_, fishScaleDishId) = await SeedCategoryAndItemAsync(connStr, outletA, "FSH-KG", "Fresh catch Fish/KG", 120_000);
            var (_, specialDrinkId) = await SeedCategoryAndItemAsync(connStr, outletA, "DRK-OPEN", "Chef Custom Elixir", 50_000);

            await invBom.AddBomLineAsync(outletA, paneerDishId, rawPaneerA, 200m);

            var comboId = await pricing.CreateComboWithGroupsAsync(outletA, "Executive Thali", 39_900,
                [new ComboGroupInput("Main Curry", 1, 1, [(paneerDishId, 2_500)])]);
            await using var comboConn = new NpgsqlConnection(connStr);
            await comboConn.OpenAsync();
            var groupId = (Guid)(await new NpgsqlCommand($"SELECT combo_group_id FROM public.combo_groups WHERE combo_id = '{comboId:D}';", comboConn).ExecuteScalarAsync())!;
            var comboOrderId = UuidV7.NewGuid();
            await new NpgsqlCommand($"INSERT INTO public.pos_orders (order_id, outlet_id, order_number, channel, status) VALUES ('{comboOrderId:D}', '{outletA:D}', 'ORD-CMB1', 'DINE_IN', 'OPEN');", comboConn).ExecuteNonQueryAsync();
            var comboTotal = await pricing.FulfillComboSelectionAndDeductBomsAsync(
                UuidV7.NewGuid(), outletA, comboOrderId, comboId,
                new Dictionary<Guid, IReadOnlyList<Guid>> { [groupId] = [paneerDishId] },
                "DINE_IN", invBom, now);
            Assert.Equal(42_400, comboTotal);

            // Channel pricing, Happy Hour schedule, Live scale read & Audited open price (#6)
            await pricing.UpsertChannelPriceAsync(outletA, paneerDishId, "SWIGGY", 36_000, true);
            await pricing.UpsertMenuScheduleAsync(outletA, "Happy Hour 20%", TimeSpan.Zero, new TimeSpan(23, 59, 59), 127, 2000, [paneerDishId]);
            var resolvedPromo = await pricing.ResolveEffectivePriceAsync(tenantId, outletA, paneerDishId, "SWIGGY", now, 1m);
            Assert.Equal(28_800, resolvedPromo.EffectiveUnitPriceMinor);
            Assert.Equal("Happy Hour 20%", resolvedPromo.AppliedScheduleName);

            await pricing.ConfigureWeightOrOpenPriceAsync(outletA, fishScaleDishId, true, "KG", false, 6500);
            var resolvedScale = await pricing.ResolveEffectivePriceAsync(tenantId, outletA, fishScaleDishId, "DINE_IN", now, 1m, readFromScale: true);
            Assert.True(resolvedScale.UsedScaleWeight);
            Assert.Equal(1.25m, resolvedScale.QuantityOrWeight);
            Assert.Equal(150_000, resolvedScale.ComputedLineTotalMinor);

            await pricing.ConfigureWeightOrOpenPriceAsync(outletA, specialDrinkId, false, "EA", true, 6500);
            var resolvedOpen = await pricing.ResolveEffectivePriceAsync(tenantId, outletA, specialDrinkId, "DINE_IN", now, 1m, openPriceOverrideMinor: 75_000, actorForOpenPrice: manager, openPriceReason: "Custom aged reserve pour");
            Assert.True(resolvedOpen.UsedOpenPrice);
            Assert.Equal(75_000, resolvedOpen.EffectiveUnitPriceMinor);

            // Price spike on GRN (INR 1,100/KG => 110 minor/GM -> 22,000 cost vs 30,000 sell = 26.7% margin < 65% target)
            var grnSpike = await proc.ReceiveGrnAsync(UuidV7.NewGuid(), tenantId, outletA, vendor.VendorId, null, "CH-SPIKE", managerId, deviceId,
                [new GrnLineInput(rawPaneerA, 0.5m, 0.5m, 0.5m, 110_000, "B-PAN-SPIKE", now.AddDays(10), "Summer milk shortage")], now);
            Assert.NotEmpty(grnSpike.TriggeredMarginAlerts);
            Assert.Contains(grnSpike.TriggeredMarginAlerts, a => a.MenuItemId == paneerDishId);

            // Sub-recipe / Prep Production Batch deducts raw FEFO & mints short-shelf-life batch (#9)
            var prepRecId = await proc.DefinePrepRecipeAsync(outletA, semiGravyA, "Makhani Base", 500m, 48, [(rawTomatoA, 400m)]);
            var prepBatch = await proc.ProducePrepBatchAsync(UuidV7.NewGuid(), tenantId, outletA, prepRecId, 1m, managerId, deviceId, now);
            Assert.Equal(500m, prepBatch.ProducedQty);
            Assert.Equal(48, (int)Math.Round((prepBatch.ExpiryUtc - now).TotalHours));

            // Inter-Outlet Transfer Indent -> Dispatch (TRANSFER_OUT) -> Discrepancy Receipt (TRANSFER_IN) (#10)
            var xferId = await proc.CreateInterOutletTransferIndentAsync(outletA, outletB, managerId,
                [new TransferLineInput(rawPaneerA, paneerB, "STK-PAN", "Paneer", 100m, 110)]);
            await proc.DispatchInterOutletTransferAsync(UuidV7.NewGuid(), xferId, managerId, now);
            await using var chkConn = new NpgsqlConnection(connStr);
            await chkConn.OpenAsync();
            Guid xferLineId;
            await using (var q = new NpgsqlCommand("SELECT line_id FROM public.inter_outlet_transfer_lines WHERE transfer_id = @tid;", chkConn))
            {
                q.Parameters.AddWithValue("tid", xferId);
                xferLineId = (Guid)(await q.ExecuteScalarAsync())!;
            }
            var rxOutcome = await proc.ReceiveInterOutletTransferAsync(UuidV7.NewGuid(), tenantId, xferId, managerId, deviceId,
                new Dictionary<Guid, (decimal, string?)> { [xferLineId] = (92m, "Transit shrinkage 8g") }, now);
            Assert.Equal("RECEIVED_DISCREPANCY", rxOutcome.Status);
            Assert.Equal(8m, rxOutcome.TotalDiscrepancyQty);
        }
        finally
        {
            await DropDbAsync(maintConn, dbName);
        }
    }

    [Fact]
    public async Task Phase2_And_Phase3_Invariants_B2bGst_ExpoThrottle_Growth_Prepaid_Sandbox_And_ManagerCaps()
    {
        var (maintConn, dbName, connStr) = await CreateIsolatedDbAsync();
        try
        {
            var tenantId = UuidV7.NewGuid();
            var outletId = UuidV7.NewGuid();
            var managerId = UuidV7.NewGuid();
            var cashierId = UuidV7.NewGuid();
            var deviceId = UuidV7.NewGuid();
            var now = DateTimeOffset.UtcNow;

            var hmacKey = RandomNumberGenerator.GetBytes(32);
            var pepper = SHA256.HashData(Encoding.UTF8.GetBytes("test-pepper"));
            var piiKey = SHA256.HashData(Encoding.UTF8.GetBytes("test-pii"));

            var ledger = new InvoiceLedgerService(connStr);
            var pos = new PosOrderLifecycleService(connStr, ledger);
            var khata = new KhataLedgerService(connStr);
            var crm = new CustomerCrmAndLoyaltyService(connStr, pepper, piiKey);
            var ebills = new EBillService(connStr, hmacKey);
            var gstBridge = new GstAccountingBridgeService(connStr);
            var ownerPulse = new OwnerPulseAndRemoteApprovalService(connStr, hmacKey);
            var expoThrottle = new KitchenExpoAndThrottleService(connStr);
            var growth = new GrowthEngagementService(connStr);
            var directPrepaid = new DirectOrderingAndPrepaidService(connStr);
            var attendance = new AttendanceShiftService(connStr, hmacKey);

            // Seed open shift, menu items, table & aggregator
            var shiftId = await pos.OpenShiftAsync(outletId, deviceId, cashierId, 10_000);
            var (_, itemAvailId) = await SeedCategoryAndItemAsync(connStr, outletId, "BRY-01", "Awadhi Biryani", 40_000, available: true);
            var (_, item86Id) = await SeedCategoryAndItemAsync(connStr, outletId, "GUL-86", "Sold Out Gulab Jamun", 15_000, available: false);
            var tableId = UuidV7.NewGuid();
            await pos.CreateTableAsync(outletId, tableId, "T-07", "Main Dining", 4);

            // 1. B2B GSTIN immutable bill + Accounting exports (#11)
            await using var conn = new NpgsqlConnection(connStr);
            await conn.OpenAsync();
            var ordB2bId = UuidV7.NewGuid();
            await using (var cmd = new NpgsqlCommand(
                "INSERT INTO public.pos_orders (order_id, outlet_id, order_number, table_id, channel, status) VALUES (@oid, @out, 'ORD-B2B', @tid, 'DINE_IN', 'OPEN');",
                conn))
            {
                cmd.Parameters.AddWithValue("oid", ordB2bId);
                cmd.Parameters.AddWithValue("out", outletId);
                cmd.Parameters.AddWithValue("tid", tableId);
                await cmd.ExecuteNonQueryAsync();
            }
            var taxRule = new TaxRuleGroup("GST-5", false, [new TaxComponentRule("CGST", "CGST", 250), new TaxComponentRule("SGST", "SGST", 250)]);
            var b2bInv = await ledger.IssueClosedInvoiceAsync(new IssueInvoiceRequest(
                tenantId, outletId, ordB2bId, shiftId, cashierId, deviceId, "INV", "IN-GST-DPDP", "INR",
                [new TaxCalculationLineInput("Corporate Platter", "996331", 2, 50_000, 0, false, taxRule)],
                new B2bGstinDetails("29ABCDE1234F1Z5", "Acme Corp Pvt Ltd")), default);

            // Trigger must preserve invoice immutability
            await Assert.ThrowsAsync<PostgresException>(async () =>
            {
                await using var mut = new NpgsqlCommand("UPDATE public.invoices SET grand_total_minor = 1 WHERE invoice_id = @iid;", conn);
                mut.Parameters.AddWithValue("iid", b2bInv.InvoiceId);
                await mut.ExecuteNonQueryAsync();
            });

            var tallyXml = await gstBridge.ExportTallyPrimeXmlAsync(outletId, now.AddDays(-1), now.AddDays(1));
            var zohoCsv = await gstBridge.ExportZohoBooksCsvAsync(outletId, now.AddDays(-1), now.AddDays(1));
            var gstr1 = await gstBridge.BuildGstr1SummaryAsync(outletId, now.AddDays(-1), now.AddDays(1));
            Assert.Contains("<ENVELOPE>", tallyXml);
            Assert.Contains(b2bInv.InvoiceNumber, zohoCsv);
            Assert.Single(gstr1.B2bSection4A);
            Assert.Equal("29ABCDE1234F1Z5", gstr1.B2bSection4A[0].Gstin);

            // 2. Owner Mobile Pulse & One-Tap Remote Approvals (#12)
            var pulse = await ownerPulse.GetLivePulseAsync(outletId);
            Assert.Equal(b2bInv.GrandTotalMinor, pulse.GrossSalesMinor);
            var req = await ownerPulse.CreateRequestAsync(tenantId, outletId, "POST_KOT_VOID", Permissions.OrderVoidPostKot, cashierId, "Cashier", ordB2bId, null, 25_000, 0, "Guest dropped plate", now);
            var mgrSub = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, managerId, tenantId, StaffRole.Manager, new HashSet<Guid> { outletId }, new HashSet<string>());
            var resolved = await ownerPulse.ResolveRequestAsync(outletId, req.ApprovalId, mgrSub, approve: true, now);
            Assert.Equal("APPROVED", resolved.Status);
            Assert.NotNull(resolved.IssuedTicket);

            // 3. Kitchen Expo Course Pacing & Load Throttling (#13 & #14)
            var expoOrder = UuidV7.NewGuid();
            await using (var cmd = new NpgsqlCommand(
                "INSERT INTO public.pos_orders (order_id, outlet_id, order_number, table_id, channel, status) VALUES (@oid, @out, 'ORD-EXP', @tid, 'DINE_IN', 'OPEN');",
                conn))
            {
                cmd.Parameters.AddWithValue("oid", expoOrder);
                cmd.Parameters.AddWithValue("out", outletId);
                cmd.Parameters.AddWithValue("tid", tableId);
                await cmd.ExecuteNonQueryAsync();
            }
            var expoPlan = await expoThrottle.RegisterCoursePacingPlanAsync(outletId, expoOrder, "T-07", 2, 600, 180, now);
            Assert.Equal("HOLDING_FAST_ITEMS", expoPlan.PacingStatus);
            Assert.Equal(420, expoPlan.SecondsUntilFastRelease);
            var releasedFast = await expoThrottle.EvaluateAndReleaseHeldFastItemsAsync(outletId, now.AddSeconds(430));
            Assert.Single(releasedFast);
            var readyTray = await expoThrottle.MarkOrderTrayReadyForWaiterAsync(tenantId, outletId, expoOrder, managerId, deviceId, now.AddSeconds(500));
            Assert.Equal("READY_FOR_PICKUP", readyTray.PacingStatus);

            var agg = new AggregatorGatewayService(connStr);
            await agg.ConfigureAggregatorAsync(outletId, "SWIGGY", DataBoundaryMode.ModeD_OptInFullAndLoyaltySync, true);
            await expoThrottle.ConfigureStationThrottleAsync(new KitchenStationThrottleConfig(outletId, "Tandoor", MaxPendingKots: 1, ExtraPrepMinutes: 20, AutoThrottleAggregators: true));
            for (int i = 0; i < 2; i++)
            {
                await using var k = new NpgsqlCommand(
                    "INSERT INTO public.kitchen_tickets (kot_id, outlet_id, order_id, station_id, kot_number, lines_snapshot_json, status) VALUES (@kid, @out, @ord, 'Tandoor', @num, '[]'::jsonb, 'FIRED');",
                    conn);
                k.Parameters.AddWithValue("kid", UuidV7.NewGuid());
                k.Parameters.AddWithValue("out", outletId);
                k.Parameters.AddWithValue("ord", expoOrder);
                k.Parameters.AddWithValue("num", i + 1);
                await k.ExecuteNonQueryAsync();
            }
            var loadSnap = await expoThrottle.EvaluateStationLoadAsync(outletId, now);
            Assert.True(loadSnap.AnyStationOverloaded);
            Assert.Contains(loadSnap.Stations, s => s.StationId == "Tandoor" && s.AggregatorBusyExtended);

            // 4. Waitlist + Deposit Reservation & Guest QR Pay-at-Table (#15 & #18)
            var resRecord = await growth.JoinWaitlistOrCreateReservationAsync(outletId, "Aarav Sharma", 4, now.AddHours(1), 0, depositAmountMinor: 10_000, depositPaymentRef: "UPI-DEP", isWaitlistWalkIn: false);
            await growth.PingWaitlistTableReadyAsync(outletId, resRecord.ReservationId, now);

            var selfOrderId = UuidV7.NewGuid();
            await using (var cmd = new NpgsqlCommand(
                "INSERT INTO public.pos_orders (order_id, outlet_id, order_number, table_id, channel, status) VALUES (@oid, @out, 'ORD-SELF', @tid, 'DINE_IN', 'OPEN');",
                conn))
            {
                cmd.Parameters.AddWithValue("oid", selfOrderId);
                cmd.Parameters.AddWithValue("out", outletId);
                cmd.Parameters.AddWithValue("tid", tableId);
                await cmd.ExecuteNonQueryAsync();
            }
            await using (var lCmd = new NpgsqlCommand(
                "INSERT INTO public.pos_order_lines (order_line_id, order_id, item_id, item_name_snapshot, quantity, unit_price_minor, tax_rate_bps, hsn_sac_code, modifier_snapshot_json, kitchen_station_id) VALUES (@lid, @oid, @iid, 'Awadhi Biryani', 1, 40000, 500, '996331', '[]'::jsonb, 'Tandoor');",
                conn))
            {
                lCmd.Parameters.AddWithValue("lid", UuidV7.NewGuid());
                lCmd.Parameters.AddWithValue("oid", selfOrderId);
                lCmd.Parameters.AddWithValue("iid", itemAvailId);
                await lCmd.ExecuteNonQueryAsync();
            }

            var running = await growth.GetRunningTableBillAsync(outletId, selfOrderId, resRecord.ReservationId);
            Assert.Equal(42_000, running.GrandTotalMinor);
            Assert.Equal(10_000, running.ReservationDepositAppliedMinor);
            Assert.Equal(32_000, running.NetPayableMinor);

            var paidAtTable = await growth.SelfCheckoutPayAtTableAsync(new PayAtTableSelfCheckoutRequest(
                UuidV7.NewGuid(), tenantId, outletId, selfOrderId, shiftId, "INV", "IN-GST-DPDP", "INR",
                "Spice Bistro", "29ABCDE1234F1Z5", "FSSAI-112233",
                [new SplitTenderAllocation("UPI_QR_SELF", 32_000, "UPI-SELF-01", null)],
                resRecord.ReservationId), ledger, ebills, now);
            Assert.Equal(10_000, paidAtTable.DepositAppliedMinor);
            Assert.NotEmpty(paidAtTable.EBill.StatutoryPdfBytes);

            // 5. WhatsApp Automation Consent & Right-to-Erasure Guard (#16)
            var cust = await crm.CreateOrUpdateCustomerAsync(outletId, "Priya Verma", "+919876543211", "priya@test.local");
            await crm.SetConsentAsync(cust.CustomerId, "MARKETING_WHATSAPP", true);
            var waAdapter = new InMemoryWhatsAppBusinessAdapter();
            var waSent = await growth.DispatchWhatsAppAutomationAsync(UuidV7.NewGuid(), outletId, cust.CustomerId, "BIRTHDAY_VOUCHER", "Happy Birthday! Enjoy 15% off", true, waAdapter);
            Assert.True(waSent.Sent);
            var managerEraseSub = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, managerId, tenantId, StaffRole.Manager, new HashSet<Guid> { outletId }, new HashSet<string> { Permissions.CustomerAnonymize });
            await crm.AnonymizeCustomerRightToErasureAsync(tenantId, outletId, cust.CustomerId, managerEraseSub);
            var waBlocked = await growth.DispatchWhatsAppAutomationAsync(UuidV7.NewGuid(), outletId, cust.CustomerId, "BIRTHDAY_VOUCHER", "Blocked after erasure", true, waAdapter);
            Assert.False(waBlocked.Sent);
            Assert.Equal("CUSTOMER_ERASED_PRIVACY_BLOCKED", waBlocked.Code);

            // 6. Commission-Free Direct Ordering (Auto-86 Filter + Hyperlocal Rider) (#17)
            var directMenu = await directPrepaid.GetDirectStorefrontMenuAsync(outletId);
            Assert.Contains(directMenu, i => i.ItemId == itemAvailId);
            Assert.DoesNotContain(directMenu, i => i.ItemId == item86Id);
            var directRes = await directPrepaid.PlaceDirectWebOrderAsync(new DirectWebOrderPlaceRequest(
                UuidV7.NewGuid(), outletId, "DELIVERY", "+919811223344", "42 MG Road", "PORTER",
                [new DirectWebOrderLineInput(itemAvailId, 1)]));
            Assert.Equal("PORTER", directRes.RiderProvider);
            Assert.NotNull(directRes.ExternalRiderTaskId);

            // 7. Gift Cards & Prepaid 20-Meal Pack Conservation (#19)
            await directPrepaid.IssueGiftCardAsync(UuidV7.NewGuid(), outletId, "GC-100", 50_000);
            await directPrepaid.RedeemGiftCardAsync(UuidV7.NewGuid(), outletId, "GC-100", 20_000, b2bInv.InvoiceId);
            var pack = await directPrepaid.IssueMealPackAsync(UuidV7.NewGuid(), outletId, "CORP-20", "Corporate 20 Lunch Pack", 20, 200_000);
            Assert.Equal(20, pack.RemainingMeals);
            var afterMeal = await directPrepaid.RedeemMealPackMealsAsync(UuidV7.NewGuid(), outletId, "CORP-20", 1, b2bInv.InvoiceId);
            Assert.Equal(19, afterMeal.RemainingMeals);
            var defRecon = await directPrepaid.GetDeferredRevenueReconciliationAsync(outletId);
            // Issued = 10_000 (dep) + 50_000 (GC) + 200_000 (Pack) = 260_000; Redeemed = 10_000 + 20_000 + 10_000 = 40_000; Remaining = 220_000
            Assert.Equal(260_000, defRecon.TotalDeferredIssuedMinor);
            Assert.Equal(40_000, defRecon.TotalRealizedRedeemedMinor);
            Assert.Equal(220_000, defRecon.UnredeemedLiabilityRemainingMinor);

            // 8. Staff Training Sandbox Complete Isolation (#20)
            await using var preInvCnt = new NpgsqlCommand("SELECT COUNT(*)::int FROM public.invoices WHERE outlet_id = @oid;", conn);
            preInvCnt.Parameters.AddWithValue("oid", outletId);
            var invCountBefore = Convert.ToInt32(await preInvCnt.ExecuteScalarAsync());

            var sbOrder = await directPrepaid.CreateSandboxTrainingOrderAsync(outletId, cashierId, "Train-01", [new SandboxTrainingOrderLine("Practice Dosa", 2, 12_000)]);
            Assert.Equal("TRAINING - NOT A TAX INVOICE", sbOrder.ReceiptBanner);
            Assert.Contains("TRAINING - NOT A TAX INVOICE", sbOrder.EscPosPreviewText);

            var invCountAfter = Convert.ToInt32(await preInvCnt.ExecuteScalarAsync());
            Assert.Equal(invCountBefore, invCountAfter);

            // 9. Manager Local Self-Toggles Strictly Scoped Within Admin :5500 (#21)
            var adminGranted = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PlatformModuleFlags.WhatsappAutomation };
            var toggledOff = await directPrepaid.SetManagerLocalModuleToggleAsync(tenantId, outletId, managerId, deviceId, adminGranted, PlatformModuleFlags.WhatsappAutomation, enableLocally: false);
            Assert.False(toggledOff.EffectiveEnabled);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                directPrepaid.SetManagerLocalModuleToggleAsync(tenantId, outletId, managerId, deviceId, adminGranted, PlatformModuleFlags.StaffTrainingSandbox, enableLocally: true));

            // 10. Payroll Export CSV (#21)
            await attendance.SubmitManagerMissedPunchOverrideAsync(mgrSub, outletId, cashierId, "CLOCK_IN", now.AddHours(-8), "Morning shift", UuidV7.NewGuid());
            await attendance.SubmitManagerMissedPunchOverrideAsync(mgrSub, outletId, cashierId, "CLOCK_OUT", now, "Close shift", UuidV7.NewGuid());
            var payroll = await attendance.ComputeAndExportMonthlyPayrollAsync(outletId, DateOnly.FromDateTime(now.UtcDateTime.AddDays(-1)), DateOnly.FromDateTime(now.UtcDateTime.AddDays(1)));
            Assert.Contains("employee_user_id,worked_hours", payroll.CsvContent);
            Assert.Single(payroll.Employees);
        }
        finally
        {
            await DropDbAsync(maintConn, dbName);
        }
    }
}
