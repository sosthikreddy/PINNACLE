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
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Pinnacle.Data.Attendance;
using Pinnacle.Data.Customers;
using Pinnacle.Data.Inventory;
using Pinnacle.Data.Ledger;
using Pinnacle.Data.Orders;
using Pinnacle.Data.Payments;
using Pinnacle.Data.Pos;
using Pinnacle.Data.Reporting;
using Pinnacle.Data.Security;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Pos;
using Pinnacle.Domain.Security;

namespace Pinnacle.LocalQrHost;

public sealed record ComboGroupOptionHttp(Guid ItemId, long ExtraPriceMinor);
public sealed record ComboGroupHttp(string GroupName, int MinSelect, int MaxSelect, IReadOnlyList<ComboGroupOptionHttp> Options);
public sealed record CreateComboHttpRequest(string ComboName, long SellPriceMinor, IReadOnlyList<ComboGroupHttp> Groups);
public sealed record UpsertChannelPriceHttpRequest(Guid ItemId, string ChannelCode, long PriceMinor, bool IsAvailable);
public sealed record UpsertScheduleHttpRequest(string Name, string StartTime, string EndTime, int ActiveDaysMask, int PromoDiscountBps, Guid[]? TargetItemIds);
public sealed record ConfigureWeightOpenPriceHttpRequest(Guid ItemId, bool IsWeightBased, string WeightUnit, bool IsOpenPrice, int TargetMarginBps);
public sealed record UpsertVendorHttpRequest(string Name, string? TaxGstin, string? PhoneMasked, string? Email, int PaymentTermsDays = 15);
public sealed record PoLineHttp(Guid StockItemId, decimal OrderedQty, long UnitCostMinor);
public sealed record CreatePoHttpRequest(Guid VendorId, IReadOnlyList<PoLineHttp> Lines, bool IssueImmediately = true);
public sealed record ConvertDraftPoHttpRequest(Guid VendorId);
public sealed record GrnLineHttp(Guid StockItemId, decimal OrderedQty, decimal DeliveredQty, decimal AcceptedQty, long UnitCostMinor, string BatchCode, DateTimeOffset? ExpiryUtc, string? VarianceNote);
public sealed record ReceiveGrnHttpRequest(Guid VendorId, Guid? PoId, string VendorInvoiceNo, IReadOnlyList<GrnLineHttp> Lines);
public sealed record DefinePrepRecipeHttpRequest(Guid OutputSemiFinishedStockItemId, string Name, decimal YieldQty, int ShelfLifeHours, IReadOnlyList<PrepIngredientHttp> Ingredients);
public sealed record PrepIngredientHttp(Guid RawStockItemId, decimal QtyRequired);
public sealed record ProducePrepBatchHttpRequest(Guid PrepRecipeId, decimal Multiplier);
public sealed record CreateTransferHttpRequest(Guid ToOutletId, IReadOnlyList<TransferLineInput> Lines);
public sealed record ReceiveTransferHttpRequest(Dictionary<Guid, TransferReceiveLineQty> Lines);
public sealed record TransferReceiveLineQty(decimal ReceivedQty, string? DiscrepancyReason);
public sealed record CreateRemoteApprovalHttpRequest(string RequestType, string PermissionCode, Guid? OrderId, Guid? InvoiceId, long AmountMinor, int DiscountBps, string Reason);
public sealed record ResolveRemoteApprovalHttpRequest(bool Approve);
public sealed record RegisterExpoPacingHttpRequest(Guid OrderId, string TableLabel, int CourseNumber, int LongestItemPrepSeconds, int FastItemHoldWindowSeconds = 120);
public sealed record StationThrottleHttpRequest(string StationId, int MaxPendingKots, int ExtraPrepMinutes, bool AutoThrottleAggregators);
public sealed record PayAtTableHttpRequest(Guid OrderId, string? GuestB2bGstin, string? GuestB2bLegalName, IReadOnlyList<SplitTenderAllocation> Tenders, Guid? ReservationId = null, IReadOnlyList<Guid>? VerifiedTerminalTxnIds = null);
public sealed record WhatsAppAutomationHttpRequest(Guid CustomerId, string CampaignType, string MessageText, bool OwnerOptInEnabled = true);
public sealed record DirectCheckoutHttpRequest(string FulfillmentMode, string CustomerPhone, string? DeliveryAddress, string RiderProvider, IReadOnlyList<DirectWebOrderLineInput> Lines);
public sealed record JoinWaitlistHttpRequest(string GuestName, int PartySize, DateTimeOffset? ReservedForUtc, int QuotedWaitMinutes, long DepositAmountMinor = 0, string? DepositPaymentRef = null, bool IsWaitlistWalkIn = true);
public sealed record IssueGiftCardHttpRequest(string CardCode, long InitialValueMinor, Guid? CustomerId = null);
public sealed record RedeemGiftCardHttpRequest(string CardCode, long AmountMinor, Guid? InvoiceId = null);
public sealed record IssueMealPackHttpRequest(string PackCode, string PackName, int TotalMeals, long PurchasePriceMinor, Guid? CustomerId = null);
public sealed record RedeemMealPackHttpRequest(string PackCode, int MealsToConsume, Guid? InvoiceId = null);
public sealed record SandboxOrderHttpRequest(string TableLabel, IReadOnlyList<SandboxTrainingOrderLine> Lines);
public sealed record ManagerSelfToggleHttpRequest(string ModuleKey, bool EnableLocally);
public sealed record DemoAttendancePunchHttpRequest(Guid EmployeeUserId, string PunchType, string Reason);
public sealed record LocalStoreConfigUpdateHttpRequest(
    string? BusinessProfile,
    bool ApplyPresetDefaults,
    string? DeploymentMode,
    string? BillingFlow,
    string? KotTrigger,
    string? UiLayout,
    string? ReceiptPolicy,
    bool? TokenDisplayEnabled,
    bool? WeighingScaleEnabled,
    bool? BarcodeScanEnabled,
    bool? PreordersEnabled,
    bool? MultiBrandEnabled,
    bool? OpenTabsEnabled,
    bool? LiquorMlInventoryEnabled,
    bool? VendorSplitEnabled,
    bool? MealSubscriptionsEnabled,
    string Reason);

public sealed record PayFirstLineHttpRequest(
    Guid? ItemId,
    string ItemName,
    decimal QuantityOrWeight,
    long UnitPriceMinor,
    int TaxRateBps = 500,
    string? HsnSacCode = null,
    string? KitchenStation = null,
    bool IsTaxInclusive = false);

public sealed record PayFirstCheckoutHttpRequest(
    Guid? IdempotencyKey,
    Guid? ShiftId,
    string? Channel,
    string? SeriesPrefix,
    string? JurisdictionPackId,
    string? CurrencyCode,
    IReadOnlyList<PayFirstLineHttpRequest> Lines,
    IReadOnlyList<SplitTenderAllocation> Tenders,
    int OrderDiscountBps = 0,
    string? TableOrLabel = null,
    Pinnacle.Data.Ledger.B2bGstinDetails? B2bDetails = null);

public sealed record UpsertFloorTableHttpRequest(
    string TableCode,
    string? FloorZone,
    int SeatCapacity = 4,
    string? Shape = null,
    int? TargetTurnMinutes = null);

public sealed record TokenStatusUpdateHttpRequest(string NextStatus);

public static class LocalPosPhase2And3Endpoints
{
    public static void MapLocalPosPhase2And3Endpoints(WebApplication app, string? ownerMenuPin)
    {
        // ==================== #6 Menu Pricing Depth ====================
        app.MapGet("/api/local-pos/menu/pricing-snapshot", async (
            HttpContext ctx,
            LocalLicenseAndSyncEngine licSync,
            CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.MenuPricingDepth, true, Permissions.CatalogRead, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;

            await using var conn = new NpgsqlConnection(pg!.ConnectionString);
            await conn.OpenAsync(ct);

            var combos = new List<object>();
            await using (var cCmd = new NpgsqlCommand(
                "SELECT combo_id, name, sell_price_minor, is_active FROM public.combo_definitions WHERE outlet_id = @oid ORDER BY name;",
                conn))
            {
                cCmd.Parameters.AddWithValue("oid", lic.OutletId);
                await using var r = await cCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    combos.Add(new { comboId = r.GetGuid(0), name = r.GetString(1), sellPriceMinor = r.GetInt64(2), isActive = r.GetBoolean(3) });
                }
            }

            var schedules = new List<object>();
            await using (var sCmd = new NpgsqlCommand(
                "SELECT schedule_id, name, start_local_time, end_local_time, active_days_mask, promo_discount_bps, is_active FROM public.menu_schedules WHERE outlet_id = @oid ORDER BY priority_order;",
                conn))
            {
                sCmd.Parameters.AddWithValue("oid", lic.OutletId);
                await using var r = await sCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    schedules.Add(new
                    {
                        scheduleId = r.GetGuid(0),
                        name = r.GetString(1),
                        startTime = r.GetFieldValue<TimeSpan>(2).ToString(@"hh\:mm"),
                        endTime = r.GetFieldValue<TimeSpan>(3).ToString(@"hh\:mm"),
                        activeDaysMask = r.GetInt32(4),
                        promoDiscountBps = r.GetInt32(5),
                        isActive = r.GetBoolean(6)
                    });
                }
            }

            var channels = new List<object>();
            await using (var pCmd = new NpgsqlCommand(
                """
                SELECT cp.item_id, m.name_guest_lang, cp.channel_code, cp.price_minor, cp.is_available
                FROM public.menu_channel_prices cp
                JOIN public.menu_items m ON m.item_id = cp.item_id
                WHERE cp.outlet_id = @oid
                ORDER BY m.name_guest_lang, cp.channel_code;
                """,
                conn))
            {
                pCmd.Parameters.AddWithValue("oid", lic.OutletId);
                await using var r = await pCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    channels.Add(new
                    {
                        itemId = r.GetGuid(0),
                        itemName = r.GetString(1),
                        channelCode = r.GetString(2),
                        priceMinor = r.GetInt64(3),
                        isAvailable = r.GetBoolean(4)
                    });
                }
            }

            return Results.Ok(new { combos, schedules, channelPrices = channels });
        });

        app.MapPost("/api/local-pos/menu/combos", async (
            [FromBody] CreateComboHttpRequest body,
            HttpContext ctx,
            LocalLicenseAndSyncEngine licSync,
            CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.MenuPricingDepth, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;

            var groups = body.Groups
                .Select(g => new ComboGroupInput(
                    g.GroupName,
                    g.MinSelect,
                    g.MaxSelect,
                    g.Options.Select(o => (o.ItemId, o.ExtraPriceMinor)).ToList()))
                .ToList();
            var id = await pg!.MenuPricing.CreateComboWithGroupsAsync(lic.OutletId, body.ComboName, body.SellPriceMinor, groups, ct);
            return Results.Ok(new { comboId = id, body.ComboName, body.SellPriceMinor });
        });

        app.MapPost("/api/local-pos/menu/channel-price", async (
            [FromBody] UpsertChannelPriceHttpRequest body,
            HttpContext ctx,
            LocalLicenseAndSyncEngine licSync,
            CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.MenuPricingDepth, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;

            await pg!.MenuPricing.UpsertChannelPriceAsync(lic.OutletId, body.ItemId, body.ChannelCode, body.PriceMinor, body.IsAvailable, ct);
            return Results.Ok(new { updated = true });
        });

        app.MapPost("/api/local-pos/menu/schedules", async (
            [FromBody] UpsertScheduleHttpRequest body,
            HttpContext ctx,
            LocalLicenseAndSyncEngine licSync,
            CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.MenuPricingDepth, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;

            var start = TimeSpan.Parse(body.StartTime, CultureInfo.InvariantCulture);
            var end = TimeSpan.Parse(body.EndTime, CultureInfo.InvariantCulture);
            var id = await pg!.MenuPricing.UpsertMenuScheduleAsync(lic.OutletId, body.Name, start, end, body.ActiveDaysMask, body.PromoDiscountBps, body.TargetItemIds, ct: ct);
            return Results.Ok(new { scheduleId = id });
        });

        app.MapPost("/api/local-pos/menu/scale-open-price", async (
            [FromBody] ConfigureWeightOpenPriceHttpRequest body,
            HttpContext ctx,
            LocalLicenseAndSyncEngine licSync,
            CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.MenuPricingDepth, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;

            await pg!.MenuPricing.ConfigureWeightOrOpenPriceAsync(lic.OutletId, body.ItemId, body.IsWeightBased, body.WeightUnit, body.IsOpenPrice, body.TargetMarginBps, ct);
            return Results.Ok(new { configured = true });
        });

        // ==================== #7–#10 Procurement, GRN, Margin Alerts, Sub-Recipes, Transfers ====================
        app.MapGet("/api/local-pos/vendors", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.VendorsPoGrn, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;

            await using var conn = new NpgsqlConnection(pg!.ConnectionString);
            await conn.OpenAsync(ct);
            var list = new List<VendorRecord>();
            await using var cmd = new NpgsqlCommand(
                "SELECT vendor_id, outlet_id, name, tax_gstin, phone_masked, email, payment_terms_days FROM public.vendors WHERE outlet_id = @oid ORDER BY name;",
                conn);
            cmd.Parameters.AddWithValue("oid", lic.OutletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new VendorRecord(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5), r.GetInt32(6)));
            }
            return Results.Ok(list);
        });

        app.MapPost("/api/local-pos/vendors", async ([FromBody] UpsertVendorHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.VendorsPoGrn, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var res = await pg!.Procurement.UpsertVendorAsync(lic.OutletId, body.Name, body.TaxGstin, body.PhoneMasked, body.Email, body.PaymentTermsDays, ct);
            return Results.Ok(res);
        });

        app.MapGet("/api/local-pos/purchase-orders", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.VendorsPoGrn, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;

            await using var conn = new NpgsqlConnection(pg!.ConnectionString);
            await conn.OpenAsync(ct);
            var pos = new List<object>();
            await using var cmd = new NpgsqlCommand(
                """
                SELECT po.po_id, po.po_number, po.vendor_id, COALESCE(v.name, 'Vendor'), po.status, po.total_expected_minor, po.created_at_utc
                FROM public.purchase_orders po
                LEFT JOIN public.vendors v ON v.vendor_id = po.vendor_id
                WHERE po.outlet_id = @oid
                ORDER BY po.created_at_utc DESC LIMIT 50;
                """,
                conn);
            cmd.Parameters.AddWithValue("oid", lic.OutletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                pos.Add(new
                {
                    poId = r.GetGuid(0),
                    poNumber = r.GetString(1),
                    vendorId = r.GetGuid(2),
                    vendorName = r.GetString(3),
                    status = r.GetString(4),
                    totalExpectedMinor = r.GetInt64(5),
                    createdAtUtc = r.GetFieldValue<DateTimeOffset>(6)
                });
            }
            return Results.Ok(pos);
        });

        app.MapPost("/api/local-pos/purchase-orders", async ([FromBody] CreatePoHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.VendorsPoGrn, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            var lines = body.Lines.Select(l => new PoLineInput(l.StockItemId, l.OrderedQty, l.UnitCostMinor)).ToList();
            var res = await pg!.Procurement.CreatePurchaseOrderAsync(lic.OutletId, body.VendorId, actor!.UserId, lines, body.IssueImmediately, ct);
            return Results.Ok(res);
        });

        app.MapPost("/api/local-pos/purchase-orders/convert-drafts", async ([FromBody] ConvertDraftPoHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.VendorsPoGrn, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            var res = await pg!.Procurement.ConvertDraftPosToPurchaseOrderAsync(lic.OutletId, body.VendorId, actor!.UserId, ct);
            return res is null ? Results.Ok(new { converted = false, message = "No pending low-stock draft POs." }) : Results.Ok(new { converted = true, po = res });
        });

        app.MapPost("/api/local-pos/grn/receive", async ([FromBody] ReceiveGrnHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.VendorsPoGrn, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            var lines = body.Lines.Select(l => new GrnLineInput(l.StockItemId, l.OrderedQty, l.DeliveredQty, l.AcceptedQty, l.UnitCostMinor, l.BatchCode, l.ExpiryUtc, l.VarianceNote)).ToList();
            var res = await pg!.Procurement.ReceiveGrnAsync(UuidV7.NewGuid(), lic.TenantId, lic.OutletId, body.VendorId, body.PoId, body.VendorInvoiceNo, actor!.UserId, actor.TerminalId ?? lic.OutletId, lines, DateTimeOffset.UtcNow, ct);
            return Results.Ok(res);
        });

        app.MapGet("/api/local-pos/margin-alerts", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.VendorsPoGrn, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;

            await using var conn = new NpgsqlConnection(pg!.ConnectionString);
            await conn.OpenAsync(ct);
            var alerts = new List<DishMarginAlertRecord>();
            await using var cmd = new NpgsqlCommand(
                """
                SELECT a.alert_id, a.menu_item_id, m.name_guest_lang, a.food_cost_minor, a.sell_price_minor, a.actual_margin_bps, a.target_margin_bps
                FROM public.dish_margin_alerts a
                JOIN public.menu_items m ON m.item_id = a.menu_item_id
                WHERE a.outlet_id = @oid
                ORDER BY a.created_at_utc DESC LIMIT 50;
                """,
                conn);
            cmd.Parameters.AddWithValue("oid", lic.OutletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                alerts.Add(new DishMarginAlertRecord(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetInt64(3), r.GetInt64(4), r.GetInt32(5), r.GetInt32(6)));
            }
            return Results.Ok(alerts);
        });

        app.MapGet("/api/local-pos/prep/recipes", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PrepSubRecipes, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;

            await using var conn = new NpgsqlConnection(pg!.ConnectionString);
            await conn.OpenAsync(ct);
            var list = new List<object>();
            await using var cmd = new NpgsqlCommand(
                "SELECT prep_recipe_id, output_stock_item_id, name, yield_qty, shelf_life_hours, is_active FROM public.prep_recipes WHERE outlet_id = @oid ORDER BY name;",
                conn);
            cmd.Parameters.AddWithValue("oid", lic.OutletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new { prepRecipeId = r.GetGuid(0), outputStockItemId = r.GetGuid(1), name = r.GetString(2), yieldQty = r.GetDecimal(3), shelfLifeHours = r.GetInt32(4), isActive = r.GetBoolean(5) });
            }
            return Results.Ok(list);
        });

        app.MapPost("/api/local-pos/prep/recipes", async ([FromBody] DefinePrepRecipeHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PrepSubRecipes, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var id = await pg!.Procurement.DefinePrepRecipeAsync(lic.OutletId, body.OutputSemiFinishedStockItemId, body.Name, body.YieldQty, body.ShelfLifeHours, body.Ingredients.Select(i => (i.RawStockItemId, i.QtyRequired)).ToList(), ct);
            return Results.Ok(new { prepRecipeId = id });
        });

        app.MapPost("/api/local-pos/prep/produce", async ([FromBody] ProducePrepBatchHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PrepSubRecipes, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            var res = await pg!.Procurement.ProducePrepBatchAsync(UuidV7.NewGuid(), lic.TenantId, lic.OutletId, body.PrepRecipeId, body.Multiplier, actor!.UserId, actor.TerminalId ?? lic.OutletId, DateTimeOffset.UtcNow, ct);
            return Results.Ok(res);
        });

        app.MapGet("/api/local-pos/transfers", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.InterOutletTransfers, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;

            await using var conn = new NpgsqlConnection(pg!.ConnectionString);
            await conn.OpenAsync(ct);
            var list = new List<object>();
            await using var cmd = new NpgsqlCommand(
                "SELECT transfer_id, from_outlet_id, to_outlet_id, transfer_number, status, created_at_utc FROM public.inter_outlet_transfers WHERE from_outlet_id = @oid OR to_outlet_id = @oid ORDER BY created_at_utc DESC LIMIT 50;",
                conn);
            cmd.Parameters.AddWithValue("oid", lic.OutletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new { transferId = r.GetGuid(0), fromOutletId = r.GetGuid(1), toOutletId = r.GetGuid(2), transferNumber = r.GetString(3), status = r.GetString(4), createdAtUtc = r.GetFieldValue<DateTimeOffset>(5) });
            }
            return Results.Ok(list);
        });

        app.MapPost("/api/local-pos/transfers", async ([FromBody] CreateTransferHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.InterOutletTransfers, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            var id = await pg!.Procurement.CreateInterOutletTransferIndentAsync(lic.OutletId, body.ToOutletId, actor!.UserId, body.Lines, ct);
            return Results.Ok(new { transferId = id });
        });

        app.MapPost("/api/local-pos/transfers/{transferId:guid}/dispatch", async (Guid transferId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.InterOutletTransfers, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var actor = auth.Actor;
            await pg!.Procurement.DispatchInterOutletTransferAsync(UuidV7.NewGuid(), transferId, actor!.UserId, DateTimeOffset.UtcNow, ct);
            return Results.Ok(new { transferId, status = "DISPATCHED_IN_TRANSIT" });
        });

        app.MapPost("/api/local-pos/transfers/{transferId:guid}/receive", async (Guid transferId, [FromBody] ReceiveTransferHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.InterOutletTransfers, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            var dict = body.Lines.ToDictionary(kv => kv.Key, kv => (kv.Value.ReceivedQty, kv.Value.DiscrepancyReason));
            var res = await pg!.Procurement.ReceiveInterOutletTransferAsync(UuidV7.NewGuid(), lic.TenantId, transferId, actor!.UserId, actor.TerminalId ?? lic.OutletId, dict, DateTimeOffset.UtcNow, ct);
            return Results.Ok(res);
        });

        // ==================== #11 1-Click Accounting & GST Bridge ====================
        app.MapGet("/api/local-pos/accounting/tally-xml", async ([FromQuery] DateTimeOffset? fromUtc, [FromQuery] DateTimeOffset? toUtc, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.GstAccountingExports, true, Permissions.ReportingView, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var from = fromUtc ?? DateTimeOffset.UtcNow.AddDays(-30);
            var to = toUtc ?? DateTimeOffset.UtcNow.AddDays(1);
            var xml = await pg!.GstBridge.ExportTallyPrimeXmlAsync(lic.OutletId, from, to, ct);
            return Results.File(System.Text.Encoding.UTF8.GetBytes(xml), "application/xml; charset=utf-8", $"pinnacle-tally-{DateTime.UtcNow:yyyyMMdd}.xml");
        });

        app.MapGet("/api/local-pos/accounting/zoho-csv", async ([FromQuery] DateTimeOffset? fromUtc, [FromQuery] DateTimeOffset? toUtc, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.GstAccountingExports, true, Permissions.ReportingView, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var from = fromUtc ?? DateTimeOffset.UtcNow.AddDays(-30);
            var to = toUtc ?? DateTimeOffset.UtcNow.AddDays(1);
            var csv = await pg!.GstBridge.ExportZohoBooksCsvAsync(lic.OutletId, from, to, ct);
            return Results.File(System.Text.Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", $"pinnacle-zohobooks-{DateTime.UtcNow:yyyyMMdd}.csv");
        });

        app.MapGet("/api/local-pos/accounting/gstr1-summary", async ([FromQuery] DateTimeOffset? fromUtc, [FromQuery] DateTimeOffset? toUtc, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.GstAccountingExports, true, Permissions.ReportingView, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var from = fromUtc ?? DateTimeOffset.UtcNow.AddDays(-30);
            var to = toUtc ?? DateTimeOffset.UtcNow.AddDays(1);
            var summary = await pg!.GstBridge.BuildGstr1SummaryAsync(lic.OutletId, from, to, ct);
            return Results.Ok(summary);
        });

        // ==================== #12 Owner Mobile Pulse & 1-Tap Remote Approvals ====================
        app.MapGet("/api/local-pos/owner/pulse", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.OwnerRemoteApprovals, true, Permissions.ReportingView, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var pulse = await pg!.OwnerPulse.GetLivePulseAsync(lic.OutletId, ct);
            var requests = await pg.OwnerPulse.ListRequestsAsync(lic.OutletId, ct);
            return Results.Ok(new { pulse, approvalRequests = requests });
        });

        app.MapPost("/api/local-pos/owner/remote-approvals", async ([FromBody] CreateRemoteApprovalHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.OwnerRemoteApprovals, true, Permissions.OrderCreateUpdate, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            var req = await pg!.OwnerPulse.CreateRequestAsync(lic.TenantId, lic.OutletId, body.RequestType, body.PermissionCode, actor!.UserId, actor.Role.ToString() ?? "Cashier", body.OrderId, body.InvoiceId, body.AmountMinor, body.DiscountBps, body.Reason, DateTimeOffset.UtcNow, ct);
            return Results.Ok(req);
        });

        app.MapPost("/api/local-pos/owner/remote-approvals/{approvalId:guid}/resolve", async (Guid approvalId, [FromBody] ResolveRemoteApprovalHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.OwnerRemoteApprovals, true, Permissions.ApprovalIssueOverride, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            var res = await pg!.OwnerPulse.ResolveRequestAsync(lic.OutletId, approvalId, actor!, body.Approve, DateTimeOffset.UtcNow, ct);
            return Results.Ok(res);
        });

        // ==================== #13 & #14 KDS Expo Pacing & Load Throttling ====================
        app.MapGet("/api/local-pos/kds/expo", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.KdsExpoThrottling, true, Permissions.KitchenTicketStream, Permissions.OrderFireKot, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var now = DateTimeOffset.UtcNow;
            await pg!.ExpoThrottle.EvaluateAndReleaseHeldFastItemsAsync(lic.OutletId, now, ct);
            var board = await pg.ExpoThrottle.ListExpoPassBoardAsync(lic.OutletId, now, ct);
            var load = await pg.ExpoThrottle.EvaluateStationLoadAsync(lic.OutletId, now, ct);
            return Results.Ok(new { board, load });
        });

        app.MapPost("/api/local-pos/kds/expo/pacing", async ([FromBody] RegisterExpoPacingHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.KdsExpoThrottling, true, Permissions.KitchenTicketBumpRecall, Permissions.OrderFireKot, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var res = await pg!.ExpoThrottle.RegisterCoursePacingPlanAsync(lic.OutletId, body.OrderId, body.TableLabel, body.CourseNumber, body.LongestItemPrepSeconds, body.FastItemHoldWindowSeconds, DateTimeOffset.UtcNow, ct);
            return Results.Ok(res);
        });

        app.MapPost("/api/local-pos/kds/expo/{orderId:guid}/tray-ready", async (Guid orderId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.KdsExpoThrottling, true, Permissions.KitchenTicketBumpRecall, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            var res = await pg!.ExpoThrottle.MarkOrderTrayReadyForWaiterAsync(lic.TenantId, lic.OutletId, orderId, actor!.UserId, actor.TerminalId ?? lic.OutletId, DateTimeOffset.UtcNow, ct);
            return Results.Ok(res);
        });

        app.MapPost("/api/local-pos/kds/throttle-config", async ([FromBody] StationThrottleHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.KdsExpoThrottling, true, Permissions.AggregatorBusyMode, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            await pg!.ExpoThrottle.ConfigureStationThrottleAsync(new KitchenStationThrottleConfig(lic.OutletId, body.StationId, body.MaxPendingKots, body.ExtraPrepMinutes, body.AutoThrottleAggregators), ct);
            var load = await pg.ExpoThrottle.EvaluateStationLoadAsync(lic.OutletId, DateTimeOffset.UtcNow, ct);
            return Results.Ok(load);
        });

        // ==================== #15 Guest QR Pay-at-Table (Self-Checkout) ====================
        app.MapGet("/api/guest/{tokenId}/running-bill", async (string tokenId, [FromQuery] Guid? orderId, [FromQuery] Guid? reservationId, HttpContext ctx, GuestQrHostEngine guestEngine, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var licGate = licSync.EvaluateAccess(PlatformModuleFlags.QrPayAtTable);
            if (!licGate.Allowed) return Results.Json(new { code = licGate.Code, message = licGate.Message }, statusCode: licGate.HttpStatus);

            var clientIp = ctx.Request.Headers["X-Forwarded-For"].FirstOrDefault() ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
            var (status, code, session) = guestEngine.ValidateAndConsumeRateLimit(tokenId, clientIp, DateTimeOffset.UtcNow);
            if (status != 200 || session is null) return Results.Json(new { code, status }, statusCode: status);

            var pg = ctx.RequestServices.GetService<LocalPosPhase1Endpoints.OutletPgRegistry>();
            if (pg is null) return Results.Ok(new { table = session.TableLabel, lines = Array.Empty<object>(), netPayableMinor = 0L });

            var resolvedOrderId = orderId;
            if (!resolvedOrderId.HasValue)
            {
                await using var conn = new NpgsqlConnection(pg.ConnectionString);
                await conn.OpenAsync(ct);
                await using var oCmd = new NpgsqlCommand(
                    "SELECT order_id FROM public.pos_orders WHERE outlet_id = @oid AND status = 'OPEN' ORDER BY created_at_utc DESC LIMIT 1;",
                    conn);
                oCmd.Parameters.AddWithValue("oid", session.OutletId);
                resolvedOrderId = await oCmd.ExecuteScalarAsync(ct) as Guid?;
            }

            if (!resolvedOrderId.HasValue)
            {
                return Results.Ok(new { table = session.TableLabel, hasActiveBill = false, netPayableMinor = 0L, lines = Array.Empty<object>() });
            }

            var bill = await pg.Growth.GetRunningTableBillAsync(session.OutletId, resolvedOrderId.Value, reservationId, ct);
            return Results.Ok(new { hasActiveBill = true, bill });
        });

        app.MapPost("/api/guest/{tokenId}/pay-at-table", async (string tokenId, [FromBody] PayAtTableHttpRequest body, HttpContext ctx, GuestQrHostEngine guestEngine, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var licGate = licSync.EvaluateAccess(PlatformModuleFlags.QrPayAtTable);
            if (!licGate.Allowed) return Results.Json(new { code = licGate.Code, message = licGate.Message }, statusCode: licGate.HttpStatus);

            var clientIp = ctx.Request.Headers["X-Forwarded-For"].FirstOrDefault() ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
            var (status, code, session) = guestEngine.ValidateAndConsumeRateLimit(tokenId, clientIp, DateTimeOffset.UtcNow);
            if (status != 200 || session is null) return Results.Json(new { code, status }, statusCode: status);

            var pg = ctx.RequestServices.GetService<LocalPosPhase1Endpoints.OutletPgRegistry>();
            if (pg is null) return Results.Json(new { code = "OUTLET_PG_NOT_CONFIGURED" }, statusCode: 503);

            var shiftId = await LocalPosPhase1Endpoints.ResolveOpenShiftIdAsync(pg.ConnectionString, session.OutletId, ct);
            if (!shiftId.HasValue) return Results.Json(new { code = "SHIFT_CLOSED", message = "Counter register shift must be open." }, statusCode: 400);

            var lic = licSync.GetStatusSnapshot();
            var onlineClaimedMinor = body.Tenders.Where(t => !string.Equals(t.TenderMode, "ADVANCE_DEPOSIT", StringComparison.OrdinalIgnoreCase)).Sum(t => t.AmountMinor);
            var proposedInvoiceId = UuidV7.NewGuid();
            if (onlineClaimedMinor > 0)
            {
                try
                {
                    await pg.Payments.VerifyCapturedIntentsForGuestCheckoutAsync(
                        lic.TenantId,
                        session.OutletId,
                        body.VerifiedTerminalTxnIds ?? Array.Empty<Guid>(),
                        onlineClaimedMinor,
                        proposedInvoiceId,
                        ct);
                }
                catch (WebhookSecurityException wex)
                {
                    return Results.Json(new { code = wex.ErrorCode, message = wex.Message }, statusCode: wex.HttpStatusCode);
                }
            }

            B2bGstinDetails? b2b = string.IsNullOrWhiteSpace(body.GuestB2bGstin) ? null : new B2bGstinDetails(body.GuestB2bGstin, body.GuestB2bLegalName ?? "Guest Corporate");
            var res = await pg.Growth.SelfCheckoutPayAtTableAsync(
                new PayAtTableSelfCheckoutRequest(
                    proposedInvoiceId,
                    lic.TenantId,
                    session.OutletId,
                    body.OrderId,
                    shiftId.Value,
                    "INV",
                    "IN-GST-DPDP",
                    "INR",
                    lic.OutletName,
                    "29ABCDE1234F1Z5",
                    "FSSAI-11223344556677",
                    body.Tenders,
                    body.ReservationId,
                    b2b),
                pg.Ledger,
                pg.EBills,
                DateTimeOffset.UtcNow,
                ct);

            guestEngine.AttachEBill(tokenId, $"Invoice {res.Invoice.InvoiceNumber} | Verified {res.EBill.LocalQrUrl}");
            return Results.Ok(new
            {
                res.Invoice.InvoiceId,
                res.Invoice.InvoiceNumber,
                res.Invoice.GrandTotalMinor,
                res.DepositAppliedMinor,
                res.PaidOnlineMinor,
                ebillUrl = res.EBill.LocalQrUrl,
                pdfBytesLength = res.EBill.StatutoryPdfBytes.Length
            });
        });

        // ==================== #16 WhatsApp Automation ====================
        app.MapGet("/api/local-pos/whatsapp/logs", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.WhatsappAutomation, true, Permissions.CustomerPiiReveal, Permissions.ReportingView, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            await using var conn = new NpgsqlConnection(pg!.ConnectionString);
            await conn.OpenAsync(ct);
            var list = new List<object>();
            await using var cmd = new NpgsqlCommand(
                "SELECT dispatch_id, customer_id, campaign_type, recipient_masked, consent_verified, provider_message_id, status, created_at_utc FROM public.whatsapp_dispatch_logs WHERE outlet_id = @oid ORDER BY created_at_utc DESC LIMIT 50;",
                conn);
            cmd.Parameters.AddWithValue("oid", lic.OutletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new { dispatchId = r.GetGuid(0), customerId = r.GetGuid(1), campaignType = r.GetString(2), recipientMasked = r.GetString(3), consentVerified = r.GetBoolean(4), providerMessageId = r.IsDBNull(5) ? null : r.GetString(5), status = r.GetString(6), createdAtUtc = r.GetFieldValue<DateTimeOffset>(7) });
            }
            return Results.Ok(list);
        });

        app.MapPost("/api/local-pos/whatsapp/dispatch", async ([FromBody] WhatsAppAutomationHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.WhatsappAutomation, true, Permissions.CustomerPiiReveal, Permissions.ReportingView, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var res = await pg!.Growth.DispatchWhatsAppAutomationAsync(UuidV7.NewGuid(), lic.OutletId, body.CustomerId, body.CampaignType, body.MessageText, body.OwnerOptInEnabled, pg.WhatsAppProvider, pg.Khata, ct);
            return res.Sent ? Results.Ok(res) : Results.Json(res, statusCode: 403);
        });

        // ==================== #17 Commission-Free Direct Ordering & Hyperlocal Logistics ====================
        app.MapGet("/api/direct-order/menu", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var licGate = licSync.EvaluateAccess(PlatformModuleFlags.DirectOrderingLogistics);
            if (!licGate.Allowed) return Results.Json(new { code = licGate.Code, message = licGate.Message }, statusCode: licGate.HttpStatus);

            var lic = licSync.GetStatusSnapshot();
            var pg = ctx.RequestServices.GetService<LocalPosPhase1Endpoints.OutletPgRegistry>();
            if (pg is null) return Results.Ok(Array.Empty<DirectStorefrontItem>());
            var menu = await pg.DirectAndPrepaid.GetDirectStorefrontMenuAsync(lic.OutletId, ct);
            return Results.Ok(menu);
        });

        app.MapPost("/api/direct-order/checkout", async ([FromBody] DirectCheckoutHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var licGate = licSync.EvaluateAccess(PlatformModuleFlags.DirectOrderingLogistics);
            if (!licGate.Allowed) return Results.Json(new { code = licGate.Code, message = licGate.Message }, statusCode: licGate.HttpStatus);

            var lic = licSync.GetStatusSnapshot();
            var pg = ctx.RequestServices.GetService<LocalPosPhase1Endpoints.OutletPgRegistry>();
            if (pg is null) return Results.Json(new { code = "OUTLET_PG_NOT_CONFIGURED" }, statusCode: 503);

            var res = await pg.DirectAndPrepaid.PlaceDirectWebOrderAsync(
                new DirectWebOrderPlaceRequest(UuidV7.NewGuid(), lic.OutletId, body.FulfillmentMode, body.CustomerPhone, body.DeliveryAddress, body.RiderProvider, body.Lines),
                ct);
            return Results.Ok(res);
        });

        app.MapGet("/api/local-pos/direct-orders", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.DirectOrderingLogistics, true, Permissions.OrderCreateUpdate, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            await using var conn = new NpgsqlConnection(pg!.ConnectionString);
            await conn.OpenAsync(ct);
            var list = new List<object>();
            await using var cmd = new NpgsqlCommand(
                "SELECT direct_order_id, pos_order_id, order_number, fulfillment_mode, customer_phone_masked, rider_provider, external_rider_task_id, rider_status, grand_total_minor, created_at_utc FROM public.direct_web_orders WHERE outlet_id = @oid ORDER BY created_at_utc DESC LIMIT 50;",
                conn);
            cmd.Parameters.AddWithValue("oid", lic.OutletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new { directOrderId = r.GetGuid(0), posOrderId = r.GetGuid(1), orderNumber = r.GetString(2), fulfillmentMode = r.GetString(3), customerPhoneMasked = r.GetString(4), riderProvider = r.GetString(5), externalRiderTaskId = r.IsDBNull(6) ? null : r.GetString(6), riderStatus = r.GetString(7), grandTotalMinor = r.GetInt64(8), createdAtUtc = r.GetFieldValue<DateTimeOffset>(9) });
            }
            return Results.Ok(list);
        });

        // ==================== #18 Waitlist Queue & Deposit Reservations ====================
        app.MapGet("/api/local-pos/waitlist", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.WaitlistDepositReservations, true, Permissions.OrderCreateUpdate, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.Growth.ListWaitlistAndReservationsAsync(lic.OutletId, ct));
        });

        app.MapPost("/api/local-pos/waitlist", async ([FromBody] JoinWaitlistHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.WaitlistDepositReservations, true, Permissions.OrderCreateUpdate, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var res = await pg!.Growth.JoinWaitlistOrCreateReservationAsync(lic.OutletId, body.GuestName, body.PartySize, body.ReservedForUtc ?? DateTimeOffset.UtcNow, body.QuotedWaitMinutes, body.DepositAmountMinor, body.DepositPaymentRef, body.IsWaitlistWalkIn, ct);
            return Results.Ok(res);
        });

        app.MapPost("/api/local-pos/waitlist/{reservationId:guid}/ready-ping", async (Guid reservationId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.WaitlistDepositReservations, true, Permissions.OrderCreateUpdate, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.Growth.PingWaitlistTableReadyAsync(lic.OutletId, reservationId, DateTimeOffset.UtcNow, ct));
        });

        // ==================== #19 Gift Cards & Prepaid Meal Packs ====================
        app.MapGet("/api/local-pos/gift-cards", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.GiftCardsMealPacks, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            await using var conn = new NpgsqlConnection(pg!.ConnectionString);
            await conn.OpenAsync(ct);
            var list = new List<GiftCardState>();
            await using var cmd = new NpgsqlCommand("SELECT card_id, card_code, initial_value_minor, remaining_balance_minor, status FROM public.gift_cards WHERE outlet_id = @oid ORDER BY issued_at_utc DESC;", conn);
            cmd.Parameters.AddWithValue("oid", lic.OutletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(new GiftCardState(r.GetGuid(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetString(4)));
            var recon = await pg.DirectAndPrepaid.GetDeferredRevenueReconciliationAsync(lic.OutletId, ct);
            return Results.Ok(new { cards = list, reconciliation = recon });
        });

        app.MapPost("/api/local-pos/gift-cards", async ([FromBody] IssueGiftCardHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.GiftCardsMealPacks, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.DirectAndPrepaid.IssueGiftCardAsync(UuidV7.NewGuid(), lic.OutletId, body.CardCode, body.InitialValueMinor, body.CustomerId, ct));
        });

        app.MapPost("/api/local-pos/gift-cards/redeem", async ([FromBody] RedeemGiftCardHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.GiftCardsMealPacks, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.DirectAndPrepaid.RedeemGiftCardAsync(UuidV7.NewGuid(), lic.OutletId, body.CardCode, body.AmountMinor, body.InvoiceId, ct));
        });

        app.MapGet("/api/local-pos/meal-packs", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.GiftCardsMealPacks, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            await using var conn = new NpgsqlConnection(pg!.ConnectionString);
            await conn.OpenAsync(ct);
            var list = new List<MealPackState>();
            await using var cmd = new NpgsqlCommand("SELECT pack_id, pack_code, pack_name, total_meals, remaining_meals, purchase_price_minor, status FROM public.prepaid_meal_packs WHERE outlet_id = @oid ORDER BY issued_at_utc DESC;", conn);
            cmd.Parameters.AddWithValue("oid", lic.OutletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(new MealPackState(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetInt32(4), r.GetInt64(5), r.GetString(6)));
            return Results.Ok(list);
        });

        app.MapPost("/api/local-pos/meal-packs", async ([FromBody] IssueMealPackHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.GiftCardsMealPacks, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.DirectAndPrepaid.IssueMealPackAsync(UuidV7.NewGuid(), lic.OutletId, body.PackCode, body.PackName, body.TotalMeals, body.PurchasePriceMinor, body.CustomerId, ct));
        });

        app.MapPost("/api/local-pos/meal-packs/redeem", async ([FromBody] RedeemMealPackHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.GiftCardsMealPacks, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.DirectAndPrepaid.RedeemMealPackMealsAsync(UuidV7.NewGuid(), lic.OutletId, body.PackCode, body.MealsToConsume, body.InvoiceId, ct));
        });

        // ==================== #20 Staff Training Sandbox Mode ====================
        app.MapGet("/api/local-pos/sandbox/orders", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.StaffTrainingSandbox, true, Permissions.OrderCreateUpdate, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            await using var conn = new NpgsqlConnection(pg!.ConnectionString);
            await conn.OpenAsync(ct);
            var list = new List<object>();
            await using var cmd = new NpgsqlCommand("SELECT sandbox_order_id, table_label, kot_number, subtotal_minor, tax_minor, grand_total_minor, receipt_banner, created_at_utc FROM public.sandbox_training_orders WHERE outlet_id = @oid ORDER BY created_at_utc DESC LIMIT 30;", conn);
            cmd.Parameters.AddWithValue("oid", lic.OutletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(new { sandboxOrderId = r.GetGuid(0), tableLabel = r.GetString(1), kotNumber = r.GetInt32(2), subtotalMinor = r.GetInt64(3), taxMinor = r.GetInt64(4), grandTotalMinor = r.GetInt64(5), receiptBanner = r.GetString(6), createdAtUtc = r.GetFieldValue<DateTimeOffset>(7) });
            return Results.Ok(list);
        });

        app.MapPost("/api/local-pos/sandbox/orders", async ([FromBody] SandboxOrderHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.StaffTrainingSandbox, true, Permissions.OrderCreateUpdate, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            return Results.Ok(await pg!.DirectAndPrepaid.CreateSandboxTrainingOrderAsync(lic.OutletId, actor!.UserId, body.TableLabel, body.Lines, ct));
        });

        app.MapDelete("/api/local-pos/sandbox/orders", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.StaffTrainingSandbox, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            await using var conn = new NpgsqlConnection(pg!.ConnectionString);
            await conn.OpenAsync(ct);
            await using var cmd = new NpgsqlCommand("DELETE FROM public.sandbox_training_orders WHERE outlet_id = @oid;", conn);
            cmd.Parameters.AddWithValue("oid", lic.OutletId);
            var cleared = await cmd.ExecuteNonQueryAsync(ct);
            return Results.Ok(new { cleared });
        });

        // ==================== #21 Batch 2 Screens: Manager Self-Toggles, Visual Floor Editor, Attendance & Payroll ====================
        app.MapGet("/api/local-pos/modules/effective", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogRead, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var known = typeof(PlatformModuleFlags).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
                .Where(f => f.FieldType == typeof(string))
                .Select(f => (string)f.GetValue(null)!)
                .ToArray();
            var adminSet = new HashSet<string>(lic.EnabledModules, StringComparer.OrdinalIgnoreCase);
            return Results.Ok(await pg!.DirectAndPrepaid.GetEffectiveModulesAsync(lic.OutletId, adminSet, known, ct));
        });

        app.MapPost("/api/local-pos/modules/self-toggle", async ([FromBody] ManagerSelfToggleHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            if (actor!.Role is not (StaffRole.Owner or StaffRole.Manager))
                return Results.Json(new { code = "MANAGER_OR_OWNER_REQUIRED" }, statusCode: 403);
            var adminSet = new HashSet<string>(lic.EnabledModules, StringComparer.OrdinalIgnoreCase);
            try
            {
                var res = await pg!.DirectAndPrepaid.SetManagerLocalModuleToggleAsync(lic.TenantId, lic.OutletId, actor!.UserId, actor.TerminalId ?? lic.OutletId, adminSet, body.ModuleKey, body.EnableLocally, ct);
                return Results.Ok(res);
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("ADMIN_ENTITLEMENT_REQUIRED", StringComparison.Ordinal))
            {
                return Results.Json(new { code = "ADMIN_ENTITLEMENT_REQUIRED", message = ex.Message }, statusCode: 403);
            }
        });

        app.MapGet("/api/local-pos/floor/tables", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderCreateUpdate, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            await using var conn = new NpgsqlConnection(pg!.ConnectionString);
            await conn.OpenAsync(ct);

            var nodes = new List<object>();
            await using (var cmd = new NpgsqlCommand(
                """
                SELECT table_id, table_code, floor_zone, seat_capacity, status,
                       canvas_x, canvas_y, width_px, height_px, shape, target_turn_minutes
                FROM public.dining_tables
                WHERE outlet_id = @oid
                ORDER BY floor_zone, table_code;
                """,
                conn))
            {
                cmd.Parameters.AddWithValue("oid", lic.OutletId);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    nodes.Add(new
                    {
                        tableId = r.GetGuid(0),
                        tableCode = r.GetString(1),
                        floorZone = r.GetString(2),
                        seatCapacity = r.GetInt32(3),
                        status = r.GetString(4),
                        canvasX = r.GetInt32(5),
                        canvasY = r.GetInt32(6),
                        canvasWidth = r.GetInt32(7),
                        canvasHeight = r.GetInt32(8),
                        shape = r.GetString(9),
                        targetTurnMinutes = r.GetInt32(10)
                    });
                }
            }

            var heatmap = await pg.AdvancedPos.GetLiveFloorHeatmapAsync(lic.OutletId, DateTimeOffset.UtcNow, ct);
            return Results.Ok(new { tables = nodes, heatmap });
        });

        app.MapPost("/api/local-pos/floor/tables", async ([FromBody] UpsertFloorTableHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            if (string.IsNullOrWhiteSpace(body.TableCode)) return Results.BadRequest(new { code = "TABLE_CODE_REQUIRED" });
            var pg = auth.Pg!;
            var lic = auth.Lic;
            var code = body.TableCode.Trim().ToUpperInvariant();
            var zone = string.IsNullOrWhiteSpace(body.FloorZone) ? "Main Hall" : body.FloorZone.Trim();
            var seats = Math.Clamp(body.SeatCapacity, 1, 32);
            var shape = string.IsNullOrWhiteSpace(body.Shape) ? "RECT" : body.Shape.Trim().ToUpperInvariant();
            var turnMin = body.TargetTurnMinutes is >= 10 and <= 360 ? body.TargetTurnMinutes.Value : 45;

            await using var conn = new Npgsql.NpgsqlConnection(pg.ConnectionString);
            await conn.OpenAsync(ct);
            var tid = Pinnacle.Domain.Security.UuidV7.NewGuid();
            await using var cmd = new Npgsql.NpgsqlCommand(
                @"INSERT INTO public.dining_tables
                  (table_id, outlet_id, table_code, floor_zone, seat_capacity, status, shape, target_turn_minutes)
                  VALUES (@tid, @oid, @code, @zone, @seats, 'VACANT', @shape, @turn)
                  ON CONFLICT (outlet_id, table_code) DO UPDATE SET
                    floor_zone = EXCLUDED.floor_zone,
                    seat_capacity = EXCLUDED.seat_capacity,
                    shape = EXCLUDED.shape,
                    target_turn_minutes = EXCLUDED.target_turn_minutes
                  RETURNING table_id;",
                conn);
            cmd.Parameters.AddWithValue("tid", tid);
            cmd.Parameters.AddWithValue("oid", lic.OutletId);
            cmd.Parameters.AddWithValue("code", code);
            cmd.Parameters.AddWithValue("zone", zone);
            cmd.Parameters.AddWithValue("seats", seats);
            cmd.Parameters.AddWithValue("shape", shape);
            cmd.Parameters.AddWithValue("turn", turnMin);
            var savedId = (Guid)(await cmd.ExecuteScalarAsync(ct) ?? tid);
            return Results.Ok(new { tableId = savedId, tableCode = code, floorZone = zone, seatCapacity = seats, shape, targetTurnMinutes = turnMin });
        });

        app.MapPost("/api/local-pos/floor/layout", async ([FromBody] IReadOnlyList<TableLayoutNode> nodes, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            await pg!.AdvancedPos.SaveFloorPlanLayoutAsync(lic.OutletId, nodes, ct);
            return Results.Ok(new { saved = nodes.Count });
        });

        app.MapGet("/api/local-pos/attendance/overview", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.ReportingView, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var punches = await pg!.Attendance.ListRecentPunchesAsync(lic.OutletId, 50, ct);
            var end = DateOnly.FromDateTime(DateTime.UtcNow);
            var start = end.AddDays(-30);
            var payroll = await pg.Attendance.ComputeAndExportMonthlyPayrollAsync(lic.OutletId, start, end, ct);
            return Results.Ok(new { punches, payroll });
        });

        app.MapGet("/api/local-pos/attendance/payroll.csv", async ([FromQuery] DateOnly? start, [FromQuery] DateOnly? end, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.ReportingView, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var e = end ?? DateOnly.FromDateTime(DateTime.UtcNow);
            var s = start ?? e.AddDays(-30);
            var report = await pg!.Attendance.ComputeAndExportMonthlyPayrollAsync(lic.OutletId, s, e, ct);
            return Results.File(System.Text.Encoding.UTF8.GetBytes(report.CsvContent), "text/csv; charset=utf-8", $"pinnacle-payroll-{s:yyyyMMdd}-{e:yyyyMMdd}.csv");
        });

        app.MapPost("/api/local-pos/attendance/punch-demo", async ([FromBody] DemoAttendancePunchHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.AttendanceQrDelegateGrant, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor!;
            var res = await pg!.Attendance.SubmitManagerMissedPunchOverrideAsync(actor, lic.OutletId, body.EmployeeUserId, body.PunchType, DateTimeOffset.UtcNow, body.Reason, UuidV7.NewGuid(), ct);
            return Results.Ok(res);
        });

        // ==================== Slice 1: Store Behavioral Config & Presets ====================
        app.MapGet("/api/local-pos/store-config", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var lic = licSync.GetStatusSnapshot();
            var pg = ctx.RequestServices.GetService<LocalPosPhase1Endpoints.OutletPgRegistry>();
            if (pg is null)
            {
                return Results.Ok(new { pgBacked = false, config = lic.StoreProfile, auditLogs = Array.Empty<StoreProfileAuditEntry>() });
            }

            var staffCheck = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, requireStaffSubject: true,
                requiredPermission: null, checkLicense: false, requirePg: false, ct: ct);
            if (!staffCheck.Allowed)
            {
                return Results.Ok(new { pgBacked = true, config = lic.StoreProfile, auditLogs = Array.Empty<StoreProfileAuditEntry>() });
            }

            await pg.StoreConfig.UpsertSyncedFromCloudAsync(lic.TenantId, lic.OutletId, lic.StoreProfile, ct);
            var cfg = await pg.StoreConfig.GetOrInitializeAsync(lic.TenantId, lic.OutletId, ct);
            var canViewAudits = RbacPolicyEngine.Evaluate(staffCheck.Actor!, lic.OutletId, Permissions.ReportingView, DateTimeOffset.UtcNow).Allowed;
            var logs = canViewAudits
                ? await pg.StoreConfig.ListAuditLogsAsync(lic.OutletId, 20, ct)
                : Array.Empty<StoreProfileAuditEntry>();
            return Results.Ok(new { pgBacked = true, config = cfg, auditLogs = logs });
        });

        app.MapPut("/api/local-pos/store-config", async ([FromBody] LocalStoreConfigUpdateHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            if (actor!.Role is not (StaffRole.Owner or StaffRole.Manager))
                return Results.Json(new { code = "OWNER_OR_MANAGER_REQUIRED", message = "Only Owner or Manager can alter store behavioral profile." }, statusCode: 403);
            if (string.IsNullOrWhiteSpace(body.Reason))
                return Results.BadRequest(new { code = "AUDIT_REASON_REQUIRED", message = "Audit reason is mandatory." });

            var updated = await pg!.StoreConfig.UpdateConfigAsync(new UpdateStoreProfileFlagsRequest(
                lic.TenantId,
                lic.OutletId,
                actor.UserId,
                actor.TerminalId ?? lic.OutletId,
                DateTimeOffset.UtcNow,
                body.Reason,
                body.BusinessProfile,
                body.ApplyPresetDefaults,
                body.DeploymentMode,
                body.BillingFlow,
                body.KotTrigger,
                body.UiLayout,
                body.ReceiptPolicy,
                body.TokenDisplayEnabled,
                body.WeighingScaleEnabled,
                body.BarcodeScanEnabled,
                body.PreordersEnabled,
                body.MultiBrandEnabled,
                body.OpenTabsEnabled,
                body.LiquorMlInventoryEnabled,
                body.VendorSplitEnabled,
                body.MealSubscriptionsEnabled), ct);

            licSync.UpdateLocalStoreProfileCache(updated);
            return Results.Ok(new { config = updated });
        });

        // ==================== Slice 2: Atomic Pay-First Checkout & Token Queue ====================
        app.MapPost("/api/local-pos/orders/pay-first-checkout", async (
            [FromBody] PayFirstCheckoutHttpRequest body,
            HttpContext ctx,
            LocalLicenseAndSyncEngine licSync,
            CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;

            var capDecision = Pinnacle.Domain.Security.RbacPolicyEngine.EvaluateDiscountCap(
                actor!, lic!.OutletId, body.OrderDiscountBps, DateTimeOffset.UtcNow);
            if (!capDecision.Allowed)
            {
                return Results.Json(new { code = capDecision.DenialCode, message = capDecision.Message }, statusCode: 403);
            }

            var shiftId = body.ShiftId ?? await pg!.PayFirst.GetActiveOpenShiftIdAsync(lic.OutletId, ct);
            if (!shiftId.HasValue)
            {
                return Results.BadRequest(new { code = "NO_OPEN_SHIFT", message = "Open a register shift before processing pay-first checkout." });
            }

            var storeConfig = await pg!.StoreConfig.GetOrInitializeAsync(lic.TenantId, lic.OutletId, ct);
            licSync.UpdateLocalStoreProfileCache(storeConfig);

            var lines = (body.Lines ?? Array.Empty<PayFirstLineHttpRequest>())
                .Select(l => new PayFirstOrderLineInput(
                    l.ItemId,
                    l.ItemName,
                    l.QuantityOrWeight,
                    l.UnitPriceMinor,
                    l.TaxRateBps,
                    string.IsNullOrWhiteSpace(l.HsnSacCode) ? "996331" : l.HsnSacCode,
                    string.IsNullOrWhiteSpace(l.KitchenStation) ? "Main Kitchen" : l.KitchenStation,
                    l.IsTaxInclusive))
                .ToList();

            var req = new PayFirstCheckoutRequest(
                body.IdempotencyKey ?? Pinnacle.Domain.Security.UuidV7.NewGuid(),
                lic.TenantId,
                lic.OutletId,
                shiftId.Value,
                actor!.UserId,
                actor.TerminalId ?? lic.OutletId,
                string.IsNullOrWhiteSpace(body.Channel) ? "COUNTER" : body.Channel.Trim().ToUpperInvariant(),
                string.IsNullOrWhiteSpace(body.SeriesPrefix) ? "INV" : body.SeriesPrefix.Trim().ToUpperInvariant(),
                string.IsNullOrWhiteSpace(body.JurisdictionPackId) ? "IN-GST-DPDP" : body.JurisdictionPackId,
                string.IsNullOrWhiteSpace(body.CurrencyCode) ? "INR" : body.CurrencyCode,
                storeConfig,
                lines,
                body.Tenders ?? Array.Empty<SplitTenderAllocation>(),
                body.OrderDiscountBps,
                body.TableOrLabel,
                body.B2bDetails);

            try
            {
                var result = await pg.PayFirst.ExecuteAtomicCheckoutAsync(req, ct);
                return Results.Ok(result);
            }
            catch (InvalidOperationException ex)
            {
                var code = ex.Message.Contains(':', StringComparison.Ordinal) ? ex.Message[..ex.Message.IndexOf(':')] : "PAY_FIRST_ERROR";
                var status = code is "INSUFFICIENT_STOCK_AUTO_86" or "ITEM_86_UNAVAILABLE" ? 409 : 400;
                return Results.Json(new { code, message = ex.Message }, statusCode: status);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { code = "INVALID_CHECKOUT_REQUEST", message = ex.Message });
            }
        });

        app.MapGet("/api/local-pos/tokens", async (
            HttpContext ctx,
            LocalLicenseAndSyncEngine licSync,
            bool includeCollected = false,
            CancellationToken ct = default) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, requireStaffSubject: false, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;

            var tokens = await pg!.PayFirst.ListActiveTokenQueueAsync(lic!.OutletId, DateTimeOffset.UtcNow, includeCollected, ct);
            var bdate = await pg.PayFirst.GetOutletBusinessDateAsync(lic.OutletId, DateTimeOffset.UtcNow, ct);
            return Results.Ok(new
            {
                businessDate = bdate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                tokens
            });
        });

        app.MapPost("/api/local-pos/tokens/{tokenId:guid}/status", async (
            Guid tokenId,
            [FromBody] TokenStatusUpdateHttpRequest body,
            HttpContext ctx,
            LocalLicenseAndSyncEngine licSync,
            CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderFireKot, Permissions.KitchenTicketBumpRecall, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;

            try
            {
                var updated = await pg!.PayFirst.UpdateTokenStatusAsync(lic.OutletId, tokenId, body.NextStatus, DateTimeOffset.UtcNow, ct);
                return Results.Ok(new { token = updated });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { code = "TOKEN_NOT_FOUND", message = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { code = "INVALID_TOKEN_STATUS", message = ex.Message });
            }
        });

        app.MapGet("/api/local-pos/tokens/stream", async (
            HttpContext ctx,
            LocalLicenseAndSyncEngine licSync,
            CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, requireStaffSubject: false, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;

            ctx.Response.Headers.CacheControl = "no-cache";
            ctx.Response.Headers.Connection = "keep-alive";
            ctx.Response.ContentType = "text/event-stream; charset=utf-8";

            var jsonOpts = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
            var bdate = await pg!.PayFirst.GetOutletBusinessDateAsync(lic!.OutletId, DateTimeOffset.UtcNow, ct);
            var initialTokens = await pg.PayFirst.ListActiveTokenQueueAsync(lic.OutletId, DateTimeOffset.UtcNow, includeCollected: false, ct);
            var snapshotPayload = System.Text.Json.JsonSerializer.Serialize(new
            {
                businessDate = bdate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                tokens = initialTokens
            }, jsonOpts);

            await ctx.Response.WriteAsync($"event: snapshot\ndata: {snapshotPayload}\n\n", ct);
            await ctx.Response.Body.FlushAsync(ct);

            var channel = System.Threading.Channels.Channel.CreateUnbounded<TokenQueueItem>();
            void OnTokenUpdated(TokenQueueItem item)
            {
                if (item.OutletId == lic.OutletId)
                {
                    channel.Writer.TryWrite(item);
                }
            }

            pg.PayFirst.TokenQueueUpdated += OnTokenUpdated;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    using var keepAliveCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    keepAliveCts.CancelAfter(TimeSpan.FromSeconds(15));
                    try
                    {
                        var item = await channel.Reader.ReadAsync(keepAliveCts.Token);
                        var updateJson = System.Text.Json.JsonSerializer.Serialize(item, jsonOpts);
                        await ctx.Response.WriteAsync($"event: token_update\ndata: {updateJson}\n\n", ct);
                        await ctx.Response.Body.FlushAsync(ct);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        await ctx.Response.WriteAsync(": keepalive\n\n", ct);
                        await ctx.Response.Body.FlushAsync(ct);
                    }
                }
            }
            finally
            {
                pg.PayFirst.TokenQueueUpdated -= OnTokenUpdated;
                channel.Writer.TryComplete();
            }

            return Results.Empty;
        });
    }
}
