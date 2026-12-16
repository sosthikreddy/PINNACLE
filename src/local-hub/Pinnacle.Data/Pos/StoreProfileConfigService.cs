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
using Pinnacle.Domain.Pos;
using Pinnacle.Domain.Security;

namespace Pinnacle.Data.Pos;

public sealed record StoreProfileAuditEntry(
    Guid AuditId,
    Guid OutletId,
    Guid ActorUserId,
    Guid DeviceId,
    DateTimeOffset TrustedStoreTimestamp,
    string ActionType,
    string BeforeJson,
    string AfterJson,
    string Reason);

public sealed record UpdateStoreProfileFlagsRequest(
    Guid TenantId,
    Guid OutletId,
    Guid ActorUserId,
    Guid DeviceId,
    DateTimeOffset TrustedStoreTimestampUtc,
    string Reason,
    string? BusinessProfile = null,
    bool ApplyPresetDefaults = false,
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
    bool? MealSubscriptionsEnabled = null);

/// <summary>
/// Manages additive versioned store_profile_config and append-only before/after audit records at the Local Store Hub.
/// </summary>
public sealed class StoreProfileConfigService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private readonly string _connectionString;

    public StoreProfileConfigService(string connectionString) => _connectionString = connectionString;

    public async Task<StoreProfileConfigSpec> GetOrInitializeAsync(
        Guid tenantId,
        Guid outletId,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var existing = await ReadLockedAsync(conn, tx, outletId, ct);
        if (existing is not null)
        {
            await tx.CommitAsync(ct);
            return existing;
        }

        var initial = StoreProfilePresetCatalog.DefaultFullDining;
        await UpsertLockedAsync(conn, tx, tenantId, outletId, initial, ct);
        await tx.CommitAsync(ct);
        return initial;
    }

    public async Task<StoreProfileConfigSpec> UpdateConfigAsync(
        UpdateStoreProfileFlagsRequest req,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.Reason))
        {
            throw new ArgumentException("Audit reason is mandatory when changing store profile configuration.", nameof(req));
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        var before = await ReadLockedAsync(conn, tx, req.OutletId, ct);
        if (before is null)
        {
            before = StoreProfilePresetCatalog.DefaultFullDining;
            await UpsertLockedAsync(conn, tx, req.TenantId, req.OutletId, before, ct);
        }

        var nextBase = req.ApplyPresetDefaults && !string.IsNullOrWhiteSpace(req.BusinessProfile)
            ? StoreProfilePresetCatalog.GetPresetOrDefault(req.BusinessProfile).Defaults
            : before;

        var candidate = StoreProfilePresetCatalog.NormalizeAndValidate(nextBase with
        {
            BusinessProfile = string.IsNullOrWhiteSpace(req.BusinessProfile) ? nextBase.BusinessProfile : req.BusinessProfile.Trim().ToUpperInvariant(),
            DeploymentMode = req.DeploymentMode ?? nextBase.DeploymentMode,
            BillingFlow = req.BillingFlow ?? nextBase.BillingFlow,
            KotTrigger = req.KotTrigger ?? nextBase.KotTrigger,
            UiLayout = req.UiLayout ?? nextBase.UiLayout,
            ReceiptPolicy = req.ReceiptPolicy ?? nextBase.ReceiptPolicy,
            TokenDisplayEnabled = req.TokenDisplayEnabled ?? nextBase.TokenDisplayEnabled,
            WeighingScaleEnabled = req.WeighingScaleEnabled ?? nextBase.WeighingScaleEnabled,
            BarcodeScanEnabled = req.BarcodeScanEnabled ?? nextBase.BarcodeScanEnabled,
            PreordersEnabled = req.PreordersEnabled ?? nextBase.PreordersEnabled,
            MultiBrandEnabled = req.MultiBrandEnabled ?? nextBase.MultiBrandEnabled,
            OpenTabsEnabled = req.OpenTabsEnabled ?? nextBase.OpenTabsEnabled,
            LiquorMlInventoryEnabled = req.LiquorMlInventoryEnabled ?? nextBase.LiquorMlInventoryEnabled,
            VendorSplitEnabled = req.VendorSplitEnabled ?? nextBase.VendorSplitEnabled,
            MealSubscriptionsEnabled = req.MealSubscriptionsEnabled ?? nextBase.MealSubscriptionsEnabled,
            ConfigVersion = before.ConfigVersion + 1
        });

        await UpsertLockedAsync(conn, tx, req.TenantId, req.OutletId, candidate, ct);

        var beforeJson = JsonSerializer.Serialize(before, JsonOpts);
        var afterJson = JsonSerializer.Serialize(candidate, JsonOpts);
        var actionType = req.ApplyPresetDefaults ? "STORE_PROFILE_PRESET_APPLIED" : "STORE_PROFILE_FLAGS_UPDATED";

        await using (var aud = new NpgsqlCommand(
            """
            INSERT INTO public.store_profile_audit_logs (
                audit_id, tenant_id, outlet_id, actor_user_id, device_id,
                trusted_store_timestamp, action_type, before_json, after_json, reason)
            VALUES (@aid, @tid, @oid, @uid, @did, @ts, @act, @bj::jsonb, @aj::jsonb, @rsn);
            """,
            conn, tx))
        {
            aud.Parameters.AddWithValue("aid", UuidV7.NewGuid());
            aud.Parameters.AddWithValue("tid", req.TenantId);
            aud.Parameters.AddWithValue("oid", req.OutletId);
            aud.Parameters.AddWithValue("uid", req.ActorUserId);
            aud.Parameters.AddWithValue("did", req.DeviceId);
            aud.Parameters.AddWithValue("ts", req.TrustedStoreTimestampUtc.UtcDateTime);
            aud.Parameters.AddWithValue("act", actionType);
            aud.Parameters.AddWithValue("bj", beforeJson);
            aud.Parameters.AddWithValue("aj", afterJson);
            aud.Parameters.AddWithValue("rsn", req.Reason.Trim());
            await aud.ExecuteNonQueryAsync(ct);
        }

        await using (var coreAud = new NpgsqlCommand(
            """
            INSERT INTO public.audit_events (
                event_id, tenant_id, outlet_id, actor_user_id, actor_device_id,
                action, resource_type, resource_id, details_json, occurred_at_utc)
            VALUES (@eid, @tid, @oid, @uid, @did, @act, 'STORE_PROFILE_CONFIG', @oid::text, @det::jsonb, @ts);
            """,
            conn, tx))
        {
            coreAud.Parameters.AddWithValue("eid", UuidV7.NewGuid());
            coreAud.Parameters.AddWithValue("tid", req.TenantId);
            coreAud.Parameters.AddWithValue("oid", req.OutletId);
            coreAud.Parameters.AddWithValue("uid", req.ActorUserId);
            coreAud.Parameters.AddWithValue("did", req.DeviceId);
            coreAud.Parameters.AddWithValue("act", actionType);
            coreAud.Parameters.AddWithValue("det", JsonSerializer.Serialize(new { before, after = candidate, reason = req.Reason.Trim() }, JsonOpts));
            coreAud.Parameters.AddWithValue("ts", req.TrustedStoreTimestampUtc.UtcDateTime);
            await coreAud.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return candidate;
    }

    public async Task<StoreProfileConfigSpec> UpsertSyncedFromCloudAsync(
        Guid tenantId,
        Guid outletId,
        StoreProfileConfigSpec cloudConfig,
        CancellationToken ct = default)
    {
        var validated = StoreProfilePresetCatalog.NormalizeAndValidate(cloudConfig);
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        var cur = await ReadLockedAsync(conn, tx, outletId, ct);
        if (cur is not null && validated.ConfigVersion <= cur.ConfigVersion)
        {
            await tx.CommitAsync(ct);
            return cur;
        }

        await UpsertLockedAsync(conn, tx, tenantId, outletId, validated, ct);
        await tx.CommitAsync(ct);
        return validated;
    }

    public async Task<IReadOnlyList<StoreProfileAuditEntry>> ListAuditLogsAsync(
        Guid outletId,
        int limit = 25,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        var list = new List<StoreProfileAuditEntry>();
        await using var cmd = new NpgsqlCommand(
            """
            SELECT audit_id, outlet_id, actor_user_id, device_id, trusted_store_timestamp,
                   action_type, before_json::text, after_json::text, reason
            FROM public.store_profile_audit_logs
            WHERE outlet_id = @oid
            ORDER BY created_at_utc DESC
            LIMIT @lim;
            """,
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("lim", Math.Clamp(limit, 1, 100));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new StoreProfileAuditEntry(
                r.GetGuid(0),
                r.GetGuid(1),
                r.GetGuid(2),
                r.GetGuid(3),
                r.GetFieldValue<DateTimeOffset>(4),
                r.GetString(5),
                r.GetString(6),
                r.GetString(7),
                r.GetString(8)));
        }
        return list;
    }

    private static async Task<StoreProfileConfigSpec?> ReadLockedAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid outletId,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            """
            SELECT business_profile, deployment_mode, billing_flow, kot_trigger, ui_layout, receipt_policy,
                   token_display_enabled, weighing_scale_enabled, barcode_scan_enabled, preorders_enabled,
                   multi_brand_enabled, open_tabs_enabled, liquor_ml_inventory_enabled,
                   vendor_split_enabled, meal_subscriptions_enabled, config_version
            FROM public.store_profile_config
            WHERE outlet_id = @oid
            FOR UPDATE;
            """,
            conn, tx);
        cmd.Parameters.AddWithValue("oid", outletId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new StoreProfileConfigSpec(
            r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
            r.GetBoolean(6), r.GetBoolean(7), r.GetBoolean(8), r.GetBoolean(9),
            r.GetBoolean(10), r.GetBoolean(11), r.GetBoolean(12), r.GetBoolean(13), r.GetBoolean(14),
            r.GetInt32(15));
    }

    private static async Task UpsertLockedAsync(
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
