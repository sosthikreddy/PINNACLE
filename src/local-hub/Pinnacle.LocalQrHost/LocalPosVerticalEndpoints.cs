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

using Microsoft.AspNetCore.Mvc;
using Pinnacle.Data.Pos;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;

namespace Pinnacle.LocalQrHost;

public sealed record BookPreorderHttpRequest(
    Guid? IdempotencyKey,
    Guid? CustomerId,
    Guid? ShiftId,
    DateTimeOffset PickupDatetimeUtc,
    string CustomSpecsJson,
    long EstimatedTotalMinor,
    long AdvancePaidMinor,
    string? AdvanceTenderMode);

public sealed record TransitionPreorderHttpRequest(string NextStatus, string? Reason);

public sealed record FulfillPreorderHttpRequest(
    Guid? IdempotencyKey,
    Guid? ShiftId,
    string? SeriesPrefix,
    string? JurisdictionPackId,
    string? CurrencyCode,
    IReadOnlyList<PayFirstLineHttpRequest> FinalLines,
    IReadOnlyList<SplitTenderAllocation> BalanceTenders,
    Pinnacle.Data.Ledger.B2bGstinDetails? B2bDetails = null);

public sealed record ScaleTarePriceHttpRequest(decimal TareWeightGrams, long PricePerKgMinor, decimal? GrossWeightGrams);
public sealed record ParseScaleBarcodeHttpRequest(string Barcode);
public sealed record BarcodePrefixRuleHttpRequest(string PrefixDigits, string EmbeddedType, int SkuDigits = 5, int ValueDigits = 5);

public sealed record UpsertVirtualBrandHttpRequest(
    string BrandCode,
    string BrandName,
    string ReceiptHeaderLine1,
    string? ReceiptHeaderLine2,
    string? GstinOverride,
    string? LogoUrl,
    string? AggregatorStoreIdsJson);

public sealed record MapVirtualBrandItemHttpRequest(Guid MasterItemId, string BrandDisplayName, long BrandPriceMinor, string? KitchenStationOverride);

public sealed record VirtualBrandCheckoutHttpRequest(
    Guid? IdempotencyKey,
    Guid? ShiftId,
    Guid BrandId,
    string? Channel,
    IReadOnlyList<VirtualBrandOrderLineInput> Lines,
    IReadOnlyList<SplitTenderAllocation> Tenders);

public sealed record UpsertVendorStallHttpRequest(string StallCode, string StallName, string KotStationId, int CommissionBps, string? KotPrinterIp);
public sealed record AssignVendorItemHttpRequest(Guid ItemId, Guid StallId);
public sealed record FoodCourtCheckoutHttpRequest(Guid? IdempotencyKey, Guid? ShiftId, bool IssueToken, IReadOnlyList<FoodCourtOrderLineInput> Lines, IReadOnlyList<SplitTenderAllocation> Tenders);

public sealed record OpenBarTabHttpRequest(Guid? IdempotencyKey, Guid? ShiftId, Guid? ExistingTabId, string TabLabel, string? GuestName, IReadOnlyList<BarTabLineAddInput> Lines);
public sealed record TransferBarTabHttpRequest(Guid DiningTableId, string NewTabLabel);
public sealed record PartialSplitTabHttpRequest(Guid? IdempotencyKey, Guid? ShiftId, IReadOnlyList<Guid> OrderLineIdsToSettle, IReadOnlyList<SplitTenderAllocation> Tenders);
public sealed record LiquorBottleIntakeHttpRequest(Guid StockItemId, string LotCode, int BottleCapacityMl = 750, DateTimeOffset? ExpiresAtUtc = null);
public sealed record LiquorDipHttpRequest(Guid BottleId, int PhysicalRemainingMl, string Reason);
public sealed record CreateCateringEventHttpRequest(Guid? CustomerId, string EventName, DateTimeOffset EventDateUtc, int Headcount, long QuotedTotalMinor, IReadOnlyList<CateringDishSpecInput> Dishes);
public sealed record RecordMilestoneHttpRequest(Guid? IdempotencyKey, Guid? ShiftId, string MilestoneLabel, long AmountMinor, string? TenderMode);
public sealed record CompleteCateringHttpRequest(Guid? IdempotencyKey, Guid? ShiftId, IReadOnlyList<SplitTenderAllocation> BalanceTenders, int TaxRateBps = 500);
public sealed record MessCheckInHttpRequest(Guid? IdempotencyKey, string? QrPackCode, string? CustomerPhone);

public static class LocalPosVerticalEndpoints
{
    public static void MapVerticalEndpoints(WebApplication app, string? ownerMenuPin)
    {
        // ==================== Slice 4: Bakery Pre-Orders, Scale Tare & Barcodes ====================
        app.MapGet("/api/local-pos/bakery/preorders", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, string? status = null, CancellationToken ct = default) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderCreateUpdate, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.BakeryScale.ListPreordersAsync(lic!.OutletId, status, ct));
        });

        app.MapPost("/api/local-pos/bakery/preorders", async ([FromBody] BookPreorderHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            var shiftId = body.ShiftId ?? await pg!.PayFirst.GetActiveOpenShiftIdAsync(lic!.OutletId, ct);
            try
            {
                return Results.Ok(await pg!.BakeryScale.BookPreorderAsync(new BookBakeryPreorderRequest(
                    body.IdempotencyKey ?? UuidV7.NewGuid(), lic!.TenantId, lic.OutletId, body.CustomerId, shiftId,
                    actor!.UserId, actor.TerminalId ?? lic.OutletId, body.PickupDatetimeUtc, body.CustomSpecsJson,
                    body.EstimatedTotalMinor, body.AdvancePaidMinor, body.AdvanceTenderMode ?? "CASH"), ct));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { code = "PREORDER_BOOK_ERROR", message = ex.Message });
            }
        });

        app.MapPost("/api/local-pos/bakery/preorders/{preorderId:guid}/status", async (Guid preorderId, [FromBody] TransitionPreorderHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderFireKot, Permissions.KitchenTicketBumpRecall, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            try
            {
                return Results.Ok(await pg!.BakeryScale.TransitionPreorderStatusAsync(
                    lic!.TenantId, lic.OutletId, preorderId, body.NextStatus, actor!.UserId, actor.TerminalId ?? lic.OutletId, body.Reason ?? "Counter transition", ct));
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { code = "PREORDER_NOT_FOUND", message = ex.Message }); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return Results.BadRequest(new { code = "PREORDER_STATUS_ERROR", message = ex.Message }); }
        });

        app.MapPost("/api/local-pos/bakery/preorders/{preorderId:guid}/fulfill", async (Guid preorderId, [FromBody] FulfillPreorderHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            var shiftId = body.ShiftId ?? await pg!.PayFirst.GetActiveOpenShiftIdAsync(lic!.OutletId, ct);
            if (!shiftId.HasValue) return Results.BadRequest(new { code = "NO_OPEN_SHIFT" });

            var lines = (body.FinalLines ?? Array.Empty<PayFirstLineHttpRequest>())
                .Select(l => new PayFirstOrderLineInput(l.ItemId, l.ItemName, l.QuantityOrWeight, l.UnitPriceMinor, l.TaxRateBps, l.HsnSacCode ?? "1905", l.KitchenStation ?? "Bakery", l.IsTaxInclusive))
                .ToList();
            try
            {
                return Results.Ok(await pg!.BakeryScale.FulfillAndSettlePreorderAsync(new FulfillPreorderRequest(
                    body.IdempotencyKey ?? UuidV7.NewGuid(), lic!.TenantId, lic.OutletId, preorderId, shiftId.Value,
                    actor!.UserId, actor.TerminalId ?? lic.OutletId, body.SeriesPrefix ?? "INV", body.JurisdictionPackId ?? "IN-GST-DPDP",
                    body.CurrencyCode ?? "INR", lines, body.BalanceTenders ?? Array.Empty<SplitTenderAllocation>(), body.B2bDetails), ct));
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { code = "PREORDER_NOT_FOUND", message = ex.Message }); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return Results.BadRequest(new { code = "PREORDER_FULFILL_ERROR", message = ex.Message }); }
        });

        app.MapPost("/api/local-pos/scale/tare-price", async ([FromBody] ScaleTarePriceHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderCreateUpdate, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            try { return Results.Ok(await pg!.BakeryScale.ReadScaleAndComputeTarePriceAsync(body.TareWeightGrams, body.PricePerKgMinor, body.GrossWeightGrams, ct)); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return Results.BadRequest(new { code = "SCALE_PRICE_ERROR", message = ex.Message }); }
        });

        app.MapPost("/api/local-pos/scale/barcode-rules", async ([FromBody] BarcodePrefixRuleHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            try
            {
                await pg!.BakeryScale.UpsertBarcodePrefixRuleAsync(lic!.OutletId, body.PrefixDigits, body.EmbeddedType, body.SkuDigits, body.ValueDigits, ct);
                return Results.Ok(new { saved = true, body.PrefixDigits });
            }
            catch (ArgumentException ex) { return Results.BadRequest(new { code = "BARCODE_RULE_ERROR", message = ex.Message }); }
        });

        app.MapPost("/api/local-pos/scale/parse-barcode", async ([FromBody] ParseScaleBarcodeHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderCreateUpdate, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            try { return Results.Ok(await pg!.BakeryScale.ParseBarcodeForOutletAsync(lic!.OutletId, body.Barcode, ct)); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return Results.BadRequest(new { code = "BARCODE_PARSE_ERROR", message = ex.Message }); }
        });

        // ==================== Slice 5: Cloud Kitchen Virtual Brands & Food Court Stalls ====================
        app.MapGet("/api/local-pos/cloud-kitchen/brands", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogRead, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.CloudKitchenAndCourt.ListVirtualBrandsAsync(lic!.OutletId, ct));
        });

        app.MapPost("/api/local-pos/cloud-kitchen/brands", async ([FromBody] UpsertVirtualBrandHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.CloudKitchenAndCourt.UpsertVirtualBrandAsync(
                lic!.OutletId, body.BrandCode, body.BrandName, body.ReceiptHeaderLine1, body.ReceiptHeaderLine2,
                body.GstinOverride, body.LogoUrl, body.AggregatorStoreIdsJson ?? "{}", ct));
        });

        app.MapGet("/api/local-pos/cloud-kitchen/brands/{brandId:guid}/items", async (Guid brandId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogRead, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.CloudKitchenAndCourt.GetBrandMenuWithLive86Async(lic!.OutletId, brandId, ct));
        });

        app.MapPost("/api/local-pos/cloud-kitchen/brands/{brandId:guid}/items", async (Guid brandId, [FromBody] MapVirtualBrandItemHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            await pg!.CloudKitchenAndCourt.MapBrandMenuItemAsync(lic!.OutletId, brandId, body.MasterItemId, body.BrandDisplayName, body.BrandPriceMinor, body.KitchenStationOverride, ct);
            return Results.Ok(new { mapped = true });
        });

        app.MapPost("/api/local-pos/cloud-kitchen/checkout", async ([FromBody] VirtualBrandCheckoutHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            var shiftId = body.ShiftId ?? await pg!.PayFirst.GetActiveOpenShiftIdAsync(lic!.OutletId, ct);
            if (!shiftId.HasValue) return Results.BadRequest(new { code = "NO_OPEN_SHIFT" });
            try
            {
                return Results.Ok(await pg!.CloudKitchenAndCourt.CheckoutVirtualBrandOrderAsync(new VirtualBrandCheckoutRequest(
                    body.IdempotencyKey ?? UuidV7.NewGuid(), lic!.TenantId, lic.OutletId, shiftId.Value, body.BrandId,
                    actor!.UserId, actor.TerminalId ?? lic.OutletId, body.Channel ?? "AGGREGATOR", "INV", "IN-GST-DPDP", "INR",
                    body.Lines ?? Array.Empty<VirtualBrandOrderLineInput>(), body.Tenders ?? Array.Empty<SplitTenderAllocation>()), ct));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
            {
                return Results.BadRequest(new { code = "VIRTUAL_BRAND_CHECKOUT_ERROR", message = ex.Message });
            }
        });

        app.MapGet("/api/local-pos/food-court/stalls", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogRead, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.CloudKitchenAndCourt.ListVendorStallsAsync(lic!.OutletId, ct));
        });

        app.MapPost("/api/local-pos/food-court/stalls", async ([FromBody] UpsertVendorStallHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.CloudKitchenAndCourt.UpsertVendorStallAsync(lic!.OutletId, body.StallCode, body.StallName, body.KotStationId, body.CommissionBps, body.KotPrinterIp, ct));
        });

        app.MapPost("/api/local-pos/food-court/assign-item", async ([FromBody] AssignVendorItemHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            await pg!.CloudKitchenAndCourt.AssignMenuItemToStallAsync(lic!.OutletId, body.ItemId, body.StallId, ct);
            return Results.Ok(new { assigned = true });
        });

        app.MapPost("/api/local-pos/food-court/checkout", async ([FromBody] FoodCourtCheckoutHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            var shiftId = body.ShiftId ?? await pg!.PayFirst.GetActiveOpenShiftIdAsync(lic!.OutletId, ct);
            if (!shiftId.HasValue) return Results.BadRequest(new { code = "NO_OPEN_SHIFT" });
            try
            {
                return Results.Ok(await pg!.CloudKitchenAndCourt.CheckoutFoodCourtOrderAsync(new FoodCourtCheckoutRequest(
                    body.IdempotencyKey ?? UuidV7.NewGuid(), lic!.TenantId, lic.OutletId, shiftId.Value,
                    actor!.UserId, actor.TerminalId ?? lic.OutletId, "INV", "IN-GST-DPDP", "INR", body.IssueToken,
                    body.Lines ?? Array.Empty<FoodCourtOrderLineInput>(), body.Tenders ?? Array.Empty<SplitTenderAllocation>()), ct));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { code = "FOOD_COURT_CHECKOUT_ERROR", message = ex.Message });
            }
        });

        app.MapGet("/api/local-pos/food-court/payouts", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, Guid? stallId = null, CancellationToken ct = default) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.ReportingView, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.CloudKitchenAndCourt.GetVendorPayoutSummaryAsync(lic!.OutletId, stallId, null, null, ct));
        });

        // ==================== Slice 6: Bar Tabs, Liquor Bottles & Catering/Mess ====================
        app.MapGet("/api/local-pos/bar/tabs", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderCreateUpdate, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.BarAndCatering.ListOpenTabsWarningForShiftCloseAsync(lic!.OutletId, ct));
        });

        app.MapGet("/api/local-pos/bar/tabs/open-warning", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.ShiftOpenClose, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.BarAndCatering.ListOpenTabsWarningForShiftCloseAsync(lic!.OutletId, ct));
        });

        app.MapPost("/api/local-pos/bar/tabs", async ([FromBody] OpenBarTabHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderCreateUpdate, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var shiftId = body.ShiftId ?? await pg!.PayFirst.GetActiveOpenShiftIdAsync(lic!.OutletId, ct);
            if (!shiftId.HasValue) return Results.BadRequest(new { code = "NO_OPEN_SHIFT" });
            try
            {
                return Results.Ok(await pg!.BarAndCatering.OpenOrAppendBarTabAsync(new OpenBarTabRequest(
                    body.IdempotencyKey ?? UuidV7.NewGuid(), lic!.OutletId, shiftId.Value, body.ExistingTabId, body.TabLabel, body.GuestName, body.Lines), ct));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
            {
                return Results.BadRequest(new { code = "BAR_TAB_ERROR", message = ex.Message });
            }
        });

        app.MapPost("/api/local-pos/bar/tabs/{tabId:guid}/transfer", async (Guid tabId, [FromBody] TransferBarTabHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderTableMerge, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.BarAndCatering.TransferBarTabToTableAsync(lic!.OutletId, tabId, body.DiningTableId, body.NewTabLabel, ct));
        });

        app.MapPost("/api/local-pos/bar/tabs/{tabId:guid}/partial-split", async (Guid tabId, [FromBody] PartialSplitTabHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            var shiftId = body.ShiftId ?? await pg!.PayFirst.GetActiveOpenShiftIdAsync(lic!.OutletId, ct);
            if (!shiftId.HasValue) return Results.BadRequest(new { code = "NO_OPEN_SHIFT" });
            try
            {
                return Results.Ok(await pg!.BarAndCatering.PartialSplitSettleBarTabAsync(new PartialSplitBarTabRequest(
                    body.IdempotencyKey ?? UuidV7.NewGuid(), lic!.TenantId, lic.OutletId, shiftId.Value, tabId,
                    actor!.UserId, actor.TerminalId ?? lic.OutletId, body.OrderLineIdsToSettle, body.Tenders), ct));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
            {
                return Results.BadRequest(new { code = "BAR_SPLIT_ERROR", message = ex.Message });
            }
        });

        app.MapGet("/api/local-pos/bar/liquor/bottles", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, Guid? stockItemId = null, CancellationToken ct = default) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.BarAndCatering.ListLiquorBottlesAsync(lic!.OutletId, stockItemId, ct));
        });

        app.MapPost("/api/local-pos/bar/liquor/bottles", async ([FromBody] LiquorBottleIntakeHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var id = await pg!.BarAndCatering.AddLiquorBottleIntakeAsync(lic!.OutletId, body.StockItemId, body.LotCode, body.BottleCapacityMl, body.ExpiresAtUtc, null, ct);
            return Results.Ok(new { bottleId = id });
        });

        app.MapPost("/api/local-pos/bar/liquor/dip-variance", async ([FromBody] LiquorDipHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            return Results.Ok(await pg!.BarAndCatering.RecordShiftLiquorDipVarianceAsync(
                UuidV7.NewGuid(), lic!.TenantId, lic.OutletId, body.BottleId, body.PhysicalRemainingMl, actor!.UserId, actor.TerminalId ?? lic.OutletId, body.Reason, null, ct));
        });

        app.MapGet("/api/local-pos/catering/events", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            await using var conn = new Npgsql.NpgsqlConnection(pg!.ConnectionString);
            await conn.OpenAsync(ct);
            var list = new List<object>();
            await using var cmd = new Npgsql.NpgsqlCommand(
                @"SELECT event_id, event_name, event_date_utc, headcount, quoted_total_minor, advance_collected_minor, status, final_invoice_id, created_at_utc
                  FROM public.catering_events
                  WHERE outlet_id = @oid
                  ORDER BY event_date_utc DESC, created_at_utc DESC
                  LIMIT 50;",
                conn);
            cmd.Parameters.AddWithValue("oid", lic!.OutletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new
                {
                    eventId = r.GetGuid(0),
                    eventName = r.GetString(1),
                    eventDateUtc = r.GetFieldValue<DateTimeOffset>(2),
                    headcount = r.GetInt32(3),
                    quotedTotalMinor = r.GetInt64(4),
                    advanceCollectedMinor = r.GetInt64(5),
                    status = r.GetString(6),
                    finalInvoiceId = r.IsDBNull(7) ? (Guid?)null : r.GetGuid(7),
                    createdAtUtc = r.GetFieldValue<DateTimeOffset>(8)
                });
            }
            return Results.Ok(list);
        });

        app.MapPost("/api/local-pos/catering/events", async ([FromBody] CreateCateringEventHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var eventId = await pg!.BarAndCatering.CreateCateringEventAsync(new CreateCateringEventRequest(
                lic!.OutletId, body.CustomerId, body.EventName, body.EventDateUtc, body.Headcount, body.QuotedTotalMinor, body.Dishes), ct);
            return Results.Ok(new { eventId });
        });

        app.MapGet("/api/local-pos/catering/events/{eventId:guid}/demand-preview", async (Guid eventId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.InventoryManage, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            return Results.Ok(await pg!.BarAndCatering.PreviewCateringIngredientDemandAsync(lic!.OutletId, eventId, ct));
        });

        app.MapPost("/api/local-pos/catering/events/{eventId:guid}/milestones", async (Guid eventId, [FromBody] RecordMilestoneHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var shiftId = body.ShiftId ?? await pg!.PayFirst.GetActiveOpenShiftIdAsync(lic!.OutletId, ct);
            if (!shiftId.HasValue) return Results.BadRequest(new { code = "NO_OPEN_SHIFT" });
            return Results.Ok(await pg!.BarAndCatering.RecordCateringMilestonePaymentAsync(
                body.IdempotencyKey ?? UuidV7.NewGuid(), lic!.OutletId, eventId, shiftId.Value, body.MilestoneLabel, body.AmountMinor, body.TenderMode ?? "CASH", null, ct));
        });

        app.MapPost("/api/local-pos/catering/events/{eventId:guid}/complete", async (Guid eventId, [FromBody] CompleteCateringHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            var actor = auth.Actor;
            var shiftId = body.ShiftId ?? await pg!.PayFirst.GetActiveOpenShiftIdAsync(lic!.OutletId, ct);
            if (!shiftId.HasValue) return Results.BadRequest(new { code = "NO_OPEN_SHIFT" });
            return Results.Ok(await pg!.BarAndCatering.CompleteCateringEventAsync(
                body.IdempotencyKey ?? UuidV7.NewGuid(), lic!.TenantId, lic.OutletId, eventId, shiftId.Value, actor!.UserId, actor.TerminalId ?? lic.OutletId, body.BalanceTenders, body.TaxRateBps, null, ct));
        });

        app.MapPost("/api/local-pos/mess/check-in", async ([FromBody] MessCheckInHttpRequest body, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderCreateUpdate, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg;
            var lic = auth.Lic;
            try
            {
                return Results.Ok(await pg!.BarAndCatering.CheckInMessPlanByQrOrPhoneAsync(
                    body.IdempotencyKey ?? UuidV7.NewGuid(), lic!.OutletId, body.QrPackCode, body.CustomerPhone, DateTimeOffset.UtcNow, ct));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { code = "MESS_CHECKIN_ERROR", message = ex.Message });
            }
        });
    }
}
