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
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Pinnacle.Data.Aggregators;
using Pinnacle.Data.Backups;
using Pinnacle.Data.Commissary;
using Pinnacle.Data.Importing;
using Pinnacle.Data.Pos;
using Pinnacle.Data.Promotions;
using Pinnacle.Data.Reporting;
using Pinnacle.Domain.Analytics;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;

namespace Pinnacle.LocalQrHost;

public sealed record IssueCreditNoteHttpRequest(Guid OriginalInvoiceId, long RefundAmountMinor, string RefundTenderMode, string Reason);
public sealed record DistributeTipPoolHttpRequest(long TotalTipPoolMinor, IReadOnlyList<TipParticipantInputHttp> Participants);
public sealed record TipParticipantInputHttp(Guid EmployeeUserId, long WeightUnits);
public sealed record RiderCodSettlementHttpRequest(Guid RiderUserId, long ExpectedCodMinor, long CollectedCodMinor);
public sealed record ConfigureAggregatorHttpRequest(string AggregatorId, bool Enable, int CommissionRateBps = 2200);
public sealed record ToggleAggregatorBusyHttpRequest(string AggregatorId, bool BusyEnabled, int DurationMinutes = 30);
public sealed record MapAggregatorSkuHttpRequest(string AggregatorId, string ExternalSkuId, Guid MenuItemId);
public sealed record VerifyRiderOtpHttpRequest(string ExternalOrderId, string ProvidedOtp);
public sealed record SimulateAggregatorOrderHttpRequest(string AggregatorId, string ExternalOrderId, string RiderOtp, string ItemName, string ExternalSkuId, int Quantity, long UnitPriceMinor);
public sealed record UpsertCrmCustomerHttpRequest(string FullName, string Phone, string? Email = null);
public sealed record LoyaltyMutationHttpRequest(Guid CustomerId, long Points, string? VerificationCode = null);
public sealed record CustomerConsentHttpRequest(Guid CustomerId, string ConsentType, bool Granted);
public sealed record UpsertPromotionHttpRequest(string Name, string TriggerType, string? CouponCode, int DiscountBps, long FlatDiscountMinor, long MinBillSubtotalMinor, long MaxDiscountCapMinor);
public sealed record CreateCommissaryIndentHttpRequest(string ItemName, decimal RequestedQty);
public sealed record StagedImportDryRunHttpRequest(string Domain, string CsvContent);
public sealed record TransferTableHttpRequest(Guid FromTableId, Guid ToTableId);

public static class LocalPosPhase4And5Endpoints
{
    private static readonly byte[] SimHmacSecret = Encoding.UTF8.GetBytes("pinnacle-local-sandbox-aggregator-secret-2026");

    public static void MapPhase4And5Routes(WebApplication app, string? ownerMenuPin)
    {
        // ==================== Credit Notes & Table Transfer ====================
        app.MapPost("/api/local-pos/orders/credit-note", async ([FromBody] IssueCreditNoteHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderRefundCreditNote, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            if (req.RefundAmountMinor <= 0 || string.IsNullOrWhiteSpace(req.Reason))
                return Results.BadRequest(new { code = "INVALID_CREDIT_NOTE_INPUT", message = "Positive refund amount and reason are required." });

            var pg = auth.Pg!;
            var lic = auth.Lic;
            var shiftId = await LocalPosPhase1Endpoints.ResolveOpenShiftIdAsync(pg.ConnectionString, lic.OutletId, ct);
            if (!shiftId.HasValue)
            {
                shiftId = await pg.Pos.OpenShiftAsync(lic.OutletId, auth.Actor!.TerminalId ?? lic.OutletId, auth.Actor.UserId, 200_000L, ct);
            }

            try
            {
                var res = await pg.AdvancedPos.IssueAuditedCreditNoteAsync(new CreditNoteIssueRequest(
                    UuidV7.NewGuid(),
                    lic.TenantId,
                    lic.OutletId,
                    req.OriginalInvoiceId,
                    shiftId.Value,
                    auth.Actor!,
                    req.Reason.Trim(),
                    req.RefundAmountMinor,
                    string.IsNullOrWhiteSpace(req.RefundTenderMode) ? "CASH" : req.RefundTenderMode.Trim().ToUpperInvariant(),
                    $"CN-REF-{DateTime.UtcNow:yyyyMMddHHmmss}"), ct);
                return Results.Ok(res);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { code = "CREDIT_NOTE_ERROR", message = ex.Message });
            }
        });

        app.MapPost("/api/local-pos/floor/transfer-table", async ([FromBody] TransferTableHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderTableMerge, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var pg = auth.Pg!;
            var lic = auth.Lic;
            await using var conn = new NpgsqlConnection(pg.ConnectionString);
            await conn.OpenAsync(ct);
            await using var qCmd = new NpgsqlCommand(
                "SELECT order_id FROM public.pos_orders WHERE outlet_id = @oid AND table_id = @tid AND status = 'OPEN' ORDER BY opened_at_utc DESC LIMIT 1;",
                conn);
            qCmd.Parameters.AddWithValue("oid", lic.OutletId);
            qCmd.Parameters.AddWithValue("tid", req.FromTableId);
            var orderIdObj = await qCmd.ExecuteScalarAsync(ct);
            if (orderIdObj is not Guid orderId)
            {
                return Results.BadRequest(new { code = "NO_OPEN_ORDER_ON_SOURCE_TABLE", message = "No active open dine-in order found on source table." });
            }

            await pg.AdvancedPos.TransferTableAsync(lic.OutletId, orderId, req.FromTableId, req.ToTableId, ct);
            return Results.Ok(new { transferred = true, orderId, req.FromTableId, req.ToTableId });
        });

        // ==================== Smart Reporting, Menu Engineering, Tip Pooling, Rider COD, Anomalies & 7-Day Forecast ====================
        app.MapGet("/api/local-pos/reports/executive-summary", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, GuestQrHostEngine menuEngine, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.ReportingView, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var pg = auth.Pg!;
            var lic = auth.Lic;
            var now = DateTimeOffset.UtcNow;
            var reporting = new SmartReportingService(pg.ConnectionString);
            var pulse = await reporting.GetExecutivePulseAsync(lic.OutletId, now, ct);

            await using var conn = new NpgsqlConnection(pg.ConnectionString);
            await conn.OpenAsync(ct);

            var salesInputs = new List<MenuItemSalesInput>();
            var history = new List<DailyItemSalesAggregate>();
            await using (var itemCmd = new NpgsqlCommand(
                """
                SELECT ol.item_name_snapshot,
                       o.created_at_utc::date AS bill_date,
                       SUM(ol.quantity)::int AS qty_sum,
                       MAX(ol.unit_price_minor)::bigint AS unit_price
                FROM public.pos_order_lines ol
                JOIN public.pos_orders o ON o.order_id = ol.order_id
                WHERE o.outlet_id = @oid AND o.status <> 'VOIDED'
                GROUP BY ol.item_name_snapshot, o.created_at_utc::date
                ORDER BY qty_sum DESC
                LIMIT 100;
                """,
                conn))
            {
                itemCmd.Parameters.AddWithValue("oid", lic.OutletId);
                await using var r = await itemCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var name = r.GetString(0);
                    var dt = DateOnly.FromDateTime(r.GetDateTime(1));
                    var qty = r.GetInt32(2);
                    var price = r.GetInt64(3);
                    history.Add(new DailyItemSalesAggregate(name, dt, qty, Math.Max(1, qty / 2)));
                    salesInputs.Add(new MenuItemSalesInput(name, qty, price, price * 35 / 100, 0));
                }
            }

            if (salesInputs.Count == 0)
            {
                foreach (var mi in menuEngine.GetPublicMenu().Take(6))
                {
                    salesInputs.Add(new MenuItemSalesInput(mi.Name, 5, mi.UnitPriceMinor, mi.UnitPriceMinor * 35 / 100, 1));
                    history.Add(new DailyItemSalesAggregate(mi.Name, DateOnly.FromDateTime(now.UtcDateTime), 5, 10));
                }
            }

            var collapsedSales = salesInputs
                .GroupBy(x => x.ItemName)
                .Select(g => new MenuItemSalesInput(g.Key, g.Sum(x => x.UnitsSold), g.Max(x => x.UnitSellPriceMinor), g.Max(x => x.UnitFoodCostMinor), 0))
                .ToList();
            var menuEngineering = BusinessOptimizationEngine.AnalyzeMenuEngineering(collapsedSales);

            var bomRatios = new List<IngredientBomRatio>();
            await using (var stkCmd = new NpgsqlCommand(
                "SELECT sku, name, base_unit, current_qty FROM public.stock_items WHERE outlet_id = @oid ORDER BY name LIMIT 12;",
                conn))
            {
                stkCmd.Parameters.AddWithValue("oid", lic.OutletId);
                await using var r = await stkCmd.ExecuteReaderAsync(ct);
                var firstDish = collapsedSales.FirstOrDefault()?.ItemName ?? "House Special";
                while (await r.ReadAsync(ct))
                {
                    bomRatios.Add(new IngredientBomRatio(firstDish, r.GetString(1), r.GetString(2), 0.15m, r.GetDecimal(3)));
                }
            }
            var forecast = OfflineForecastingEngine.Generate7DayForecast(DateOnly.FromDateTime(now.UtcDateTime), history, bomRatios);

            var anomalies = new List<object>();
            await using (var aCmd = new NpgsqlCommand(
                "SELECT anomaly_id, anomaly_type, severity, summary, detected_at_utc FROM public.loss_prevention_anomalies WHERE outlet_id = @oid ORDER BY detected_at_utc DESC LIMIT 25;",
                conn))
            {
                aCmd.Parameters.AddWithValue("oid", lic.OutletId);
                await using var r = await aCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    anomalies.Add(new { anomalyId = r.GetGuid(0), anomalyType = r.GetString(1), severity = r.GetString(2), summary = r.GetString(3), detectedAtUtc = r.GetFieldValue<DateTimeOffset>(4) });
                }
            }

            var riderSettlements = new List<object>();
            await using (var rCmd = new NpgsqlCommand(
                "SELECT settlement_id, rider_user_id, expected_cod_minor, collected_cod_minor, variance_minor, settled_at_utc FROM public.rider_cod_settlements WHERE outlet_id = @oid ORDER BY settled_at_utc DESC LIMIT 20;",
                conn))
            {
                rCmd.Parameters.AddWithValue("oid", lic.OutletId);
                await using var r = await rCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    riderSettlements.Add(new { settlementId = r.GetGuid(0), riderUserId = r.GetGuid(1), expectedCodMinor = r.GetInt64(2), collectedCodMinor = r.GetInt64(3), varianceMinor = r.GetInt64(4), settledAtUtc = r.GetFieldValue<DateTimeOffset>(5) });
                }
            }

            var tipDistributions = new List<object>();
            await using (var tCmd = new NpgsqlCommand(
                "SELECT distribution_id, shift_id, total_pool_minor, created_at_utc FROM public.tip_pool_distributions WHERE outlet_id = @oid ORDER BY created_at_utc DESC LIMIT 20;",
                conn))
            {
                tCmd.Parameters.AddWithValue("oid", lic.OutletId);
                await using var r = await tCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    tipDistributions.Add(new { distributionId = r.GetGuid(0), shiftId = r.GetGuid(1), totalPoolMinor = r.GetInt64(2), distributedAtUtc = r.GetFieldValue<DateTimeOffset>(3) });
                }
            }

            return Results.Ok(new
            {
                pulse,
                menuEngineering,
                forecast = new
                {
                    generatedFromDate = forecast.GeneratedFromDate,
                    executedOfflineZeroPii = forecast.ExecutedCompletelyOfflineZeroPii,
                    prepPlan = forecast.PrepPlan.Take(21),
                    suggestedPurchaseOrders = forecast.SuggestedPurchaseOrders,
                    staffingPlan = forecast.StaffingPlan
                },
                anomalies,
                riderSettlements,
                tipDistributions
            });
        });

        app.MapPost("/api/local-pos/reports/tip-pool", async ([FromBody] DistributeTipPoolHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.ShiftOpenClose, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            if (req.TotalTipPoolMinor <= 0 || req.Participants.Count == 0)
                return Results.BadRequest(new { code = "INVALID_TIP_POOL", message = "Tip pool amount and participants are required." });

            var pg = auth.Pg!;
            var lic = auth.Lic;
            var shiftId = await LocalPosPhase1Endpoints.ResolveOpenShiftIdAsync(pg.ConnectionString, lic.OutletId, ct);
            if (!shiftId.HasValue)
            {
                shiftId = await pg.Pos.OpenShiftAsync(lic.OutletId, auth.Actor!.TerminalId ?? lic.OutletId, auth.Actor.UserId, 200_000L, ct);
            }

            var reporting = new SmartReportingService(pg.ConnectionString);
            var shares = await reporting.PersistTipPoolDistributionAsync(
                lic.OutletId,
                shiftId.Value,
                req.TotalTipPoolMinor,
                req.Participants.Select(p => new TipParticipantWeight(p.EmployeeUserId, Math.Max(1, p.WeightUnits))).ToList(),
                ct);
            return Results.Ok(new { totalTipPoolMinor = req.TotalTipPoolMinor, shares });
        });

        app.MapPost("/api/local-pos/reports/rider-cod", async ([FromBody] RiderCodSettlementHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.ShiftOpenClose, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var pg = auth.Pg!;
            var lic = auth.Lic;
            var shiftId = await LocalPosPhase1Endpoints.ResolveOpenShiftIdAsync(pg.ConnectionString, lic.OutletId, ct);
            if (!shiftId.HasValue)
            {
                shiftId = await pg.Pos.OpenShiftAsync(lic.OutletId, auth.Actor!.TerminalId ?? lic.OutletId, auth.Actor.UserId, 200_000L, ct);
            }

            var reporting = new SmartReportingService(pg.ConnectionString);
            var summary = await reporting.RecordRiderCodSettlementAsync(
                lic.OutletId,
                req.RiderUserId == Guid.Empty ? auth.Actor!.UserId : req.RiderUserId,
                shiftId.Value,
                req.ExpectedCodMinor,
                req.CollectedCodMinor,
                ct);
            return Results.Ok(summary);
        });

        app.MapPost("/api/local-pos/reports/scan-anomalies", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.ReportingView, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var reporting = new SmartReportingService(auth.Pg!.ConnectionString);
            var alerts = await reporting.ScanAndPersistAnomaliesAsync(auth.Lic.OutletId, 10_000, ct);
            return Results.Ok(new { scannedAtUtc = DateTimeOffset.UtcNow, count = alerts.Count, alerts });
        });

        // ==================== Aggregator Gateway (Swiggy / Zomato / ONDC / UberEats / DoorDash) ====================
        app.MapGet("/api/local-pos/aggregators/overview", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.AggregatorGateway, true, Permissions.CatalogRead, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var pg = auth.Pg!;
            var lic = auth.Lic;
            await using var conn = new NpgsqlConnection(pg.ConnectionString);
            await conn.OpenAsync(ct);

            var settings = new List<object>();
            await using (var sCmd = new NpgsqlCommand(
                "SELECT aggregator_id, is_enabled, commission_rate_bps, busy_mode_until_utc FROM public.outlet_aggregator_settings WHERE outlet_id = @oid ORDER BY aggregator_id;",
                conn))
            {
                sCmd.Parameters.AddWithValue("oid", lic.OutletId);
                await using var r = await sCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    settings.Add(new { aggregatorId = r.GetString(0), isEnabled = r.GetBoolean(1), commissionRateBps = r.GetInt32(2), busyModeUntilUtc = r.IsDBNull(3) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(3) });
                }
            }

            var orders = new List<object>();
            await using (var oCmd = new NpgsqlCommand(
                "SELECT agg_order_id, aggregator_id, external_order_id, status, rider_pickup_otp, gross_total_minor, expected_net_payout_minor, created_at_utc FROM public.aggregator_orders WHERE outlet_id = @oid ORDER BY created_at_utc DESC LIMIT 50;",
                conn))
            {
                oCmd.Parameters.AddWithValue("oid", lic.OutletId);
                await using var r = await oCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    orders.Add(new { aggOrderId = r.GetGuid(0), aggregatorId = r.GetString(1), externalOrderId = r.GetString(2), status = r.GetString(3), riderPickupOtp = r.GetString(4), grossTotalMinor = r.GetInt64(5), expectedNetPayoutMinor = r.GetInt64(6), createdAtUtc = r.GetFieldValue<DateTimeOffset>(7) });
                }
            }

            var skuMaps = new List<object>();
            await using (var mCmd = new NpgsqlCommand(
                "SELECT external_sku_id, aggregator_id, internal_menu_item_id FROM public.aggregator_sku_mappings WHERE outlet_id = @oid ORDER BY aggregator_id, external_sku_id LIMIT 50;",
                conn))
            {
                mCmd.Parameters.AddWithValue("oid", lic.OutletId);
                await using var r = await mCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    skuMaps.Add(new { externalSkuId = r.GetString(0), aggregatorId = r.GetString(1), internalMenuItemId = r.GetGuid(2) });
                }
            }

            return Results.Ok(new { settings, orders, skuMappings = skuMaps });
        });

        app.MapPost("/api/local-pos/aggregators/config", async ([FromBody] ConfigureAggregatorHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.AggregatorGateway, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var svc = new AggregatorGatewayService(auth.Pg!.ConnectionString);
            var res = await svc.ConfigureAggregatorAsync(auth.Lic.OutletId, req.AggregatorId, DataBoundaryMode.ModeC_OptInAggregatedSync, req.Enable, req.CommissionRateBps, ct);
            return Results.Json(new { enabled = res.Enabled, code = res.Code }, statusCode: res.HttpStatus);
        });

        app.MapPost("/api/local-pos/aggregators/busy-mode", async ([FromBody] ToggleAggregatorBusyHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.AggregatorGateway, true, Permissions.AggregatorBusyMode, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var svc = new AggregatorGatewayService(auth.Pg!.ConnectionString);
            var res = await svc.ToggleBusyModeAsync(auth.Actor!, auth.Lic.OutletId, req.AggregatorId, req.BusyEnabled, req.DurationMinutes, DateTimeOffset.UtcNow, ct);
            return Results.Json(new { allowed = res.Allowed, code = res.Code }, statusCode: res.HttpStatus);
        });

        app.MapPost("/api/local-pos/aggregators/sku-map", async ([FromBody] MapAggregatorSkuHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.AggregatorGateway, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var svc = new AggregatorGatewayService(auth.Pg!.ConnectionString);
            await svc.MapExternalSkuAsync(auth.Lic.OutletId, req.AggregatorId, req.ExternalSkuId.Trim(), req.MenuItemId, ct);
            return Results.Ok(new { mapped = true, req.AggregatorId, req.ExternalSkuId });
        });

        app.MapPost("/api/local-pos/aggregators/orders/{aggOrderId:guid}/resolve", async (Guid aggOrderId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.AggregatorGateway, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var svc = new AggregatorGatewayService(auth.Pg!.ConnectionString);
            var ok = await svc.ResolveQuarantinedOrderAsync(aggOrderId, ct);
            return Results.Ok(new { resolved = ok, aggOrderId });
        });

        app.MapPost("/api/local-pos/aggregators/verify-rider-otp", async ([FromBody] VerifyRiderOtpHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.AggregatorGateway, true, Permissions.OrderCreateUpdate, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var svc = new AggregatorGatewayService(auth.Pg!.ConnectionString);
            var ok = await svc.VerifyRiderPickupOtpAsync(auth.Lic.OutletId, req.ExternalOrderId.Trim(), req.ProvidedOtp.Trim(), ct);
            return Results.Ok(new { verified = ok });
        });

        app.MapPost("/api/local-pos/aggregators/simulate-order", async ([FromBody] SimulateAggregatorOrderHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.AggregatorGateway, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var svc = new AggregatorGatewayService(auth.Pg!.ConnectionString);
            var agg = string.IsNullOrWhiteSpace(req.AggregatorId) ? "SWIGGY" : req.AggregatorId.Trim().ToUpperInvariant();
            if (agg is "ONDC" or "UBER_EATS" or "DOORDASH") agg = "SWIGGY";
            var now = DateTimeOffset.UtcNow;
            var payload = System.Text.Json.JsonSerializer.Serialize(new
            {
                externalOrderId = string.IsNullOrWhiteSpace(req.ExternalOrderId) ? $"EXT-{Random.Shared.Next(10000, 99999)}" : req.ExternalOrderId,
                riderPickupOtp = string.IsNullOrWhiteSpace(req.RiderOtp) ? "4821" : req.RiderOtp,
                grossTotalMinor = req.UnitPriceMinor * Math.Max(1, req.Quantity),
                timestampUnix = now.ToUnixTimeSeconds(),
                lines = new[]
                {
                    new { externalSkuId = req.ExternalSkuId, name = req.ItemName, quantity = Math.Max(1, req.Quantity), unitPriceMinor = req.UnitPriceMinor }
                }
            });
            var bytes = Encoding.UTF8.GetBytes(payload);
            using var hmac = new HMACSHA256(SimHmacSecret);
            var sigHex = Convert.ToHexString(hmac.ComputeHash(bytes)).ToLowerInvariant();
            var outcome = await svc.IngestSignedOrderWebhookAsync(
                auth.Lic.OutletId,
                agg,
                DataBoundaryMode.ModeC_OptInAggregatedSync,
                Guid.NewGuid().ToString("N"),
                bytes,
                $"sha256={sigHex}",
                SimHmacSecret,
                now.ToUnixTimeSeconds(),
                now,
                ct);
            return Results.Json(outcome, statusCode: outcome.HttpStatusCode);
        });

        // ==================== CRM, Loyalty Points, Privacy & Promotions ====================
        app.MapGet("/api/local-pos/crm/lookup", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, string? phone = null, CancellationToken ct = default) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CustomerLookupMasked, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var pg = auth.Pg!;
            var lic = auth.Lic;
            if (!string.IsNullOrWhiteSpace(phone))
            {
                var found = await pg.Crm.LookupMaskedByPhoneAsync(auth.Actor!, lic.OutletId, phone.Trim(), ct);
                return Results.Ok(new { customers = found is null ? Array.Empty<object>() : new object[] { found } });
            }

            await using var conn = new NpgsqlConnection(pg.ConnectionString);
            await conn.OpenAsync(ct);
            var list = new List<object>();
            await using var cmd = new NpgsqlCommand(
                "SELECT customer_id, masked_name, masked_phone, masked_email, loyalty_tier_id, points_balance, wallet_balance_minor, visit_count, is_anonymized FROM public.customers WHERE outlet_id = @oid ORDER BY updated_at_utc DESC LIMIT 50;",
                conn);
            cmd.Parameters.AddWithValue("oid", lic.OutletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new
                {
                    customerId = r.GetGuid(0),
                    maskedName = r.GetString(1),
                    maskedPhone = r.GetString(2),
                    maskedEmail = r.IsDBNull(3) ? null : r.GetString(3),
                    loyaltyTierId = r.GetString(4),
                    pointsBalance = r.GetInt64(5),
                    walletBalanceMinor = r.GetInt64(6),
                    visitCount = r.GetInt32(7),
                    isAnonymized = r.GetBoolean(8)
                });
            }
            return Results.Ok(new { customers = list });
        });

        app.MapPost("/api/local-pos/crm/customers", async ([FromBody] UpsertCrmCustomerHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderCreateUpdate, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            if (string.IsNullOrWhiteSpace(req.FullName) || string.IsNullOrWhiteSpace(req.Phone))
                return Results.BadRequest(new { code = "NAME_AND_PHONE_REQUIRED" });

            var profile = await auth.Pg!.Crm.CreateOrUpdateCustomerAsync(auth.Lic.OutletId, req.FullName.Trim(), req.Phone.Trim(), req.Email, ct: ct);
            return Results.Ok(profile);
        });

        app.MapPost("/api/local-pos/crm/loyalty/earn", async ([FromBody] LoyaltyMutationHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderCreateUpdate, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            await auth.Pg!.Crm.EarnLoyaltyPointsAsync(UuidV7.NewGuid(), auth.Lic.OutletId, req.CustomerId, UuidV7.NewGuid(), UuidV7.NewGuid(), Math.Max(1, req.Points), ct);
            var refreshed = await auth.Pg.Crm.LookupMaskedByIdAsync(auth.Lic.OutletId, req.CustomerId, ct);
            return Results.Ok(refreshed);
        });

        app.MapPost("/api/local-pos/crm/loyalty/redeem", async ([FromBody] LoyaltyMutationHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            try
            {
                await auth.Pg!.Crm.RedeemLoyaltyPointsVerifiedAsync(
                    UuidV7.NewGuid(),
                    auth.Lic.OutletId,
                    req.CustomerId,
                    UuidV7.NewGuid(),
                    Math.Max(1, req.Points),
                    req.VerificationCode ?? "COUNTER_PIN",
                    tok => !string.IsNullOrWhiteSpace(tok) && tok.Length >= 4,
                    ct);
                var refreshed = await auth.Pg.Crm.LookupMaskedByIdAsync(auth.Lic.OutletId, req.CustomerId, ct);
                return Results.Ok(refreshed);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { code = "LOYALTY_REDEEM_ERROR", message = ex.Message });
            }
        });

        app.MapPost("/api/local-pos/crm/consent", async ([FromBody] CustomerConsentHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderCreateUpdate, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            await auth.Pg!.Crm.SetConsentAsync(req.CustomerId, req.ConsentType, req.Granted, ct);
            return Results.Ok(new { updated = true, req.CustomerId, req.ConsentType, req.Granted });
        });

        app.MapPost("/api/local-pos/crm/erase/{customerId:guid}", async (Guid customerId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CustomerAnonymize, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            await auth.Pg!.Crm.AnonymizeCustomerRightToErasureAsync(auth.Lic.TenantId, auth.Lic.OutletId, customerId, auth.Actor!, ct);
            return Results.Ok(new { anonymized = true, customerId });
        });

        app.MapGet("/api/local-pos/promotions", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogRead, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            await using var conn = new NpgsqlConnection(auth.Pg!.ConnectionString);
            await conn.OpenAsync(ct);
            var list = new List<object>();
            await using var cmd = new NpgsqlCommand(
                "SELECT promotion_id, name, trigger_type, coupon_code, discount_bps, flat_discount_minor, min_bill_subtotal_minor, max_discount_cap_minor, is_active FROM public.promotion_rules WHERE outlet_id = @oid ORDER BY priority_order, name;",
                conn);
            cmd.Parameters.AddWithValue("oid", auth.Lic.OutletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new
                {
                    promotionId = r.GetGuid(0),
                    name = r.GetString(1),
                    triggerType = r.GetString(2),
                    couponCode = r.IsDBNull(3) ? null : r.GetString(3),
                    discountBps = r.GetInt32(4),
                    flatDiscountMinor = r.GetInt64(5),
                    minBillSubtotalMinor = r.GetInt64(6),
                    maxDiscountCapMinor = r.GetInt64(7),
                    isActive = r.GetBoolean(8)
                });
            }
            return Results.Ok(list);
        });

        app.MapPost("/api/local-pos/promotions", async ([FromBody] UpsertPromotionHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var promo = new PromotionEngineService(auth.Pg!.ConnectionString);
            var id = UuidV7.NewGuid();
            await promo.UpsertPromotionRuleAsync(auth.Lic.OutletId, new PromotionRuleDefinition(
                id,
                req.Name.Trim(),
                string.IsNullOrWhiteSpace(req.TriggerType) ? "COUPON_CODE" : req.TriggerType.Trim().ToUpperInvariant(),
                string.IsNullOrWhiteSpace(req.CouponCode) ? null : req.CouponCode.Trim().ToUpperInvariant(),
                req.DiscountBps,
                req.FlatDiscountMinor,
                req.MinBillSubtotalMinor,
                Math.Max(10_000, req.MaxDiscountCapMinor),
                ["DINE_IN", "COUNTER_QSR", "TAKEAWAY"],
                Array.Empty<Guid>(),
                Stackable: false,
                PriorityOrder: 1), ct);
            return Results.Ok(new { promotionId = id, req.Name });
        });

        // ==================== Commissary, Legacy CSV Importer & Encrypted Backups ====================
        app.MapGet("/api/local-pos/commissary/overview", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            await using var conn = new NpgsqlConnection(auth.Pg!.ConnectionString);
            await conn.OpenAsync(ct);
            var indents = new List<object>();
            await using var cmd = new NpgsqlCommand(
                "SELECT indent_id, item_name, requested_qty, status, created_at_utc FROM public.commissary_indents WHERE requesting_outlet_id = @oid OR commissary_outlet_id = @oid ORDER BY created_at_utc DESC LIMIT 40;",
                conn);
            cmd.Parameters.AddWithValue("oid", auth.Lic.OutletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                indents.Add(new { indentId = r.GetGuid(0), itemName = r.GetString(1), requestedQty = r.GetDecimal(2), status = r.GetString(3), createdAtUtc = r.GetFieldValue<DateTimeOffset>(4) });
            }
            return Results.Ok(new { indents });
        });

        app.MapPost("/api/local-pos/commissary/indents", async ([FromBody] CreateCommissaryIndentHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var svc = new CommissaryAndFranchiseService(auth.Pg!.ConnectionString);
            var id = await svc.SubmitIndentAsync(auth.Lic.OutletId, auth.Lic.OutletId, req.ItemName.Trim(), Math.Max(0.1m, req.RequestedQty), ct);
            return Results.Ok(new { indentId = id, req.ItemName, req.RequestedQty, status = "SUBMITTED" });
        });

        app.MapPost("/api/local-pos/importer/dry-run", async ([FromBody] StagedImportDryRunHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            if (!Enum.TryParse<ImportDomain>(req.Domain, ignoreCase: true, out var domain))
                return Results.BadRequest(new { code = "INVALID_IMPORT_DOMAIN" });

            var svc = new StagedLegacyImporterService(auth.Pg!.ConnectionString);
            var res = await svc.DryRunStageCsvAsync(auth.Actor!, auth.Lic.OutletId, domain, req.CsvContent, DateTimeOffset.UtcNow, ct);
            return Results.Json(res, statusCode: res.HttpStatus);
        });

        app.MapPost("/api/local-pos/importer/commit/{batchId:guid}", async (Guid batchId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var svc = new StagedLegacyImporterService(auth.Pg!.ConnectionString);
            var res = await svc.CommitBatchAsync(auth.Actor!, auth.Lic.OutletId, batchId, DateTimeOffset.UtcNow, ct);
            return Results.Json(res, statusCode: res.HttpStatus);
        });

        app.MapPost("/api/local-pos/importer/rollback/{batchId:guid}", async (Guid batchId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var svc = new StagedLegacyImporterService(auth.Pg!.ConnectionString);
            var res = await svc.RollbackBatchAtomicallyAsync(auth.Actor!, auth.Lic.OutletId, batchId, DateTimeOffset.UtcNow, ct);
            return Results.Json(res, statusCode: res.HttpStatus);
        });

        app.MapGet("/api/local-pos/backups", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.AuditLogRead, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var dir = ResolveBackupDirectory();
            var files = Directory.GetFiles(dir, "*.pncbak")
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.CreationTimeUtc)
                .Select(f => new { fileName = f.Name, sizeBytes = f.Length, createdAtUtc = f.CreationTimeUtc })
                .ToList();
            return Results.Ok(new { backupDirectory = dir, files });
        });

        app.MapPost("/api/local-pos/backups/create", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await LocalPosPhase1Endpoints.AuthorizePosRequestAsync(
                ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.AuditLogRead, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var dir = ResolveBackupDirectory();
            var outFile = Path.Combine(dir, $"pinnacle-outlet-{DateTime.UtcNow:yyyyMMdd-HHmmss}.pncbak");
            var key = SHA256.HashData(Encoding.UTF8.GetBytes($"{auth.Lic.OutletId:D}:{Environment.MachineName}"));
            var manifest = await BackupRestoreDrillService.CreateEncryptedOutletBackupAsync(
                auth.Pg!.ConnectionString,
                string.Empty,
                outFile,
                auth.Lic.TenantId,
                auth.Lic.OutletId,
                key,
                ct);
            return Results.Ok(new { fileName = Path.GetFileName(outFile), path = outFile, createdAtUtc = manifest.CreatedAtUtc, artifactCount = manifest.Entries.Count });
        });
    }

    private static string ResolveBackupDirectory()
    {
        var baseDir = Environment.GetEnvironmentVariable("PINNACLE_LOCAL_DATA_DIR");
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PINNACLE", "outlet-data");
        }
        var dir = Path.Combine(baseDir, "backups");
        Directory.CreateDirectory(dir);
        return dir;
    }
}
