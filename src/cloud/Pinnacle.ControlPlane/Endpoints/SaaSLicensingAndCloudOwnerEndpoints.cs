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
using System.Text;
using System.Text.Json;
using Npgsql;
using Pinnacle.ControlPlane.Auth;
using Pinnacle.ControlPlane.Data;
using Pinnacle.Domain.Pos;
using Pinnacle.Security.Licensing;

namespace Pinnacle.ControlPlane.Endpoints;

public static class PosProfileCatalog
{
    public static readonly IReadOnlyList<PosProfileDefinition> All =
    [
        new("FULL_DINE_IN_TABLE", "Full Service Dine-In POS", "Table floor plan, captain ordering, split checks, course firing & KDS.", ["pos_core", "kds", "menu_media", "qr_ordering", "ebill", "reservations", "staff_attendance", "payments_dynamic_qr_edc", "petty_cash_vouchers", "lan_multi_terminal_failover", "staff_pin_nfc_switch", "menu_pricing_depth", "gst_accounting_exports", "owner_remote_approvals", "kds_expo_throttling", "qr_pay_at_table", "waitlist_deposit_reservations", "gift_cards_meal_packs", "staff_training_sandbox"]),
        new("QUICK_SERVICE_COUNTER", "Quick Service / Counter QSR POS", "Fast barcode/touch billing, token queue display & instant UPI/card settle.", ["pos_core", "kds", "menu_media", "ebill", "inventory_bom", "payments_dynamic_qr_edc", "petty_cash_vouchers", "lan_multi_terminal_failover", "staff_pin_nfc_switch", "menu_pricing_depth", "gst_accounting_exports", "gift_cards_meal_packs", "staff_training_sandbox"]),
        new("CAFE_BAKERY_SCALE", "Cafe, Bakery & Self-Serve POS", "Quick modifiers, weight/combo items, loyalty rewards & guest e-bills.", ["pos_core", "menu_media", "loyalty_crm", "ebill", "inventory_bom", "payments_dynamic_qr_edc", "petty_cash_vouchers", "staff_pin_nfc_switch", "menu_pricing_depth", "gst_accounting_exports", "gift_cards_meal_packs", "staff_training_sandbox"]),
        new("CLOUD_KITCHEN_AGGREGATOR", "Cloud Kitchen Multi-Brand POS", "Aggregator order intake, multi-station KDS & recipe consumption tracking.", ["pos_core", "kds", "aggregator_gateway", "inventory_bom", "forecasting", "lan_multi_terminal_failover", "staff_pin_nfc_switch", "menu_pricing_depth", "vendors_po_grn", "prep_sub_recipes", "kds_expo_throttling", "direct_ordering_logistics", "gst_accounting_exports"]),
        new("ENTERPRISE_FRANCHISE", "Enterprise Multi-Outlet Franchise", "All modules unlocked with central commissary, franchise governance & multi-outlet remote sync.", ["pos_core", "kds", "menu_media", "qr_ordering", "inventory_bom", "khata", "loyalty_crm", "ebill", "feedback_google", "staff_attendance", "advanced_analytics", "aggregator_gateway", "multi_outlet_sync", "commissary", "reservations", "forecasting", "payments_dynamic_qr_edc", "petty_cash_vouchers", "lan_multi_terminal_failover", "staff_pin_nfc_switch", "menu_pricing_depth", "vendors_po_grn", "prep_sub_recipes", "inter_outlet_transfers", "gst_accounting_exports", "owner_remote_approvals", "kds_expo_throttling", "qr_pay_at_table", "whatsapp_automation", "direct_ordering_logistics", "waitlist_deposit_reservations", "gift_cards_meal_packs", "staff_training_sandbox"])
    ];
}

public sealed record PosProfileDefinition(string Id, string DisplayName, string Description, string[] RecommendedModules);
public sealed record CreateOutletRequest(string OutletCode, string DisplayName, string? PosProfile, string? JurisdictionPackId);
public sealed record RevokeLicenseRequest(string? Reason);
public sealed record CreateOwnerAccountRequest(string Username, string Password, string? DisplayName);
public sealed record OwnerCloudLoginRequest(string Username, string Password);
public sealed record LicenseLeaseCheckRequest(Guid OutletId, string? AppVersion);
public sealed record CloudPulseMetricPushRequest(Guid OutletId, long CashVarianceMinor, int VoidCountToday, int RefundCountToday, int UnacknowledgedMarginAlerts, int OverloadedKitchenStations, IReadOnlyList<CloudRemoteApprovalPushItem>? PendingApprovals);
public sealed record CloudRemoteApprovalPushItem(Guid ApprovalId, Guid OutletId, string RequestType, string PermissionCode, string RequestedByName, long RequestedAmountMinor, int RequestedDiscountBps, string Reason, DateTimeOffset ExpiresAtUtc);
public sealed record CloudResolveRemoteApprovalRequest(bool Approve);

public sealed record SyncedOrderItemInput(
    string LocalOrderRef,
    string Channel,
    long OrderTotalMinor,
    long TaxMinor,
    int ItemCount,
    string Status,
    DateTimeOffset OccurredAtUtc);

public sealed record OwnerCloudSyncPushRequest(
    Guid OutletId,
    string? OutletName,
    string? PosProfile,
    string? AppVersion,
    int MenuItemCount,
    int ActiveTablesCount,
    int PendingOutboxCount,
    int TodayOrdersCount,
    long TodayGrossSalesMinor,
    long TodayTaxMinor,
    IReadOnlyList<SyncedOrderItemInput>? RecentOrders);

public static class SaaSLicensingAndCloudOwnerEndpoints
{
    public static void MapSaaSLicensingAndCloudOwnerRoutes(this WebApplication app)
    {
        app.MapGet("/api/v1/catalog/pos-profiles", () => Results.Ok(PosProfileCatalog.All));

        // Admin: Add branch outlet for a restaurant tenant
        app.MapPost("/api/v1/admin/tenants/{tenantId:guid}/outlets", async (
            Guid tenantId,
            CreateOutletRequest req,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.OutletCode) || string.IsNullOrWhiteSpace(req.DisplayName))
            {
                return Results.BadRequest(new { error = "OUTLET_CODE_AND_NAME_REQUIRED" });
            }

            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);
            string country = "IN", region = "Karnataka", defaultPack = "IN-GST-DPDP";
            await using (var tCmd = new NpgsqlCommand(
                "SELECT country_code, state_or_region, jurisdiction_pack_id FROM public.tenants WHERE tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                tCmd.Parameters.AddWithValue("tid", tenantId);
                await using var r = await tCmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) return Results.NotFound(new { error = "TENANT_NOT_FOUND" });
                country = r.GetString(0);
                region = r.GetString(1);
                defaultPack = r.GetString(2);
            }

            var outletId = Guid.NewGuid();
            var pack = string.IsNullOrWhiteSpace(req.JurisdictionPackId) ? defaultPack : req.JurisdictionPackId.Trim().ToUpperInvariant();
            var posProfile = string.IsNullOrWhiteSpace(req.PosProfile) ? "FULL_DINE_IN_TABLE" : req.PosProfile.Trim().ToUpperInvariant();

            await using (var ins = new NpgsqlCommand(
                @"INSERT INTO public.outlets
                  (outlet_id, tenant_id, outlet_code, display_name, country_code, state_or_region, jurisdiction_pack_id, pos_profile)
                  VALUES (@oid, @tid, @code, @name, @country, @region, @pack, @pos);",
                session.Connection, session.Transaction))
            {
                ins.Parameters.AddWithValue("oid", outletId);
                ins.Parameters.AddWithValue("tid", tenantId);
                ins.Parameters.AddWithValue("code", req.OutletCode.Trim().ToUpperInvariant());
                ins.Parameters.AddWithValue("name", req.DisplayName.Trim());
                ins.Parameters.AddWithValue("country", country);
                ins.Parameters.AddWithValue("region", region);
                ins.Parameters.AddWithValue("pack", pack);
                ins.Parameters.AddWithValue("pos", posProfile);
                await ins.ExecuteNonQueryAsync(ct);
            }

            var initialBp = StoreProfilePresetCatalog.FromLegacyPosProfile(posProfile);
            var initialCfg = StoreProfilePresetCatalog.GetPresetOrDefault(initialBp).Defaults;
            await StoreProfileConfigEndpoints.UpsertInSessionAsync(session.Connection, session.Transaction, tenantId, outletId, initialCfg, ct);

            await session.CommitAsync(ct);
            return Results.Created($"/api/v1/admin/tenants/{tenantId}/outlets/{outletId}", new
            {
                outletId,
                tenantId,
                outletCode = req.OutletCode.Trim().ToUpperInvariant(),
                displayName = req.DisplayName.Trim(),
                posProfile
            });
        }).RequireAuthorization("PlatformAdmin");

        // Admin: Instant SaaS Kill-Switch (Revoke Tenant Software Access)
        app.MapPost("/api/v1/admin/tenants/{tenantId:guid}/revoke", async (
            Guid tenantId,
            RevokeLicenseRequest req,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            var reason = string.IsNullOrWhiteSpace(req.Reason) ? "Subscription suspended by PINNACLE Admin" : req.Reason.Trim();
            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            await using (var cmd = new NpgsqlCommand(
                "UPDATE public.tenants SET license_status = 'REVOKED', revoked_at_utc = NOW(), revocation_reason = @r WHERE tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                cmd.Parameters.AddWithValue("tid", tenantId);
                cmd.Parameters.AddWithValue("r", reason);
                if (await cmd.ExecuteNonQueryAsync(ct) == 0)
                    return Results.NotFound(new { error = "TENANT_NOT_FOUND" });
            }

            await using (var bCmd = new NpgsqlCommand(
                "UPDATE public.entitlement_bundles SET is_revoked = TRUE, revoked_at_utc = NOW(), revocation_reason = @r WHERE tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                bCmd.Parameters.AddWithValue("tid", tenantId);
                bCmd.Parameters.AddWithValue("r", reason);
                await bCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var lrCmd = new NpgsqlCommand(
                "UPDATE public.license_requests SET status = 'SUSPENDED', rejection_reason = @r, updated_at_utc = NOW() WHERE tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                lrCmd.Parameters.AddWithValue("tid", tenantId);
                lrCmd.Parameters.AddWithValue("r", reason);
                await lrCmd.ExecuteNonQueryAsync(ct);
            }

            await session.CommitAsync(ct);
            return Results.Ok(new { tenantId, licenseStatus = "REVOKED", reason, revokedAtUtc = DateTimeOffset.UtcNow });
        }).RequireAuthorization("PlatformAdmin");

        // Admin: Restore Tenant Access
        app.MapPost("/api/v1/admin/tenants/{tenantId:guid}/restore", async (
            Guid tenantId,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            await using (var cmd = new NpgsqlCommand(
                "UPDATE public.tenants SET license_status = 'ACTIVE', revoked_at_utc = NULL, revocation_reason = NULL WHERE tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                cmd.Parameters.AddWithValue("tid", tenantId);
                if (await cmd.ExecuteNonQueryAsync(ct) == 0)
                    return Results.NotFound(new { error = "TENANT_NOT_FOUND" });
            }

            await using (var bCmd = new NpgsqlCommand(
                "UPDATE public.entitlement_bundles SET is_revoked = FALSE, revoked_at_utc = NULL, revocation_reason = NULL WHERE tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                bCmd.Parameters.AddWithValue("tid", tenantId);
                await bCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var lrCmd = new NpgsqlCommand(
                "UPDATE public.license_requests SET status = CASE WHEN activated_at_utc IS NOT NULL THEN 'ACTIVE' ELSE 'APPROVED_AWAITING_ACTIVATION' END, rejection_reason = NULL, updated_at_utc = NOW() WHERE tenant_id = @tid AND status = 'SUSPENDED';",
                session.Connection, session.Transaction))
            {
                lrCmd.Parameters.AddWithValue("tid", tenantId);
                await lrCmd.ExecuteNonQueryAsync(ct);
            }

            await session.CommitAsync(ct);
            return Results.Ok(new { tenantId, licenseStatus = "ACTIVE", restoredAtUtc = DateTimeOffset.UtcNow });
        }).RequireAuthorization("PlatformAdmin");

        // Admin: Provision Restaurant Owner Cloud Account Credentials
        app.MapPost("/api/v1/admin/tenants/{tenantId:guid}/owner-account", async (
            Guid tenantId,
            CreateOwnerAccountRequest req,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrWhiteSpace(req.Password) || req.Password.Length < 6)
            {
                return Results.BadRequest(new { error = "USERNAME_AND_MIN_6_CHAR_PASSWORD_REQUIRED" });
            }

            var (hash, salt) = PlatformAdminAuthenticator.HashPassword(req.Password);
            var accountId = Guid.NewGuid();
            var uname = req.Username.Trim().ToLowerInvariant();
            var displayName = string.IsNullOrWhiteSpace(req.DisplayName) ? uname : req.DisplayName.Trim();

            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);
            await using var cmd = new NpgsqlCommand(
                @"INSERT INTO public.tenant_owner_accounts
                  (account_id, tenant_id, username, display_name, password_hash, password_salt, is_active)
                  VALUES (@id, @tid, @u, @dn, @h, @s, TRUE)
                  ON CONFLICT (username) DO UPDATE SET
                      tenant_id = EXCLUDED.tenant_id,
                      display_name = EXCLUDED.display_name,
                      password_hash = EXCLUDED.password_hash,
                      password_salt = EXCLUDED.password_salt,
                      is_active = TRUE;",
                session.Connection, session.Transaction);
            cmd.Parameters.AddWithValue("id", accountId);
            cmd.Parameters.AddWithValue("tid", tenantId);
            cmd.Parameters.AddWithValue("u", uname);
            cmd.Parameters.AddWithValue("dn", displayName);
            cmd.Parameters.AddWithValue("h", hash);
            cmd.Parameters.AddWithValue("s", salt);
            await cmd.ExecuteNonQueryAsync(ct);
            await session.CommitAsync(ct);

            return Results.Ok(new { accountId, tenantId, username = uname, displayName, status = "OWNER_ACCOUNT_ACTIVE" });
        }).RequireAuthorization("PlatformAdmin");

        // Restaurant Owner Cloud Portal Sign-In (TenantOwner JWT with Tenant-Only Scope)
        app.MapPost("/api/v1/owner/auth/login", async (
            OwnerCloudLoginRequest req,
            TenantDbSessionFactory db,
            ControlPlaneJwtService jwt,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrWhiteSpace(req.Password))
            {
                return Results.Unauthorized();
            }

            await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
            await using var cmd = new NpgsqlCommand(
                @"SELECT a.account_id, a.tenant_id, a.display_name, a.password_hash, a.password_salt, a.is_active,
                         t.brand_name, t.jurisdiction_pack_id, t.license_status, t.revocation_reason,
                         (SELECT o.outlet_id FROM public.outlets o WHERE o.tenant_id = a.tenant_id ORDER BY o.created_at_utc LIMIT 1) AS primary_outlet_id
                  FROM public.tenant_owner_accounts a
                  JOIN public.tenants t ON t.tenant_id = a.tenant_id
                  WHERE LOWER(a.username) = LOWER(@u);",
                conn);
            cmd.Parameters.AddWithValue("u", req.Username.Trim());

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                return Results.Unauthorized();
            }

            var tenantId = reader.GetGuid(1);
            var displayName = reader.GetString(2);
            var hash = reader.GetString(3);
            var salt = reader.GetString(4);
            var isActive = reader.GetBoolean(5);
            var brandName = reader.GetString(6);
            var packId = reader.GetString(7);
            var licenseStatus = reader.GetString(8);
            var revocationReason = reader.IsDBNull(9) ? null : reader.GetString(9);
            var primaryOutletId = reader.IsDBNull(10) ? Guid.Empty : reader.GetGuid(10);

            if (!isActive || !PlatformAdminAuthenticator.VerifyPassword(req.Password, hash, salt))
            {
                return Results.Unauthorized();
            }

            var token = jwt.IssueTenantOwnerToken(tenantId, primaryOutletId, packId, TimeSpan.FromHours(12));
            return Results.Ok(new
            {
                accessToken = token,
                tenantId,
                primaryOutletId,
                brandName,
                displayName,
                jurisdictionPackId = packId,
                licenseStatus,
                revocationReason
            });
        });

        // Admin & Owner: Generate downloadable signed Activation Key + Client Setup manifest
        app.MapGet("/api/v1/admin/tenants/{tenantId:guid}/activation-kit", async (
            Guid tenantId,
            HttpContext httpCtx,
            TenantDbSessionFactory db,
            ControlPlaneJwtService jwt,
            Ed25519KeyPair keys,
            CancellationToken ct) =>
        {
            return await BuildActivationKitResponseAsync(tenantId, httpCtx, db, jwt, keys, ct);
        }).RequireAuthorization("PlatformAdmin");

        app.MapGet("/api/v1/owner/cloud/activation-kit", async (
            ClaimsPrincipal user,
            HttpContext httpCtx,
            TenantDbSessionFactory db,
            ControlPlaneJwtService jwt,
            Ed25519KeyPair keys,
            CancellationToken ct) =>
        {
            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            return await BuildActivationKitResponseAsync(tenantId, httpCtx, db, jwt, keys, ct);
        }).RequireAuthorization("TenantOwner");

        // Local Client Online Lease Check (Enforces Revocation Kill-Switch & Dynamic Feature/POS Updates)
        app.MapPost("/api/v1/license/lease-check", async (
            LicenseLeaseCheckRequest req,
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            Ed25519KeyPair keys,
            CancellationToken ct) =>
        {
            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            var (isOutletRestricted, scopedOutletId) = TenantDbSessionFactory.GetAuthenticatedOutletScope(user);
            var targetOutletId = req.OutletId == Guid.Empty && isOutletRestricted ? scopedOutletId : req.OutletId;
            if (isOutletRestricted && targetOutletId != scopedOutletId)
            {
                return Results.Json(new { error = "CROSS_OUTLET_FORBIDDEN" }, statusCode: StatusCodes.Status403Forbidden);
            }

            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);
            if (targetOutletId != Guid.Empty)
            {
                var access = await TenantDbSessionFactory.CheckOutletAccessAsync(session, user, tenantId, targetOutletId, ct);
                if (!access.Allowed)
                {
                    return Results.Json(new { error = access.ErrorCode }, statusCode: access.StatusCode);
                }
            }

            string licenseStatus = "ACTIVE";
            string? revocationReason = null;
            await using (var tCmd = new NpgsqlCommand(
                "SELECT license_status, revocation_reason FROM public.tenants WHERE tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                tCmd.Parameters.AddWithValue("tid", tenantId);
                await using var tr = await tCmd.ExecuteReaderAsync(ct);
                if (!await tr.ReadAsync(ct)) return Results.NotFound(new { error = "TENANT_NOT_FOUND" });
                licenseStatus = tr.GetString(0);
                revocationReason = tr.IsDBNull(1) ? null : tr.GetString(1);
            }

            string posProfile = "FULL_DINE_IN_TABLE";
            string[] enabledModules = ["pos_core", "kds", "menu_media", "qr_ordering", "ebill"];
            DateTimeOffset validUntil = DateTimeOffset.UtcNow.AddDays(30);
            int offlineMaxDays = 7;
            bool bundleRevoked = false;
            string? bundleJsonRaw = null;
            string? bundleSigRaw = null;

            await using (var bCmd = new NpgsqlCommand(
                @"SELECT pos_profile, offline_max_days, is_revoked, revocation_reason, valid_until_utc, payload_json::text, ed25519_signature
                  FROM public.entitlement_bundles
                  WHERE tenant_id = @tid AND (@oid = '00000000-0000-0000-0000-000000000000'::uuid OR outlet_id = @oid)
                  ORDER BY issued_at_utc DESC LIMIT 1;",
                session.Connection, session.Transaction))
            {
                bCmd.Parameters.AddWithValue("tid", tenantId);
                bCmd.Parameters.AddWithValue("oid", req.OutletId);
                await using var br = await bCmd.ExecuteReaderAsync(ct);
                if (await br.ReadAsync(ct))
                {
                    posProfile = br.GetString(0);
                    offlineMaxDays = br.GetInt32(1);
                    bundleRevoked = br.GetBoolean(2);
                    revocationReason ??= br.IsDBNull(3) ? null : br.GetString(3);
                    validUntil = new DateTimeOffset(br.GetDateTime(4), TimeSpan.Zero);
                    bundleJsonRaw = br.GetString(5);
                    bundleSigRaw = br.GetString(6);
                    using var doc = JsonDocument.Parse(bundleJsonRaw);
                    if (doc.RootElement.TryGetProperty("enabled_modules", out var mods))
                    {
                        enabledModules = mods.EnumerateArray().Select(x => x.GetString()!).ToArray();
                    }
                }
            }

            bool isRevoked = bundleRevoked || !string.Equals(licenseStatus, "ACTIVE", StringComparison.OrdinalIgnoreCase);
            var effectiveStatus = isRevoked ? "REVOKED" : (validUntil < DateTimeOffset.UtcNow ? "EXPIRED" : "ACTIVE");

            var storeCfg = targetOutletId == Guid.Empty
                ? StoreProfilePresetCatalog.DefaultFullDining
                : await StoreProfileConfigEndpoints.ReadOrInitInSessionAsync(session.Connection, session.Transaction, tenantId, targetOutletId, ct);

            await using (var hbCmd = new NpgsqlCommand(
                "INSERT INTO public.license_heartbeats (heartbeat_id, tenant_id, outlet_id, app_version, data_boundary_mode) SELECT @hid, @tid, @oid, @ver, t.data_boundary_mode FROM public.tenants t WHERE t.tenant_id = @tid AND EXISTS (SELECT 1 FROM public.outlets o WHERE o.outlet_id = @oid AND o.tenant_id = @tid);",
                session.Connection, session.Transaction))
            {
                hbCmd.Parameters.AddWithValue("hid", Guid.NewGuid());
                hbCmd.Parameters.AddWithValue("tid", tenantId);
                hbCmd.Parameters.AddWithValue("oid", targetOutletId);
                hbCmd.Parameters.AddWithValue("ver", string.IsNullOrWhiteSpace(req.AppVersion) ? "1.0.1-client" : req.AppVersion.Trim());
                await hbCmd.ExecuteNonQueryAsync(ct);
            }
            await session.CommitAsync(ct);

            var checkedAtUtc = DateTimeOffset.UtcNow;
            var proofBytes = Encoding.UTF8.GetBytes($"{tenantId:D}|{targetOutletId:D}|{effectiveStatus}|{posProfile}|{checkedAtUtc:O}");
            var proofSig = Convert.ToBase64String(Ed25519LicenseAuthority.SignBytes(proofBytes, keys.PrivateKey32));

            return Results.Ok(new
            {
                tenantId,
                outletId = targetOutletId,
                status = effectiveStatus,
                revocationReason,
                posProfile,
                storeProfileConfig = storeCfg,
                enabledModules,
                offlineMaxDays,
                validUntilUtc = validUntil,
                checkedAtUtc,
                ed25519ProofBase64 = proofSig,
                signedBundleJson = bundleJsonRaw,
                signedBundleSignature = bundleSigRaw
            });
        }).RequireAuthorization("TenantOwner");

        // Shared Multi-Tenant Cloud Outbox Sync Push (Strict PostgreSQL FORCE RLS + Rejects Revoked Tenants!)
        app.MapPost("/api/v1/owner/cloud/sync", async (
            OwnerCloudSyncPushRequest req,
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);
            var outletAccess = await TenantDbSessionFactory.CheckOutletAccessAsync(session, user, tenantId, req.OutletId, ct);
            if (!outletAccess.Allowed)
            {
                return Results.Json(new { error = outletAccess.ErrorCode }, statusCode: outletAccess.StatusCode);
            }

            await using (var chk = new NpgsqlCommand(
                "SELECT license_status, revocation_reason FROM public.tenants WHERE tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                chk.Parameters.AddWithValue("tid", tenantId);
                await using var r = await chk.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) return Results.NotFound(new { error = "TENANT_NOT_FOUND" });
                var status = r.GetString(0);
                var reason = r.IsDBNull(1) ? "Revoked by PINNACLE Admin" : r.GetString(1);
                if (!string.Equals(status, "ACTIVE", StringComparison.OrdinalIgnoreCase))
                {
                    return Results.Json(new { code = "LICENSE_REVOKED_BY_ADMIN", reason }, statusCode: StatusCodes.Status403Forbidden);
                }
            }

            await using (var up = new NpgsqlCommand(
                @"INSERT INTO public.cloud_outlet_live_status
                  (outlet_id, tenant_id, outlet_name, pos_profile, app_version, license_state, menu_item_count, active_tables_count, pending_outbox_count, today_orders_count, today_gross_sales_minor, today_tax_minor, last_heartbeat_utc, last_sync_utc)
                  VALUES (@oid, @tid, @oname, @pos, @ver, 'ACTIVE', @mc, @tc, @poc, @oc, @gs, @tx, NOW(), NOW())
                  ON CONFLICT (outlet_id) DO UPDATE SET
                      outlet_name = EXCLUDED.outlet_name,
                      pos_profile = EXCLUDED.pos_profile,
                      app_version = EXCLUDED.app_version,
                      license_state = 'ACTIVE',
                      menu_item_count = EXCLUDED.menu_item_count,
                      active_tables_count = EXCLUDED.active_tables_count,
                      pending_outbox_count = EXCLUDED.pending_outbox_count,
                      today_orders_count = GREATEST(public.cloud_outlet_live_status.today_orders_count, EXCLUDED.today_orders_count),
                      today_gross_sales_minor = GREATEST(public.cloud_outlet_live_status.today_gross_sales_minor, EXCLUDED.today_gross_sales_minor),
                      today_tax_minor = GREATEST(public.cloud_outlet_live_status.today_tax_minor, EXCLUDED.today_tax_minor),
                      last_heartbeat_utc = NOW(),
                      last_sync_utc = NOW();",
                session.Connection, session.Transaction))
            {
                up.Parameters.AddWithValue("oid", req.OutletId);
                up.Parameters.AddWithValue("tid", tenantId);
                up.Parameters.AddWithValue("oname", string.IsNullOrWhiteSpace(req.OutletName) ? "Primary Outlet" : req.OutletName.Trim());
                up.Parameters.AddWithValue("pos", string.IsNullOrWhiteSpace(req.PosProfile) ? "FULL_DINE_IN_TABLE" : req.PosProfile.Trim());
                up.Parameters.AddWithValue("ver", string.IsNullOrWhiteSpace(req.AppVersion) ? "1.0.1" : req.AppVersion.Trim());
                up.Parameters.AddWithValue("mc", req.MenuItemCount);
                up.Parameters.AddWithValue("tc", req.ActiveTablesCount);
                up.Parameters.AddWithValue("poc", req.PendingOutboxCount);
                up.Parameters.AddWithValue("oc", req.TodayOrdersCount);
                up.Parameters.AddWithValue("gs", req.TodayGrossSalesMinor);
                up.Parameters.AddWithValue("tx", req.TodayTaxMinor);
                await up.ExecuteNonQueryAsync(ct);
            }

            int syncedOrders = 0;
            if (req.RecentOrders is { Count: > 0 })
            {
                foreach (var o in req.RecentOrders)
                {
                    await using var oCmd = new NpgsqlCommand(
                        @"INSERT INTO public.cloud_synced_order_ledger
                          (sync_record_id, tenant_id, outlet_id, local_order_ref, channel, order_total_minor, tax_minor, item_count, status, occurred_at_utc, synced_at_utc)
                          VALUES (@id, @tid, @oid, @ref, @ch, @tot, @tax, @ic, @st, @occ, NOW())
                          ON CONFLICT (outlet_id, local_order_ref) DO NOTHING;",
                        session.Connection, session.Transaction);
                    oCmd.Parameters.AddWithValue("id", Guid.NewGuid());
                    oCmd.Parameters.AddWithValue("tid", tenantId);
                    oCmd.Parameters.AddWithValue("oid", req.OutletId);
                    oCmd.Parameters.AddWithValue("ref", o.LocalOrderRef);
                    oCmd.Parameters.AddWithValue("ch", o.Channel);
                    oCmd.Parameters.AddWithValue("tot", o.OrderTotalMinor);
                    oCmd.Parameters.AddWithValue("tax", o.TaxMinor);
                    oCmd.Parameters.AddWithValue("ic", o.ItemCount);
                    oCmd.Parameters.AddWithValue("st", o.Status);
                    oCmd.Parameters.AddWithValue("occ", o.OccurredAtUtc.UtcDateTime);
                    syncedOrders += await oCmd.ExecuteNonQueryAsync(ct);
                }
            }

            await session.CommitAsync(ct);
            return Results.Ok(new { synced = true, syncedOrdersCount = syncedOrders, syncedAtUtc = DateTimeOffset.UtcNow });
        }).RequireAuthorization("TenantOwner");

        // Cloud Hosted Owner Multi-Outlet Remote Dashboard API (Strict Tenant RLS)
        app.MapGet("/api/v1/owner/cloud/dashboard", async (
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            var (isOutletRestricted, scopedOutletId) = TenantDbSessionFactory.GetAuthenticatedOutletScope(user);
            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            object? tenantInfo = null;
            await using (var tCmd = new NpgsqlCommand(
                "SELECT legal_name, brand_name, country_code, state_or_region, jurisdiction_pack_id, license_status, revocation_reason, data_boundary_mode FROM public.tenants WHERE tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                tCmd.Parameters.AddWithValue("tid", tenantId);
                await using var r = await tCmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) return Results.NotFound(new { error = "TENANT_NOT_FOUND" });
                tenantInfo = new
                {
                    tenantId,
                    legalName = r.GetString(0),
                    brandName = r.GetString(1),
                    countryCode = r.GetString(2),
                    stateOrRegion = r.GetString(3),
                    jurisdictionPackId = r.GetString(4),
                    licenseStatus = r.GetString(5),
                    revocationReason = r.IsDBNull(6) ? null : r.GetString(6),
                    dataBoundaryMode = r.GetString(7)
                };
            }

            var outlets = new List<object>();
            long totalGrossMinor = 0;
            long totalTaxMinor = 0;
            int totalOrders = 0;

            await using (var oCmd = new NpgsqlCommand(
                @"SELECT o.outlet_id, o.outlet_code, o.display_name, o.pos_profile, o.status,
                         COALESCE(s.menu_item_count, 0), COALESCE(s.active_tables_count, 0),
                         COALESCE(s.pending_outbox_count, 0), COALESCE(s.today_orders_count, 0),
                         COALESCE(s.today_gross_sales_minor, 0), COALESCE(s.today_tax_minor, 0),
                         s.last_sync_utc,
                         (SELECT b.payload_json::text FROM public.entitlement_bundles b WHERE b.outlet_id = o.outlet_id ORDER BY b.issued_at_utc DESC LIMIT 1) AS bundle_json,
                         (SELECT b.valid_until_utc FROM public.entitlement_bundles b WHERE b.outlet_id = o.outlet_id ORDER BY b.issued_at_utc DESC LIMIT 1) AS valid_until
                  FROM public.outlets o
                  LEFT JOIN public.cloud_outlet_live_status s ON s.outlet_id = o.outlet_id
                  WHERE o.tenant_id = @tid
                    AND (@scoped = '00000000-0000-0000-0000-000000000000'::uuid OR o.outlet_id = @scoped)
                  ORDER BY o.created_at_utc;",
                session.Connection, session.Transaction))
            {
                oCmd.Parameters.AddWithValue("tid", tenantId);
                oCmd.Parameters.AddWithValue("scoped", isOutletRestricted ? scopedOutletId : Guid.Empty);
                await using var r = await oCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var oc = r.GetInt32(8);
                    var gs = r.GetInt64(9);
                    var tx = r.GetInt64(10);
                    totalOrders += oc;
                    totalGrossMinor += gs;
                    totalTaxMinor += tx;

                    string[] mods = [];
                    if (!r.IsDBNull(12))
                    {
                        using var doc = JsonDocument.Parse(r.GetString(12));
                        if (doc.RootElement.TryGetProperty("enabled_modules", out var em))
                        {
                            mods = em.EnumerateArray().Select(x => x.GetString()!).ToArray();
                        }
                    }

                    outlets.Add(new
                    {
                        outletId = r.GetGuid(0),
                        outletCode = r.GetString(1),
                        displayName = r.GetString(2),
                        posProfile = r.GetString(3),
                        status = r.GetString(4),
                        menuItemCount = r.GetInt32(5),
                        activeTablesCount = r.GetInt32(6),
                        pendingOutboxCount = r.GetInt32(7),
                        todayOrdersCount = oc,
                        todayGrossSalesMinor = gs,
                        todayTaxMinor = tx,
                        lastSyncUtc = r.IsDBNull(11) ? (DateTime?)null : r.GetDateTime(11),
                        enabledModules = mods,
                        validUntilUtc = r.IsDBNull(13) ? (DateTime?)null : r.GetDateTime(13)
                    });
                }
            }

            var recentOrders = new List<object>();
            await using (var lCmd = new NpgsqlCommand(
                @"SELECT l.sync_record_id, l.outlet_id, COALESCE(o.display_name, ''), l.local_order_ref, l.channel, l.order_total_minor, l.tax_minor, l.item_count, l.status, l.occurred_at_utc, l.synced_at_utc
                  FROM public.cloud_synced_order_ledger l
                  LEFT JOIN public.outlets o ON o.outlet_id = l.outlet_id
                  WHERE l.tenant_id = @tid
                    AND (@scoped = '00000000-0000-0000-0000-000000000000'::uuid OR l.outlet_id = @scoped)
                  ORDER BY l.occurred_at_utc DESC LIMIT 40;",
                session.Connection, session.Transaction))
            {
                lCmd.Parameters.AddWithValue("tid", tenantId);
                lCmd.Parameters.AddWithValue("scoped", isOutletRestricted ? scopedOutletId : Guid.Empty);
                await using var r = await lCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    recentOrders.Add(new
                    {
                        syncRecordId = r.GetGuid(0),
                        outletId = r.GetGuid(1),
                        outletName = r.GetString(2),
                        localOrderRef = r.GetString(3),
                        channel = r.GetString(4),
                        orderTotalMinor = r.GetInt64(5),
                        taxMinor = r.GetInt64(6),
                        itemCount = r.GetInt32(7),
                        status = r.GetString(8),
                        occurredAtUtc = r.GetDateTime(9),
                        syncedAtUtc = r.GetDateTime(10)
                    });
                }
            }

            return Results.Ok(new
            {
                tenant = tenantInfo,
                totals = new
                {
                    outletCount = outlets.Count,
                    totalOrdersToday = totalOrders,
                    totalGrossSalesMinorToday = totalGrossMinor,
                    totalTaxMinorToday = totalTaxMinor
                },
                outlets,
                recentSyncedOrders = recentOrders
            });
        }).RequireAuthorization("TenantOwner");

        // Phase 2 (#12) Cloud Owner Live Pulse Sync & One-Tap Remote Approvals (Strict Tenant RLS)
        app.MapPost("/api/v1/owner/cloud/pulse-sync", async (
            CloudPulseMetricPushRequest req,
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);
            var outletAccess = await TenantDbSessionFactory.CheckOutletAccessAsync(session, user, tenantId, req.OutletId, ct);
            if (!outletAccess.Allowed)
            {
                return Results.Json(new { error = outletAccess.ErrorCode }, statusCode: outletAccess.StatusCode);
            }

            if (req.PendingApprovals is { Count: > 0 })
            {
                foreach (var distinctOid in req.PendingApprovals.Select(a => a.OutletId).Distinct())
                {
                    if (distinctOid != req.OutletId)
                    {
                        var subAccess = await TenantDbSessionFactory.CheckOutletAccessAsync(session, user, tenantId, distinctOid, ct);
                        if (!subAccess.Allowed)
                        {
                            return Results.Json(new { error = subAccess.ErrorCode }, statusCode: subAccess.StatusCode);
                        }
                    }
                }
            }

            await using (var up = new NpgsqlCommand(
                """
                INSERT INTO public.cloud_owner_pulse_metrics (
                    outlet_id, tenant_id, cash_variance_minor, void_count_today, refund_count_today,
                    unacknowledged_margin_alerts, overloaded_kitchen_stations, updated_at_utc)
                VALUES (@oid, @tid, @cv, @vc, @rc, @ma, @ks, NOW())
                ON CONFLICT (outlet_id) DO UPDATE SET
                    cash_variance_minor = EXCLUDED.cash_variance_minor,
                    void_count_today = EXCLUDED.void_count_today,
                    refund_count_today = EXCLUDED.refund_count_today,
                    unacknowledged_margin_alerts = EXCLUDED.unacknowledged_margin_alerts,
                    overloaded_kitchen_stations = EXCLUDED.overloaded_kitchen_stations,
                    updated_at_utc = NOW();
                """,
                session.Connection, session.Transaction))
            {
                up.Parameters.AddWithValue("oid", req.OutletId);
                up.Parameters.AddWithValue("tid", tenantId);
                up.Parameters.AddWithValue("cv", req.CashVarianceMinor);
                up.Parameters.AddWithValue("vc", req.VoidCountToday);
                up.Parameters.AddWithValue("rc", req.RefundCountToday);
                up.Parameters.AddWithValue("ma", req.UnacknowledgedMarginAlerts);
                up.Parameters.AddWithValue("ks", req.OverloadedKitchenStations);
                await up.ExecuteNonQueryAsync(ct);
            }

            if (req.PendingApprovals is { Count: > 0 })
            {
                foreach (var a in req.PendingApprovals)
                {
                    await using var ins = new NpgsqlCommand(
                        """
                        INSERT INTO public.cloud_remote_approval_queue (
                            approval_id, tenant_id, outlet_id, request_type, permission_code,
                            requested_by_name, requested_amount_minor, requested_discount_bps, reason, status, expires_at_utc)
                        VALUES (@aid, @tid, @oid, @rt, @pc, @rbn, @amt, @disc, @rsn, 'PENDING', @exp)
                        ON CONFLICT (approval_id) DO NOTHING;
                        """,
                        session.Connection, session.Transaction);
                    ins.Parameters.AddWithValue("aid", a.ApprovalId);
                    ins.Parameters.AddWithValue("tid", tenantId);
                    ins.Parameters.AddWithValue("oid", a.OutletId);
                    ins.Parameters.AddWithValue("rt", a.RequestType);
                    ins.Parameters.AddWithValue("pc", a.PermissionCode);
                    ins.Parameters.AddWithValue("rbn", a.RequestedByName);
                    ins.Parameters.AddWithValue("amt", a.RequestedAmountMinor);
                    ins.Parameters.AddWithValue("disc", a.RequestedDiscountBps);
                    ins.Parameters.AddWithValue("rsn", a.Reason);
                    ins.Parameters.AddWithValue("exp", a.ExpiresAtUtc.UtcDateTime);
                    await ins.ExecuteNonQueryAsync(ct);
                }
            }

            await session.CommitAsync(ct);
            return Results.Ok(new { synced = true });
        }).RequireAuthorization("TenantOwner");

        app.MapGet("/api/v1/owner/cloud/pulse", async (
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            var (isOutletRestricted, scopedOutletId) = TenantDbSessionFactory.GetAuthenticatedOutletScope(user);
            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            var metrics = new List<object>();
            await using (var mCmd = new NpgsqlCommand(
                """
                SELECT m.outlet_id, COALESCE(o.display_name, 'Outlet'), m.cash_variance_minor,
                       m.void_count_today, m.refund_count_today, m.unacknowledged_margin_alerts,
                       m.overloaded_kitchen_stations, m.updated_at_utc
                FROM public.cloud_owner_pulse_metrics m
                LEFT JOIN public.outlets o ON o.outlet_id = m.outlet_id
                WHERE m.tenant_id = @tid
                  AND (@scoped = '00000000-0000-0000-0000-000000000000'::uuid OR m.outlet_id = @scoped)
                ORDER BY m.updated_at_utc DESC;
                """,
                session.Connection, session.Transaction))
            {
                mCmd.Parameters.AddWithValue("tid", tenantId);
                mCmd.Parameters.AddWithValue("scoped", isOutletRestricted ? scopedOutletId : Guid.Empty);
                await using var r = await mCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    metrics.Add(new
                    {
                        outletId = r.GetGuid(0),
                        outletName = r.GetString(1),
                        cashVarianceMinor = r.GetInt64(2),
                        voidCountToday = r.GetInt32(3),
                        refundCountToday = r.GetInt32(4),
                        unacknowledgedMarginAlerts = r.GetInt32(5),
                        overloadedKitchenStations = r.GetInt32(6),
                        updatedAtUtc = r.GetDateTime(7)
                    });
                }
            }

            var approvals = new List<object>();
            await using (var aCmd = new NpgsqlCommand(
                """
                SELECT a.approval_id, a.outlet_id, COALESCE(o.display_name, 'Outlet'), a.request_type,
                       a.permission_code, a.requested_by_name, a.requested_amount_minor, a.requested_discount_bps,
                       a.reason, a.status, a.signed_override_token, a.expires_at_utc, a.created_at_utc
                FROM public.cloud_remote_approval_queue a
                LEFT JOIN public.outlets o ON o.outlet_id = a.outlet_id
                WHERE a.tenant_id = @tid
                  AND (@scoped = '00000000-0000-0000-0000-000000000000'::uuid OR a.outlet_id = @scoped)
                ORDER BY a.created_at_utc DESC LIMIT 40;
                """,
                session.Connection, session.Transaction))
            {
                aCmd.Parameters.AddWithValue("tid", tenantId);
                aCmd.Parameters.AddWithValue("scoped", isOutletRestricted ? scopedOutletId : Guid.Empty);
                await using var r = await aCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    approvals.Add(new
                    {
                        approvalId = r.GetGuid(0),
                        outletId = r.GetGuid(1),
                        outletName = r.GetString(2),
                        requestType = r.GetString(3),
                        permissionCode = r.GetString(4),
                        requestedByName = r.GetString(5),
                        requestedAmountMinor = r.GetInt64(6),
                        requestedDiscountBps = r.GetInt32(7),
                        reason = r.GetString(8),
                        status = r.GetString(9),
                        signedOverrideToken = r.IsDBNull(10) ? null : r.GetString(10),
                        expiresAtUtc = r.GetDateTime(11),
                        createdAtUtc = r.GetDateTime(12)
                    });
                }
            }

            return Results.Ok(new { metrics, approvals });
        }).RequireAuthorization("TenantOwner");

        app.MapPost("/api/v1/owner/cloud/remote-approvals/{approvalId:guid}/resolve", async (
            Guid approvalId,
            CloudResolveRemoteApprovalRequest req,
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            Ed25519KeyPair keys,
            CancellationToken ct) =>
        {
            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            var (isOutletRestricted, scopedOutletId) = TenantDbSessionFactory.GetAuthenticatedOutletScope(user);
            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            Guid outletId;
            string permCode, curStatus;
            await using (var sel = new NpgsqlCommand(
                "SELECT outlet_id, permission_code, status FROM public.cloud_remote_approval_queue WHERE tenant_id = @tid AND approval_id = @aid FOR UPDATE;",
                session.Connection, session.Transaction))
            {
                sel.Parameters.AddWithValue("tid", tenantId);
                sel.Parameters.AddWithValue("aid", approvalId);
                await using var r = await sel.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) return Results.NotFound(new { error = "APPROVAL_NOT_FOUND" });
                outletId = r.GetGuid(0);
                permCode = r.GetString(1);
                curStatus = r.GetString(2);
            }

            if (isOutletRestricted && outletId != scopedOutletId)
            {
                return Results.Json(new { error = "CROSS_OUTLET_FORBIDDEN" }, statusCode: StatusCodes.Status403Forbidden);
            }

            if (!string.Equals(curStatus, "PENDING", StringComparison.OrdinalIgnoreCase))
            {
                return Results.Conflict(new { error = "ALREADY_RESOLVED", status = curStatus });
            }

            var nextStatus = req.Approve ? "APPROVED" : "REJECTED";
            string? signedToken = null;
            if (req.Approve)
            {
                var tokenId = $"CLDOV-{approvalId:N}"[..20];
                var msg = Encoding.UTF8.GetBytes($"{tokenId}|{tenantId:D}|{outletId:D}|{permCode}|{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
                var sig = Ed25519LicenseAuthority.SignBytes(msg, keys.PrivateKey32);
                signedToken = $"{tokenId}.{Convert.ToHexString(sig)[..24]}";
            }

            await using (var upd = new NpgsqlCommand(
                "UPDATE public.cloud_remote_approval_queue SET status = @st, signed_override_token = @tok, resolved_at_utc = NOW() WHERE approval_id = @aid;",
                session.Connection, session.Transaction))
            {
                upd.Parameters.AddWithValue("st", nextStatus);
                upd.Parameters.AddWithValue("tok", (object?)signedToken ?? DBNull.Value);
                upd.Parameters.AddWithValue("aid", approvalId);
                await upd.ExecuteNonQueryAsync(ct);
            }

            await session.CommitAsync(ct);
            return Results.Ok(new { approvalId, status = nextStatus, signedOverrideToken = signedToken });
        }).RequireAuthorization("TenantOwner");
    }

    private static async Task<IResult> BuildActivationKitResponseAsync(
        Guid tenantId,
        HttpContext httpCtx,
        TenantDbSessionFactory db,
        ControlPlaneJwtService jwt,
        Ed25519KeyPair keys,
        CancellationToken ct)
    {
        await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

        string brandName = string.Empty, packId = "IN-GST-DPDP", licenseStatus = "ACTIVE";
        Guid outletId = Guid.Empty;
        string outletCode = "OUTLET-001", posProfile = "FULL_DINE_IN_TABLE";

        await using (var cmd = new NpgsqlCommand(
            @"SELECT t.brand_name, t.jurisdiction_pack_id, t.license_status, o.outlet_id, o.outlet_code, o.pos_profile
              FROM public.tenants t
              JOIN public.outlets o ON o.tenant_id = t.tenant_id
              WHERE t.tenant_id = @tid
              ORDER BY o.created_at_utc LIMIT 1;",
            session.Connection, session.Transaction))
        {
            cmd.Parameters.AddWithValue("tid", tenantId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return Results.NotFound(new { error = "TENANT_OR_OUTLET_NOT_FOUND" });
            brandName = r.GetString(0);
            packId = r.GetString(1);
            licenseStatus = r.GetString(2);
            outletId = r.GetGuid(3);
            outletCode = r.GetString(4);
            posProfile = r.GetString(5);
        }

        string? bundleJson = null, bundleSig = null;
        await using (var bCmd = new NpgsqlCommand(
            @"SELECT payload_json::text, ed25519_signature FROM public.entitlement_bundles
              WHERE tenant_id = @tid AND outlet_id = @oid
              ORDER BY issued_at_utc DESC LIMIT 1;",
            session.Connection, session.Transaction))
        {
            bCmd.Parameters.AddWithValue("tid", tenantId);
            bCmd.Parameters.AddWithValue("oid", outletId);
            await using var br = await bCmd.ExecuteReaderAsync(ct);
            if (await br.ReadAsync(ct))
            {
                bundleJson = br.GetString(0);
                bundleSig = br.GetString(1);
            }
        }

        var scheme = string.IsNullOrWhiteSpace(httpCtx.Request.Headers["X-Forwarded-Proto"].FirstOrDefault())
            ? httpCtx.Request.Scheme
            : httpCtx.Request.Headers["X-Forwarded-Proto"].FirstOrDefault()!;
        var cloudOrigin = $"{scheme}://{httpCtx.Request.Host}";
        var syncToken = jwt.IssueOutletScopedToken(tenantId, outletId, packId, TimeSpan.FromDays(365));

        return Results.Ok(new
        {
            schemaVersion = "2026.2",
            tenantId,
            outletId,
            outletCode,
            brandName,
            jurisdictionPackId = packId,
            licenseStatus,
            posProfile,
            cloudControlPlaneUrl = cloudOrigin,
            cloudSyncToken = syncToken,
            publicKeyBase64 = Convert.ToBase64String(keys.PublicKey32),
            signedBundleJson = bundleJson,
            signedBundleSignature = bundleSig
        });
    }
}
