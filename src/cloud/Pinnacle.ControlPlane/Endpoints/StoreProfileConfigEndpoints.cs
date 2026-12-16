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

using System.Security.Claims;
using System.Text.Json;
using Npgsql;
using Pinnacle.ControlPlane.Data;
using Pinnacle.Domain.Pos;
using Pinnacle.Domain.Security;
using Pinnacle.Security.Licensing;

namespace Pinnacle.ControlPlane.Endpoints;

public sealed record AdminUpdateStoreProfileRequest(
    string BusinessProfile,
    bool ApplyPresetDefaults = true,
    bool ApplyRecommendedModules = true,
    string? DeploymentMode = null,
    string? BillingFlow = null,
    string? KotTrigger = null,
    string? UiLayout = null,
    string? ReceiptPolicy = null,
    bool? TokenDisplayEnabled = null,
    bool? WeighingScaleEnabled = null,
    bool? BarcodeScanEnabled = null,
    bool? PreordersEnabled = null,
    bool? MultiBrandEnabled = null,
    bool? OpenTabsEnabled = null,
    bool? LiquorMlInventoryEnabled = null,
    bool? VendorSplitEnabled = null,
    bool? MealSubscriptionsEnabled = null,
    string Reason = "Updated via Admin Portal :5500");

public static class StoreProfileConfigEndpoints
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public static void MapStoreProfileConfigRoutes(this WebApplication app)
    {
        app.MapGet("/api/v1/catalog/business-profiles", () => Results.Ok(StoreProfilePresetCatalog.All));

        app.MapGet("/api/v1/admin/outlets/{outletId:guid}/store-profile", async (
            Guid outletId,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            var tenantId = await ResolveTenantForOutletAsync(db, outletId, ct);
            if (tenantId is null) return Results.NotFound(new { error = "OUTLET_NOT_FOUND" });

            await using var session = await db.OpenTenantSessionAsync(tenantId.Value, ct);
            var cfg = await ReadOrInitInSessionAsync(session.Connection, session.Transaction, tenantId.Value, outletId, ct);

            var audits = new List<object>();
            await using (var aCmd = new NpgsqlCommand(
                """
                SELECT audit_id, actor_user_id, device_id, trusted_store_timestamp, action_type,
                       before_json::text, after_json::text, reason
                FROM public.store_profile_audit_logs
                WHERE outlet_id = @oid
                ORDER BY created_at_utc DESC LIMIT 20;
                """,
                session.Connection, session.Transaction))
            {
                aCmd.Parameters.AddWithValue("oid", outletId);
                await using var r = await aCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    audits.Add(new
                    {
                        auditId = r.GetGuid(0),
                        actorUserId = r.GetGuid(1),
                        deviceId = r.GetGuid(2),
                        trustedStoreTimestamp = r.GetFieldValue<DateTimeOffset>(3),
                        actionType = r.GetString(4),
                        beforeJson = r.GetString(5),
                        afterJson = r.GetString(6),
                        reason = r.GetString(7)
                    });
                }
            }

            await session.CommitAsync(ct);
            return Results.Ok(new { outletId, tenantId = tenantId.Value, config = cfg, auditLogs = audits });
        }).RequireAuthorization("PlatformAdmin");

        app.MapPut("/api/v1/admin/outlets/{outletId:guid}/store-profile", async (
            Guid outletId,
            AdminUpdateStoreProfileRequest req,
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            Ed25519KeyPair keys,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Reason))
            {
                return Results.BadRequest(new { error = "AUDIT_REASON_REQUIRED", message = "Audit reason is mandatory when updating store profile configuration." });
            }

            var tenantId = await ResolveTenantForOutletAsync(db, outletId, ct);
            if (tenantId is null) return Results.NotFound(new { error = "OUTLET_NOT_FOUND" });

            await using var session = await db.OpenTenantSessionAsync(tenantId.Value, ct);
            var before = await ReadOrInitInSessionAsync(session.Connection, session.Transaction, tenantId.Value, outletId, ct);

            StoreProfileConfigSpec next;
            try
            {
                var baseCfg = req.ApplyPresetDefaults
                    ? StoreProfilePresetCatalog.GetPresetOrDefault(req.BusinessProfile).Defaults
                    : before;

                next = StoreProfilePresetCatalog.NormalizeAndValidate(baseCfg with
                {
                    BusinessProfile = string.IsNullOrWhiteSpace(req.BusinessProfile) ? baseCfg.BusinessProfile : req.BusinessProfile.Trim().ToUpperInvariant(),
                    DeploymentMode = req.DeploymentMode ?? baseCfg.DeploymentMode,
                    BillingFlow = req.BillingFlow ?? baseCfg.BillingFlow,
                    KotTrigger = req.KotTrigger ?? baseCfg.KotTrigger,
                    UiLayout = req.UiLayout ?? baseCfg.UiLayout,
                    ReceiptPolicy = req.ReceiptPolicy ?? baseCfg.ReceiptPolicy,
                    TokenDisplayEnabled = req.TokenDisplayEnabled ?? baseCfg.TokenDisplayEnabled,
                    WeighingScaleEnabled = req.WeighingScaleEnabled ?? baseCfg.WeighingScaleEnabled,
                    BarcodeScanEnabled = req.BarcodeScanEnabled ?? baseCfg.BarcodeScanEnabled,
                    PreordersEnabled = req.PreordersEnabled ?? baseCfg.PreordersEnabled,
                    MultiBrandEnabled = req.MultiBrandEnabled ?? baseCfg.MultiBrandEnabled,
                    OpenTabsEnabled = req.OpenTabsEnabled ?? baseCfg.OpenTabsEnabled,
                    LiquorMlInventoryEnabled = req.LiquorMlInventoryEnabled ?? baseCfg.LiquorMlInventoryEnabled,
                    VendorSplitEnabled = req.VendorSplitEnabled ?? baseCfg.VendorSplitEnabled,
                    MealSubscriptionsEnabled = req.MealSubscriptionsEnabled ?? baseCfg.MealSubscriptionsEnabled,
                    ConfigVersion = before.ConfigVersion + 1
                });
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException)
            {
                return Results.BadRequest(new { error = "INVALID_STORE_PROFILE_CONFIG", message = ex.Message });
            }

            await UpsertInSessionAsync(session.Connection, session.Transaction, tenantId.Value, outletId, next, ct);

            var actorId = Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub"), out var aid)
                ? aid
                : Guid.Empty;
            var now = DateTimeOffset.UtcNow;

            await using (var aud = new NpgsqlCommand(
                """
                INSERT INTO public.store_profile_audit_logs (
                    audit_id, tenant_id, outlet_id, actor_user_id, device_id,
                    trusted_store_timestamp, action_type, before_json, after_json, reason)
                VALUES (@aid, @tid, @oid, @uid, @did, @ts, @act, @bj::jsonb, @aj::jsonb, @rsn);
                """,
                session.Connection, session.Transaction))
            {
                aud.Parameters.AddWithValue("aid", UuidV7.NewGuid());
                aud.Parameters.AddWithValue("tid", tenantId.Value);
                aud.Parameters.AddWithValue("oid", outletId);
                aud.Parameters.AddWithValue("uid", actorId);
                aud.Parameters.AddWithValue("did", Guid.Empty);
                aud.Parameters.AddWithValue("ts", now.UtcDateTime);
                aud.Parameters.AddWithValue("act", req.ApplyPresetDefaults ? "ADMIN_PRESET_APPLIED" : "ADMIN_FLAGS_UPDATED");
                aud.Parameters.AddWithValue("bj", JsonSerializer.Serialize(before, JsonOpts));
                aud.Parameters.AddWithValue("aj", JsonSerializer.Serialize(next, JsonOpts));
                aud.Parameters.AddWithValue("rsn", req.Reason.Trim());
                await aud.ExecuteNonQueryAsync(ct);
            }

            if (req.ApplyRecommendedModules)
            {
                var preset = StoreProfilePresetCatalog.GetPresetOrDefault(next.BusinessProfile);
                var nextMods = preset.RecommendedModules.ToArray();
                string packId = "IN-GST-DPDP";
                await using (var oCmd = new NpgsqlCommand(
                    "UPDATE public.outlets SET pos_profile = @pos WHERE outlet_id = @oid RETURNING jurisdiction_pack_id;",
                    session.Connection, session.Transaction))
                {
                    oCmd.Parameters.AddWithValue("pos", preset.LegacyPosProfile);
                    oCmd.Parameters.AddWithValue("oid", outletId);
                    if (await oCmd.ExecuteScalarAsync(ct) is string pk) packId = pk;
                }

                await using (var lrCmd = new NpgsqlCommand(
                    "UPDATE public.license_requests SET pos_profile = @pos, requested_modules = @mods, updated_at_utc = NOW() WHERE outlet_id = @oid;",
                    session.Connection, session.Transaction))
                {
                    lrCmd.Parameters.AddWithValue("pos", preset.LegacyPosProfile);
                    lrCmd.Parameters.AddWithValue("mods", nextMods);
                    lrCmd.Parameters.AddWithValue("oid", outletId);
                    await lrCmd.ExecuteNonQueryAsync(ct);
                }

                await SaasPlatformFlowEndpoints.IssueBundleWithinSessionAsync(
                    session, keys, tenantId.Value, outletId, packId, preset.LegacyPosProfile, nextMods, "{}", 365, 7, ct);
            }

            await session.CommitAsync(ct);
            return Results.Ok(new { outletId, tenantId = tenantId.Value, config = next });
        }).RequireAuthorization("PlatformAdmin");
    }

    internal static async Task<Guid?> ResolveTenantForOutletAsync(TenantDbSessionFactory db, Guid outletId, CancellationToken ct)
    {
        await using var adm = await db.OpenAdminCatalogConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT tenant_id FROM public.outlets WHERE outlet_id = @oid LIMIT 1;", adm);
        cmd.Parameters.AddWithValue("oid", outletId);
        return await cmd.ExecuteScalarAsync(ct) as Guid?;
    }

    internal static async Task<StoreProfileConfigSpec> ReadOrInitInSessionAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid tenantId,
        Guid outletId,
        CancellationToken ct)
    {
        await using (var cmd = new NpgsqlCommand(
            """
            SELECT business_profile, deployment_mode, billing_flow, kot_trigger, ui_layout, receipt_policy,
                   token_display_enabled, weighing_scale_enabled, barcode_scan_enabled, preorders_enabled,
                   multi_brand_enabled, open_tabs_enabled, liquor_ml_inventory_enabled,
                   vendor_split_enabled, meal_subscriptions_enabled, config_version
            FROM public.store_profile_config
            WHERE outlet_id = @oid
            FOR UPDATE;
            """,
            conn, tx))
        {
            cmd.Parameters.AddWithValue("oid", outletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                return new StoreProfileConfigSpec(
                    r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
                    r.GetBoolean(6), r.GetBoolean(7), r.GetBoolean(8), r.GetBoolean(9),
                    r.GetBoolean(10), r.GetBoolean(11), r.GetBoolean(12), r.GetBoolean(13), r.GetBoolean(14),
                    r.GetInt32(15));
            }
        }

        var initial = StoreProfilePresetCatalog.DefaultFullDining;
        await UpsertInSessionAsync(conn, tx, tenantId, outletId, initial, ct);
        return initial;
    }

    internal static async Task UpsertInSessionAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid tenantId,
        Guid outletId,
        StoreProfileConfigSpec cfg,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO public.store_profile_config (
                outlet_id, tenant_id, business_profile, deployment_mode, billing_flow, kot_trigger, ui_layout, receipt_policy,
                token_display_enabled, weighing_scale_enabled, barcode_scan_enabled, preorders_enabled,
                multi_brand_enabled, open_tabs_enabled, liquor_ml_inventory_enabled,
                vendor_split_enabled, meal_subscriptions_enabled, config_version, updated_at_utc)
            VALUES (@oid, @tid, @bp, @dm, @bf, @kt, @ul, @rp, @tk, @ws, @bs, @po, @mb, @ot, @lm, @vs, @ms, @ver, NOW())
            ON CONFLICT (outlet_id) DO UPDATE SET
                business_profile = EXCLUDED.business_profile,
                deployment_mode = EXCLUDED.deployment_mode,
                billing_flow = EXCLUDED.billing_flow,
                kot_trigger = EXCLUDED.kot_trigger,
                ui_layout = EXCLUDED.ui_layout,
                receipt_policy = EXCLUDED.receipt_policy,
                token_display_enabled = EXCLUDED.token_display_enabled,
                weighing_scale_enabled = EXCLUDED.weighing_scale_enabled,
                barcode_scan_enabled = EXCLUDED.barcode_scan_enabled,
                preorders_enabled = EXCLUDED.preorders_enabled,
                multi_brand_enabled = EXCLUDED.multi_brand_enabled,
                open_tabs_enabled = EXCLUDED.open_tabs_enabled,
                liquor_ml_inventory_enabled = EXCLUDED.liquor_ml_inventory_enabled,
                vendor_split_enabled = EXCLUDED.vendor_split_enabled,
                meal_subscriptions_enabled = EXCLUDED.meal_subscriptions_enabled,
                config_version = EXCLUDED.config_version,
                updated_at_utc = NOW();
            """,
            conn, tx);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("tid", tenantId);
        cmd.Parameters.AddWithValue("bp", cfg.BusinessProfile);
        cmd.Parameters.AddWithValue("dm", cfg.DeploymentMode);
        cmd.Parameters.AddWithValue("bf", cfg.BillingFlow);
        cmd.Parameters.AddWithValue("kt", cfg.KotTrigger);
        cmd.Parameters.AddWithValue("ul", cfg.UiLayout);
        cmd.Parameters.AddWithValue("rp", cfg.ReceiptPolicy);
        cmd.Parameters.AddWithValue("tk", cfg.TokenDisplayEnabled);
        cmd.Parameters.AddWithValue("ws", cfg.WeighingScaleEnabled);
        cmd.Parameters.AddWithValue("bs", cfg.BarcodeScanEnabled);
        cmd.Parameters.AddWithValue("po", cfg.PreordersEnabled);
        cmd.Parameters.AddWithValue("mb", cfg.MultiBrandEnabled);
        cmd.Parameters.AddWithValue("ot", cfg.OpenTabsEnabled);
        cmd.Parameters.AddWithValue("lm", cfg.LiquorMlInventoryEnabled);
        cmd.Parameters.AddWithValue("vs", cfg.VendorSplitEnabled);
        cmd.Parameters.AddWithValue("ms", cfg.MealSubscriptionsEnabled);
        cmd.Parameters.AddWithValue("ver", cfg.ConfigVersion);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
