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

public sealed record ScaleTarePriceHttpRequest(
    decimal TareWeightGrams,
    long PricePerKgMinor,
    decimal? GrossWeightGrams);

public sealed record ParseScaleBarcodeHttpRequest(string Barcode);

public sealed record BarcodePrefixRuleHttpRequest(
    string PrefixDigits,
    string EmbeddedType,
    int SkuDigits = 5,
    int ValueDigits = 5);

public static class LocalPosVerticalEndpoints
{
    public static void MapVerticalEndpoints(WebApplication app, string? ownerMenuPin)
    {
        // ==================== Slice 4: Bakery Pre-Orders, Scale Tare & Barcodes ====================
        app.MapGet("/api/local-pos/bakery/preorders", async (
            HttpContext ctx,
            LocalLicenseAndSyncEngine licSync,
            string? status = null,
            CancellationToken ct = default) =>
        {
            if (!LocalPosPhase1Endpoints.TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, out var pg, out var lic, out _, out var deny))
                return deny!;
            return Results.Ok(await pg!.BakeryScale.ListPreordersAsync(lic!.OutletId, status, ct));
        });

        app.MapPost("/api/local-pos/bakery/preorders", async (
            [FromBody] BookPreorderHttpRequest body,
            HttpContext ctx,
            LocalLicenseAndSyncEngine licSync,
            CancellationToken ct) =>
        {
            if (!LocalPosPhase1Endpoints.TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, out var pg, out var lic, out var actor, out var deny))
                return deny!;

            var shiftId = body.ShiftId ?? await pg!.PayFirst.GetActiveOpenShiftIdAsync(lic!.OutletId, ct);
            try
            {
                var rec = await pg!.BakeryScale.BookPreorderAsync(new BookBakeryPreorderRequest(
                    body.IdempotencyKey ?? UuidV7.NewGuid(),
                    lic!.TenantId,
                    lic.OutletId,
                    body.CustomerId,
                    shiftId,
                    actor!.UserId,
                    actor.TerminalId ?? lic.OutletId,
                    body.PickupDatetimeUtc,
                    body.CustomSpecsJson,
                    body.EstimatedTotalMinor,
                    body.AdvancePaidMinor,
                    body.AdvanceTenderMode ?? "CASH"), ct);
                return Results.Ok(rec);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { code = "PREORDER_BOOK_ERROR", message = ex.Message });
            }
        });

        app.MapPost("/api/local-pos/bakery/preorders/{preorderId:guid}/status", async (
            Guid preorderId,
            [FromBody] TransitionPreorderHttpRequest body,
            HttpContext ctx,
            LocalLicenseAndSyncEngine licSync,
            CancellationToken ct) =>
        {
            if (!LocalPosPhase1Endpoints.TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, out var pg, out var lic, out var actor, out var deny))
                return deny!;
            try
            {
                var updated = await pg!.BakeryScale.TransitionPreorderStatusAsync(
                    lic!.TenantId, lic.OutletId, preorderId, body.NextStatus, actor!.UserId, actor.TerminalId ?? lic.OutletId,
                    body.Reason ?? "Counter transition", ct);
                return Results.Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { code = "PREORDER_NOT_FOUND", message = ex.Message });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { code = "PREORDER_STATUS_ERROR", message = ex.Message });
            }
        });

        app.MapPost("/api/local-pos/bakery/preorders/{preorderId:guid}/fulfill", async (
            Guid preorderId,
            [FromBody] FulfillPreorderHttpRequest body,
            HttpContext ctx,
            LocalLicenseAndSyncEngine licSync,
            CancellationToken ct) =>
        {
            if (!LocalPosPhase1Endpoints.TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, out var pg, out var lic, out var actor, out var deny))
                return deny!;

            var shiftId = body.ShiftId ?? await pg!.PayFirst.GetActiveOpenShiftIdAsync(lic!.OutletId, ct);
            if (!shiftId.HasValue)
            {
                return Results.BadRequest(new { code = "NO_OPEN_SHIFT", message = "Open a register shift to complete preorder pickup." });
            }

            var lines = (body.FinalLines ?? Array.Empty<PayFirstLineHttpRequest>())
                .Select(l => new PayFirstOrderLineInput(
                    l.ItemId, l.ItemName, l.QuantityOrWeight, l.UnitPriceMinor, l.TaxRateBps,
                    string.IsNullOrWhiteSpace(l.HsnSacCode) ? "1905" : l.HsnSacCode,
                    string.IsNullOrWhiteSpace(l.KitchenStation) ? "Bakery" : l.KitchenStation,
                    l.IsTaxInclusive))
                .ToList();

            try
            {
                var res = await pg!.BakeryScale.FulfillAndSettlePreorderAsync(new FulfillPreorderRequest(
                    body.IdempotencyKey ?? UuidV7.NewGuid(),
                    lic!.TenantId,
                    lic.OutletId,
                    preorderId,
                    shiftId.Value,
                    actor!.UserId,
                    actor.TerminalId ?? lic.OutletId,
                    string.IsNullOrWhiteSpace(body.SeriesPrefix) ? "INV" : body.SeriesPrefix,
                    string.IsNullOrWhiteSpace(body.JurisdictionPackId) ? "IN-GST-DPDP" : body.JurisdictionPackId,
                    string.IsNullOrWhiteSpace(body.CurrencyCode) ? "INR" : body.CurrencyCode,
                    lines,
                    body.BalanceTenders ?? Array.Empty<SplitTenderAllocation>(),
                    body.B2bDetails), ct);
                return Results.Ok(res);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { code = "PREORDER_NOT_FOUND", message = ex.Message });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { code = "PREORDER_FULFILL_ERROR", message = ex.Message });
            }
        });

        app.MapPost("/api/local-pos/scale/tare-price", async (
            [FromBody] ScaleTarePriceHttpRequest body,
            HttpContext ctx,
            LocalLicenseAndSyncEngine licSync,
            CancellationToken ct) =>
        {
            if (!LocalPosPhase1Endpoints.TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, out var pg, out _, out _, out var deny))
                return deny!;
            try
            {
                return Results.Ok(await pg!.BakeryScale.ReadScaleAndComputeTarePriceAsync(body.TareWeightGrams, body.PricePerKgMinor, body.GrossWeightGrams, ct));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { code = "SCALE_PRICE_ERROR", message = ex.Message });
            }
        });

        app.MapPost("/api/local-pos/scale/barcode-rules", async (
            [FromBody] BarcodePrefixRuleHttpRequest body,
            HttpContext ctx,
            LocalLicenseAndSyncEngine licSync,
            CancellationToken ct) =>
        {
            if (!LocalPosPhase1Endpoints.TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, out var pg, out var lic, out _, out var deny))
                return deny!;
            try
            {
                await pg!.BakeryScale.UpsertBarcodePrefixRuleAsync(lic!.OutletId, body.PrefixDigits, body.EmbeddedType, body.SkuDigits, body.ValueDigits, ct);
                return Results.Ok(new { saved = true, body.PrefixDigits });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { code = "BARCODE_RULE_ERROR", message = ex.Message });
            }
        });

        app.MapPost("/api/local-pos/scale/parse-barcode", async (
            [FromBody] ParseScaleBarcodeHttpRequest body,
            HttpContext ctx,
            LocalLicenseAndSyncEngine licSync,
            CancellationToken ct) =>
        {
            if (!LocalPosPhase1Endpoints.TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, out var pg, out var lic, out _, out var deny))
                return deny!;
            try
            {
                return Results.Ok(await pg!.BakeryScale.ParseBarcodeForOutletAsync(lic!.OutletId, body.Barcode, ct));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { code = "BARCODE_PARSE_ERROR", message = ex.Message });
            }
        });
    }
}
