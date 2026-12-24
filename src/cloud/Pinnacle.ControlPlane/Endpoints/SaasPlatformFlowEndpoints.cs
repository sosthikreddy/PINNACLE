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

using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using Pinnacle.ControlPlane.Auth;
using Pinnacle.ControlPlane.Data;
using Pinnacle.Domain.Compliance;
using Pinnacle.Domain.Enums;
using Pinnacle.Security.Licensing;
using Pinnacle.Security.Network;

namespace Pinnacle.ControlPlane.Endpoints;

public static class LicenseRequestStates
{
    public const string Draft = "DRAFT";
    public const string PendingPayment = "PENDING_PAYMENT";
    public const string PendingApproval = "PENDING_APPROVAL";
    public const string Rejected = "REJECTED";
    public const string ApprovedAwaitingActivation = "APPROVED_AWAITING_ACTIVATION";
    public const string Active = "ACTIVE";
    public const string Suspended = "SUSPENDED";
    public const string Expired = "EXPIRED";

    public static bool CanTransition(string fromState, string toState)
    {
        if (string.Equals(fromState, toState, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return (fromState, toState) switch
        {
            (Draft, PendingPayment) => true,
            (PendingPayment, Draft) => true,
            (PendingPayment, PendingApproval) => true,
            (PendingPayment, ApprovedAwaitingActivation) => true,
            (PendingApproval, ApprovedAwaitingActivation) => true,
            (PendingApproval, Rejected) => true,
            (Rejected, Draft) => true,
            (Rejected, PendingPayment) => true,
            (ApprovedAwaitingActivation, Active) => true,
            (ApprovedAwaitingActivation, Suspended) => true,
            (ApprovedAwaitingActivation, Expired) => true,
            (Active, Suspended) => true,
            (Active, Expired) => true,
            (Suspended, Active) => true,
            (Suspended, ApprovedAwaitingActivation) => true,
            (Expired, PendingPayment) => true,
            _ => false
        };
    }

    public static bool AllowsDownloads(string? status) =>
        string.Equals(status, ApprovedAwaitingActivation, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status, Active, StringComparison.OrdinalIgnoreCase);
}

public sealed record AdminBootstrapRequest(string Username, string? DisplayName, string Password, string? BootstrapSecret = null);

public sealed record UpdatePlatformSettingsRequest(
    string ApprovalMode,
    bool AutoApprovePaid,
    bool AutoApproveTrial,
    int DefaultTrialDays,
    int SessionTimeoutMinutes,
    string[]? AdminIpAllowlist);

public sealed record ClientRegisterRequest(
    string FullName,
    string Email,
    string Password,
    string Phone,
    string RestaurantBrandName,
    string? LegalName,
    string? CountryCode,
    string? StateOrRegion,
    string? JurisdictionPackId,
    string? PrimaryOutletCode,
    string? PrimaryOutletName);

public sealed record ClientLoginRequest(string EmailOrUsername, string Password);

public sealed record SaveLicenseRequestDraft(
    string PosProfile,
    string[] EnabledModules,
    Dictionary<string, int>? TerminalCounts,
    string? RequirementsNotes,
    string? PrimaryOutletName,
    int? OutletCountRequested);

public sealed record SubmitLicensePaymentOrTrialRequest(
    Guid RequestId,
    string PlanType,
    string? BillingCycle,
    string? PaymentGateway,
    string? PaymentReference,
    long? PaymentAmountMinor);

public sealed record AdminApproveLicenseRequest(string? ReviewNotes, int? ValidDays, string? OverridePosProfile, string[]? OverrideModules);
public sealed record AdminRejectLicenseRequest(string Reason, string? ReviewNotes);
public sealed record AdminSuspendLicenseRequest(string? Reason);
public sealed record AdminUpdateTenantModulesRequest(string[] EnabledModules);

public sealed record UpdateSoftwareReleaseRequest(
    string DisplayName,
    string Description,
    string Version,
    string FileName,
    string DownloadPath,
    string? Sha256Hex,
    bool IsActive);

public sealed record MasterAppActivateRequest(
    string EmailOrUsername,
    string Password,
    string LicenseKey,
    string? DeviceName,
    string? MachineFingerprint);

public static class SaasPlatformFlowEndpoints
{
    public static void MapSaasPlatformFlowRoutes(this WebApplication app)
    {
        // =====================================================================
        // PUBLIC MARKETING SHOWCASE & PLANS (Zero tenant data, Zero admin refs)
        // =====================================================================
        app.MapGet("/api/v1/public/plans", async (TenantDbSessionFactory db, CancellationToken ct) =>
        {
            var trialDays = 14;
            try
            {
                await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
                await using var cmd = new NpgsqlCommand("SELECT default_trial_days FROM control_admin.platform_settings WHERE settings_id = 1;", conn);
                if (await cmd.ExecuteScalarAsync(ct) is int td) trialDays = td;
            }
            catch { /* Fallback cleanly if read without admin conn */ }

            var posVariants = PosProfileCatalog.All.Select(p => new
            {
                p.Id,
                p.DisplayName,
                p.Description,
                p.RecommendedModules,
                monthlyPriceInr = GetMonthlyPriceMajor(p.Id, "INR"),
                monthlyPriceUsd = GetMonthlyPriceMajor(p.Id, "USD")
            });

            return Results.Ok(new
            {
                defaultTrialDays = trialDays,
                supportedGateways = new[] { "RAZORPAY", "STRIPE" },
                posVariants,
                addOnModules = new[]
                {
                    new { id = "pos_core", label = "Core Touch Billing & GST/VAT Receipts", required = true },
                    new { id = "payments_dynamic_qr_edc", label = "Dynamic UPI QR, EDC Push & Audited UTR Fallback", required = false },
                    new { id = "petty_cash_vouchers", label = "Petty Cash & Register Drawer Payouts", required = false },
                    new { id = "lan_multi_terminal_failover", label = "Zero-Internet LAN Failover & Multi-Terminal Blocks", required = false },
                    new { id = "staff_pin_nfc_switch", label = "Fast 4-Digit PIN / NFC Operator Switch & Role Caps", required = false },
                    new { id = "menu_pricing_depth", label = "Combos/Thalis, Happy Hours, Channel Pricing & Scale/Open Price", required = false },
                    new { id = "vendors_po_grn", label = "Suppliers, POs, GRN Receiving, Live Costing & Margin Alerts", required = false },
                    new { id = "prep_sub_recipes", label = "Sub-Recipes & Prep Production Batches (FEFO)", required = false },
                    new { id = "inter_outlet_transfers", label = "Inter-Outlet Stock Transfers & Indents", required = false },
                    new { id = "gst_accounting_exports", label = "B2B GSTIN Billing + TallyPrime / Zoho Books / GSTR-1 Bridge", required = false },
                    new { id = "owner_remote_approvals", label = "Owner Mobile Pulse & 1-Tap Cryptographic Remote Approvals", required = false },
                    new { id = "kds_expo_throttling", label = "Kitchen Expo / Pass Pacing & Kitchen Load Throttling", required = false },
                    new { id = "qr_pay_at_table", label = "Guest QR Pay-at-Table Self-Checkout & E-Bill", required = false },
                    new { id = "whatsapp_automation", label = "WhatsApp Business Automation (E-Bills, Khata & Campaigns)", required = false },
                    new { id = "direct_ordering_logistics", label = "Commission-Free Direct Ordering & Hyperlocal Rider Dispatch", required = false },
                    new { id = "waitlist_deposit_reservations", label = "Walk-In Waitlist Queue & Deposit-Backed Reservations", required = false },
                    new { id = "gift_cards_meal_packs", label = "Digital Gift Cards & Prepaid Meal Packs", required = false },
                    new { id = "staff_training_sandbox", label = "Isolated Staff Training / Sandbox Mode", required = false },
                    new { id = "kds", label = "Kitchen Display System (KDS)", required = false },
                    new { id = "menu_media", label = "Bulk Menu Studio (CSV Upload/Download/Edit/Remove)", required = false },
                    new { id = "qr_ordering", label = "Table Guest QR Ordering & E-Bill", required = false },
                    new { id = "ebill", label = "Paperless Receipt & E-Bill Engine", required = false },
                    new { id = "inventory_bom", label = "Recipe BOM & Raw Stock Inventory", required = false },
                    new { id = "khata", label = "Corporate Credit / Khata Ledger", required = false },
                    new { id = "loyalty_crm", label = "Customer Loyalty & CRM", required = false },
                    new { id = "staff_attendance", label = "Biometric Shift Attendance Kiosk", required = false },
                    new { id = "aggregator_gateway", label = "Swiggy / Zomato / ONDC / UberEats Sync", required = false },
                    new { id = "multi_outlet_sync", label = "Cloud Owner Multi-Outlet Live Tracker", required = false },
                    new { id = "reservations", label = "Table Reservations & Waitlist", required = false },
                    new { id = "forecasting", label = "AI Prep & Demand Forecasting", required = false }
                }
            });
        });

        // =====================================================================
        // CLIENT PORTAL AUTH: OWNER ACCOUNT CREATION & SIGN IN (Stages 2)
        // =====================================================================
        app.MapPost("/api/v1/client/auth/register", async (
            ClientRegisterRequest req,
            TenantDbSessionFactory db,
            ControlPlaneJwtService jwt,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.FullName) ||
                string.IsNullOrWhiteSpace(req.Email) ||
                string.IsNullOrWhiteSpace(req.Password) || req.Password.Length < 8 ||
                string.IsNullOrWhiteSpace(req.Phone) ||
                string.IsNullOrWhiteSpace(req.RestaurantBrandName))
            {
                return Results.BadRequest(new { error = "INVALID_REGISTRATION_DETAILS", message = "Full name, valid email, phone, restaurant name, and min 8-char password are required." });
            }

            var emailNorm = req.Email.Trim().ToLowerInvariant();
            if (!emailNorm.Contains('@'))
            {
                return Results.BadRequest(new { error = "INVALID_EMAIL", message = "Please provide a valid email address." });
            }

            var country = string.IsNullOrWhiteSpace(req.CountryCode) ? "IN" : req.CountryCode.Trim().ToUpperInvariant();
            var region = string.IsNullOrWhiteSpace(req.StateOrRegion) ? (country == "IN" ? "Karnataka" : "Default") : req.StateOrRegion.Trim();
            var packId = string.IsNullOrWhiteSpace(req.JurisdictionPackId)
                ? (country switch { "US" => "US-SALES-TAX", "EU" => "EU-GDPR-TSE", "SA" => "GCC-ZATCA", _ => "IN-GST-DPDP" })
                : req.JurisdictionPackId.Trim().ToUpperInvariant();

            var legalName = string.IsNullOrWhiteSpace(req.LegalName) ? $"{req.RestaurantBrandName.Trim()} Hospitality" : req.LegalName.Trim();
            var check = SignupComplianceValidator.ValidateOnboarding(legalName, req.RestaurantBrandName, country, region, packId, true);
            if (!check.IsValid)
            {
                return Results.BadRequest(new { error = check.ErrorCode, message = check.Message });
            }

            await using (var admConn = await db.OpenAdminCatalogConnectionAsync(ct))
            await using (var dupCmd = new NpgsqlCommand(
                "SELECT 1 FROM public.tenant_owner_accounts WHERE LOWER(email) = @e OR LOWER(username) = @e LIMIT 1;",
                admConn))
            {
                dupCmd.Parameters.AddWithValue("e", emailNorm);
                if (await dupCmd.ExecuteScalarAsync(ct) is not null)
                {
                    return Results.Conflict(new { error = "ACCOUNT_ALREADY_EXISTS", message = "An account with this email is already registered." });
                }
            }

            var tenantId = Guid.NewGuid();
            var outletId = Guid.NewGuid();
            var accountId = Guid.NewGuid();
            var (hash, salt) = PlatformAdminAuthenticator.HashPassword(req.Password);

            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            await using (var insT = new NpgsqlCommand(
                @"INSERT INTO public.tenants
                  (tenant_id, legal_name, brand_name, country_code, state_or_region, jurisdiction_pack_id, compliance_accepted_at_utc, data_boundary_mode, license_status)
                  VALUES (@tid, @legal, @brand, @country, @region, @pack, NOW(), 'MODE_A', 'PENDING_SETUP');",
                session.Connection, session.Transaction))
            {
                insT.Parameters.AddWithValue("tid", tenantId);
                insT.Parameters.AddWithValue("legal", legalName);
                insT.Parameters.AddWithValue("brand", req.RestaurantBrandName.Trim());
                insT.Parameters.AddWithValue("country", country);
                insT.Parameters.AddWithValue("region", region);
                insT.Parameters.AddWithValue("pack", packId);
                await insT.ExecuteNonQueryAsync(ct);
            }

            await using (var insO = new NpgsqlCommand(
                @"INSERT INTO public.outlets
                  (outlet_id, tenant_id, outlet_code, display_name, country_code, state_or_region, jurisdiction_pack_id, status, pos_profile)
                  VALUES (@oid, @tid, @code, @name, @country, @region, @pack, 'PENDING_ACTIVATION', 'FULL_DINE_IN_TABLE');",
                session.Connection, session.Transaction))
            {
                insO.Parameters.AddWithValue("oid", outletId);
                insO.Parameters.AddWithValue("tid", tenantId);
                insO.Parameters.AddWithValue("code", string.IsNullOrWhiteSpace(req.PrimaryOutletCode) ? "OUTLET-001" : req.PrimaryOutletCode.Trim().ToUpperInvariant());
                insO.Parameters.AddWithValue("name", string.IsNullOrWhiteSpace(req.PrimaryOutletName) ? req.RestaurantBrandName.Trim() : req.PrimaryOutletName.Trim());
                insO.Parameters.AddWithValue("country", country);
                insO.Parameters.AddWithValue("region", region);
                insO.Parameters.AddWithValue("pack", packId);
                await insO.ExecuteNonQueryAsync(ct);
            }

            await using (var insA = new NpgsqlCommand(
                @"INSERT INTO public.tenant_owner_accounts
                  (account_id, tenant_id, username, display_name, full_name, email, phone, role, password_hash, password_salt, is_active)
                  VALUES (@aid, @tid, @u, @dn, @fn, @em, @ph, 'RESTAURANT_OWNER', @h, @s, TRUE);",
                session.Connection, session.Transaction))
            {
                insA.Parameters.AddWithValue("aid", accountId);
                insA.Parameters.AddWithValue("tid", tenantId);
                insA.Parameters.AddWithValue("u", emailNorm);
                insA.Parameters.AddWithValue("dn", req.FullName.Trim());
                insA.Parameters.AddWithValue("fn", req.FullName.Trim());
                insA.Parameters.AddWithValue("em", emailNorm);
                insA.Parameters.AddWithValue("ph", req.Phone.Trim());
                insA.Parameters.AddWithValue("h", hash);
                insA.Parameters.AddWithValue("s", salt);
                await insA.ExecuteNonQueryAsync(ct);
            }

            await session.CommitAsync(ct);

            var token = jwt.IssueTenantOwnerToken(tenantId, outletId, packId, TimeSpan.FromHours(12));
            return Results.Created($"/api/v1/client/license-request", new
            {
                accessToken = token,
                role = "RESTAURANT_OWNER",
                accountId,
                tenantId,
                primaryOutletId = outletId,
                fullName = req.FullName.Trim(),
                email = emailNorm,
                phone = req.Phone.Trim(),
                restaurantBrandName = req.RestaurantBrandName.Trim(),
                jurisdictionPackId = packId
            });
        });

        app.MapPost("/api/v1/client/auth/login", async (
            ClientLoginRequest req,
            TenantDbSessionFactory db,
            ControlPlaneJwtService jwt,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.EmailOrUsername) || string.IsNullOrWhiteSpace(req.Password))
            {
                return Results.Unauthorized();
            }

            var loginId = req.EmailOrUsername.Trim().ToLowerInvariant();
            await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
            await using var cmd = new NpgsqlCommand(
                @"SELECT a.account_id, a.tenant_id, COALESCE(a.full_name, a.display_name), COALESCE(a.email, a.username), COALESCE(a.phone, ''),
                         a.password_hash, a.password_salt, a.is_active, a.role,
                         t.brand_name, t.jurisdiction_pack_id, t.license_status,
                         (SELECT o.outlet_id FROM public.outlets o WHERE o.tenant_id = a.tenant_id ORDER BY o.created_at_utc LIMIT 1) AS primary_outlet_id
                  FROM public.tenant_owner_accounts a
                  JOIN public.tenants t ON t.tenant_id = a.tenant_id
                  WHERE LOWER(COALESCE(a.email, '')) = @id OR LOWER(a.username) = @id
                  LIMIT 1;",
                conn);
            cmd.Parameters.AddWithValue("id", loginId);

            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
            {
                return Results.Unauthorized();
            }

            var accountId = r.GetGuid(0);
            var tenantId = r.GetGuid(1);
            var fullName = r.GetString(2);
            var email = r.GetString(3);
            var phone = r.GetString(4);
            var hash = r.GetString(5);
            var salt = r.GetString(6);
            var isActive = r.GetBoolean(7);
            var role = r.GetString(8);
            var brandName = r.GetString(9);
            var packId = r.GetString(10);
            var licenseStatus = r.GetString(11);
            var outletId = r.IsDBNull(12) ? Guid.Empty : r.GetGuid(12);

            if (!isActive || role != "RESTAURANT_OWNER" || !PlatformAdminAuthenticator.VerifyPassword(req.Password, hash, salt))
            {
                return Results.Unauthorized();
            }

            var token = jwt.IssueTenantOwnerToken(tenantId, outletId, packId, TimeSpan.FromHours(12));
            return Results.Ok(new
            {
                accessToken = token,
                role,
                accountId,
                tenantId,
                primaryOutletId = outletId,
                fullName,
                email,
                phone,
                restaurantBrandName = brandName,
                jurisdictionPackId = packId,
                licenseStatus
            });
        });

        // =====================================================================
        // CLIENT STAGE 3 & 4: REQUIREMENTS -> PAYMENT/TRIAL -> REQUEST SUBMISSION
        // =====================================================================
        app.MapGet("/api/v1/client/license-request", async (ClaimsPrincipal user, TenantDbSessionFactory db, CancellationToken ct) =>
        {
            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            await using var cmd = new NpgsqlCommand(
                @"SELECT r.request_id, r.tenant_id, r.outlet_id, r.pos_profile, r.requested_modules, r.terminal_counts_json::text,
                         r.requirements_notes, r.plan_type, r.billing_cycle, r.payment_gateway, r.payment_reference, r.payment_amount_minor,
                         r.payment_status, r.refund_status, r.status, r.license_key, r.rejection_reason, r.review_notes, r.trial_days,
                         r.approved_at_utc, r.activated_at_utc, r.expires_at_utc, r.bound_device_name, r.created_at_utc, r.updated_at_utc,
                         t.brand_name, t.jurisdiction_pack_id, o.display_name
                  FROM public.license_requests r
                  JOIN public.tenants t ON t.tenant_id = r.tenant_id
                  JOIN public.outlets o ON o.outlet_id = r.outlet_id
                  WHERE r.tenant_id = @tid
                  ORDER BY r.created_at_utc DESC LIMIT 1;",
                session.Connection, session.Transaction);
            cmd.Parameters.AddWithValue("tid", tenantId);

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                return Results.Ok(new { exists = false });
            }

            return Results.Ok(new
            {
                exists = true,
                request = MapLicenseRequestRow(reader)
            });
        }).RequireAuthorization("TenantOwner");

        app.MapPost("/api/v1/client/license-request", async (
            SaveLicenseRequestDraft req,
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            if (string.IsNullOrWhiteSpace(req.PosProfile))
            {
                return Results.BadRequest(new { error = "POS_PROFILE_REQUIRED" });
            }

            var posProfile = req.PosProfile.Trim().ToUpperInvariant();
            if (!PosProfileCatalog.All.Any(p => p.Id == posProfile))
            {
                return Results.BadRequest(new { error = "UNKNOWN_POS_PROFILE" });
            }

            var modules = req.EnabledModules is { Length: > 0 }
                ? req.EnabledModules.Select(m => m.Trim().ToLowerInvariant()).Distinct().ToArray()
                : ["pos_core", "kds", "menu_media", "qr_ordering", "ebill"];

            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            Guid outletId;
            await using (var oCmd = new NpgsqlCommand(
                "SELECT outlet_id FROM public.outlets WHERE tenant_id = @tid ORDER BY created_at_utc LIMIT 1;",
                session.Connection, session.Transaction))
            {
                oCmd.Parameters.AddWithValue("tid", tenantId);
                var obj = await oCmd.ExecuteScalarAsync(ct);
                if (obj is not Guid oid) return Results.NotFound(new { error = "OUTLET_NOT_FOUND" });
                outletId = oid;
            }

            if (!string.IsNullOrWhiteSpace(req.PrimaryOutletName))
            {
                await using var upO = new NpgsqlCommand(
                    "UPDATE public.outlets SET display_name = @dn, pos_profile = @pos WHERE outlet_id = @oid;",
                    session.Connection, session.Transaction);
                upO.Parameters.AddWithValue("dn", req.PrimaryOutletName.Trim());
                upO.Parameters.AddWithValue("pos", posProfile);
                upO.Parameters.AddWithValue("oid", outletId);
                await upO.ExecuteNonQueryAsync(ct);
            }

            Guid? existingId = null;
            string? existingStatus = null;
            await using (var chk = new NpgsqlCommand(
                "SELECT request_id, status FROM public.license_requests WHERE tenant_id = @tid ORDER BY created_at_utc DESC LIMIT 1;",
                session.Connection, session.Transaction))
            {
                chk.Parameters.AddWithValue("tid", tenantId);
                await using var rr = await chk.ExecuteReaderAsync(ct);
                if (await rr.ReadAsync(ct))
                {
                    existingId = rr.GetGuid(0);
                    existingStatus = rr.GetString(1);
                }
            }

            var termsJson = JsonSerializer.Serialize(req.TerminalCounts ?? new Dictionary<string, int>
            {
                ["Owner"] = 1, ["Manager"] = 2, ["Cashier"] = 2, ["Captain"] = 4, ["KitchenStaff"] = 2, ["Employee"] = 15
            });

            Guid requestId;
            if (existingId.HasValue && (existingStatus == LicenseRequestStates.Draft || existingStatus == LicenseRequestStates.PendingPayment || existingStatus == LicenseRequestStates.Rejected))
            {
                if (!LicenseRequestStates.CanTransition(existingStatus, LicenseRequestStates.PendingPayment))
                {
                    return Results.Conflict(new { error = "INVALID_STATE_TRANSITION", currentStatus = existingStatus });
                }

                requestId = existingId.Value;
                await using var upd = new NpgsqlCommand(
                    @"UPDATE public.license_requests
                      SET pos_profile = @pos, requested_modules = @mods, terminal_counts_json = @terms::jsonb,
                          requirements_notes = @notes, status = 'PENDING_PAYMENT', rejection_reason = NULL, updated_at_utc = NOW()
                      WHERE request_id = @rid;",
                    session.Connection, session.Transaction);
                upd.Parameters.AddWithValue("pos", posProfile);
                upd.Parameters.AddWithValue("mods", modules);
                upd.Parameters.AddWithValue("terms", termsJson);
                upd.Parameters.AddWithValue("notes", (object?)req.RequirementsNotes?.Trim() ?? DBNull.Value);
                upd.Parameters.AddWithValue("rid", requestId);
                await upd.ExecuteNonQueryAsync(ct);
            }
            else if (existingId.HasValue && (existingStatus == LicenseRequestStates.ApprovedAwaitingActivation || existingStatus == LicenseRequestStates.Active || existingStatus == LicenseRequestStates.PendingApproval))
            {
                return Results.Conflict(new { error = "REQUEST_LOCKED_IN_CURRENT_STATE", status = existingStatus });
            }
            else
            {
                Guid? ownerId = null;
                await using (var owCmd = new NpgsqlCommand(
                    "SELECT account_id FROM public.tenant_owner_accounts WHERE tenant_id = @tid ORDER BY created_at_utc LIMIT 1;",
                    session.Connection, session.Transaction))
                {
                    owCmd.Parameters.AddWithValue("tid", tenantId);
                    ownerId = (await owCmd.ExecuteScalarAsync(ct)) as Guid?;
                }

                requestId = Guid.NewGuid();
                await using var ins = new NpgsqlCommand(
                    @"INSERT INTO public.license_requests
                      (request_id, tenant_id, outlet_id, owner_account_id, pos_profile, requested_modules, terminal_counts_json, requirements_notes, status)
                      VALUES (@rid, @tid, @oid, @aid, @pos, @mods, @terms::jsonb, @notes, 'PENDING_PAYMENT');",
                    session.Connection, session.Transaction);
                ins.Parameters.AddWithValue("rid", requestId);
                ins.Parameters.AddWithValue("tid", tenantId);
                ins.Parameters.AddWithValue("oid", outletId);
                ins.Parameters.AddWithValue("aid", (object?)ownerId ?? DBNull.Value);
                ins.Parameters.AddWithValue("pos", posProfile);
                ins.Parameters.AddWithValue("mods", modules);
                ins.Parameters.AddWithValue("terms", termsJson);
                ins.Parameters.AddWithValue("notes", (object?)req.RequirementsNotes?.Trim() ?? DBNull.Value);
                await ins.ExecuteNonQueryAsync(ct);
            }

            await session.CommitAsync(ct);
            return Results.Ok(new { requestId, status = LicenseRequestStates.PendingPayment, posProfile, requestedModules = modules });
        }).RequireAuthorization("TenantOwner");

        app.MapPost("/api/v1/client/license-request/submit", async (
            SubmitLicensePaymentOrTrialRequest req,
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            Ed25519KeyPair keys,
            CancellationToken ct) =>
        {
            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            var plan = req.PlanType?.Trim().ToUpperInvariant();
            if (plan != "FREE_TRIAL" && plan != "PAID_PREMIUM")
            {
                return Results.BadRequest(new { error = "INVALID_PLAN_TYPE", message = "Select either FREE_TRIAL or PAID_PREMIUM." });
            }

            if (plan == "PAID_PREMIUM" && string.IsNullOrWhiteSpace(req.PaymentGateway))
            {
                return Results.BadRequest(new { error = "PAYMENT_GATEWAY_REQUIRED" });
            }

            var (approvalMode, autoPaid, autoTrial, trialDays) = await ReadApprovalSettingsAsync(db, ct);

            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            string? curStatus, posProfile;
            Guid outletId;
            string[] mods;
            string termsText;
            string packId = "IN-GST-DPDP";

            int outletCount = 1;
            await using (var q = new NpgsqlCommand(
                @"SELECT r.status, r.pos_profile, r.outlet_id, r.requested_modules, r.terminal_counts_json::text,
                         t.jurisdiction_pack_id,
                         GREATEST(1, (SELECT COUNT(*)::int FROM public.outlets o2 WHERE o2.tenant_id = r.tenant_id))
                  FROM public.license_requests r
                  JOIN public.tenants t ON t.tenant_id = r.tenant_id
                  WHERE r.request_id = @rid AND r.tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                q.Parameters.AddWithValue("rid", req.RequestId);
                q.Parameters.AddWithValue("tid", tenantId);
                await using var r = await q.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) return Results.NotFound(new { error = "LICENSE_REQUEST_NOT_FOUND" });
                curStatus = r.GetString(0);
                posProfile = r.GetString(1);
                outletId = r.GetGuid(2);
                mods = r.GetFieldValue<string[]>(3);
                termsText = r.GetString(4);
                packId = r.GetString(5);
                outletCount = Math.Max(1, r.GetInt32(6));
            }

            if (!LicenseRequestStates.CanTransition(curStatus, LicenseRequestStates.PendingApproval))
            {
                return Results.Conflict(new { error = "INVALID_STATE_TRANSITION", currentStatus = curStatus });
            }

            var billingCycleNorm = string.IsNullOrWhiteSpace(req.BillingCycle)
                ? (plan == "FREE_TRIAL" ? "TRIAL" : "MONTHLY")
                : req.BillingCycle.Trim().ToUpperInvariant();
            var gateway = plan == "FREE_TRIAL" ? "TRIAL_ZERO" : req.PaymentGateway!.Trim().ToUpperInvariant();

            // Check whether a cryptographically verified PAID webhook order already settled this request.
            string? verifiedOrderRef = null;
            long? verifiedOrderAmountMinor = null;
            if (plan == "PAID_PREMIUM")
            {
                await using var ordChk = new NpgsqlCommand(
                    @"SELECT gateway_order_ref, amount_minor
                      FROM public.payment_orders
                      WHERE request_id = @rid AND tenant_id = @tid AND status = 'PAID' AND webhook_verified_at_utc IS NOT NULL
                      ORDER BY webhook_verified_at_utc DESC
                      LIMIT 1;",
                    session.Connection, session.Transaction);
                ordChk.Parameters.AddWithValue("rid", req.RequestId);
                ordChk.Parameters.AddWithValue("tid", tenantId);
                await using var ordr = await ordChk.ExecuteReaderAsync(ct);
                if (await ordr.ReadAsync(ct))
                {
                    verifiedOrderRef = ordr.GetString(0);
                    verifiedOrderAmountMinor = ordr.GetInt64(1);
                }
            }

            var hasVerifiedGatewayPayment = plan == "PAID_PREMIUM" && verifiedOrderRef is not null;
            var currency = ResolveCurrencyForJurisdiction(packId);
            var serverComputedAmountMinor = plan == "FREE_TRIAL"
                ? 0L
                : ComputeAuthoritativePlanAmountMinor(posProfile, billingCycleNorm, currency, outletCount);

            var payRef = plan == "FREE_TRIAL"
                ? $"TRIAL-{DateTime.UtcNow:yyyyMMddHHmmss}"
                : verifiedOrderRef;
            var payStatus = plan == "FREE_TRIAL"
                ? "TRIAL_ACTIVE"
                : (hasVerifiedGatewayPayment ? "PAID" : "UNPAID");
            var amountMinor = plan == "FREE_TRIAL"
                ? 0L
                : (verifiedOrderAmountMinor ?? serverComputedAmountMinor);

            // Commercial subscriptions MUST NEVER auto-approve without verified payment gateway settlement.
            var shouldAutoApprove = approvalMode == "AUTO" && ((plan == "FREE_TRIAL" && autoTrial) || (hasVerifiedGatewayPayment && autoPaid));
            var targetStatus = shouldAutoApprove ? LicenseRequestStates.ApprovedAwaitingActivation : LicenseRequestStates.PendingApproval;
            var licenseKey = shouldAutoApprove ? GenerateLicenseKey() : null;
            var validDays = plan == "FREE_TRIAL" ? trialDays : (billingCycleNorm == "ANNUAL" ? 365 : 30);
            DateTimeOffset? deterministicExpiry = shouldAutoApprove ? DateTimeOffset.UtcNow.AddDays(validDays) : null;

            await using (var upd = new NpgsqlCommand(
                @"UPDATE public.license_requests
                  SET plan_type = @pt, billing_cycle = @bc, payment_gateway = @gw, payment_reference = @pref,
                      payment_amount_minor = @amt, payment_status = @pstat, status = @st, trial_days = @td,
                      license_key = COALESCE(@lk, license_key),
                      approved_at_utc = CASE WHEN @st = 'APPROVED_AWAITING_ACTIVATION' THEN COALESCE(approved_at_utc, NOW()) ELSE NULL END,
                      expires_at_utc = CASE WHEN @st = 'APPROVED_AWAITING_ACTIVATION' THEN COALESCE(expires_at_utc, @exp) ELSE expires_at_utc END,
                      updated_at_utc = NOW()
                  WHERE request_id = @rid;",
                session.Connection, session.Transaction))
            {
                upd.Parameters.AddWithValue("pt", plan);
                upd.Parameters.AddWithValue("bc", billingCycleNorm);
                upd.Parameters.AddWithValue("gw", gateway);
                upd.Parameters.Add(new NpgsqlParameter("pref", NpgsqlTypes.NpgsqlDbType.Text)
                {
                    Value = (object?)payRef ?? DBNull.Value
                });
                upd.Parameters.AddWithValue("amt", amountMinor);
                upd.Parameters.AddWithValue("pstat", payStatus);
                upd.Parameters.AddWithValue("st", targetStatus);
                upd.Parameters.AddWithValue("td", trialDays);
                upd.Parameters.Add(new NpgsqlParameter("lk", NpgsqlTypes.NpgsqlDbType.Text)
                {
                    Value = (object?)licenseKey ?? DBNull.Value
                });
                upd.Parameters.Add(new NpgsqlParameter("exp", NpgsqlTypes.NpgsqlDbType.TimestampTz)
                {
                    Value = deterministicExpiry.HasValue ? deterministicExpiry.Value.UtcDateTime : DBNull.Value
                });
                upd.Parameters.AddWithValue("rid", req.RequestId);
                await upd.ExecuteNonQueryAsync(ct);
            }

            if (shouldAutoApprove && deterministicExpiry.HasValue)
            {
                await IssueBundleWithinSessionAsync(session, keys, tenantId, outletId, packId, posProfile, mods, termsText, validDays, 7, ct, deterministicExpiry.Value);
            }

            await session.CommitAsync(ct);
            return Results.Ok(new
            {
                requestId = req.RequestId,
                status = targetStatus,
                autoApproved = shouldAutoApprove,
                licenseKey,
                paymentReference = payRef,
                paymentStatus = payStatus,
                trialDays = plan == "FREE_TRIAL" ? trialDays : (int?)null,
                expiresAtUtc = deterministicExpiry
            });
        }).RequireAuthorization("TenantOwner");

        // =====================================================================
        // CLIENT STAGE 6: GATED SOFTWARE DOWNLOADS + SIGNED TEMPORARY URLS
        // =====================================================================
        app.MapGet("/api/v1/client/software-downloads", async (
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            SignedDownloadTokenService signer,
            CancellationToken ct) =>
        {
            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            Guid requestId = Guid.Empty;
            string? status = null, licenseKey = null, posProfile = null, rejectionReason = null;
            DateTime? approvedAt = null, activatedAt = null, expiresAt = null;
            int trialDays = 14;
            string planType = "UNSELECTED";

            await using (var rCmd = new NpgsqlCommand(
                @"SELECT request_id, status, license_key, pos_profile, rejection_reason, trial_days, plan_type, approved_at_utc, activated_at_utc, expires_at_utc
                  FROM public.license_requests WHERE tenant_id = @tid ORDER BY created_at_utc DESC LIMIT 1;",
                session.Connection, session.Transaction))
            {
                rCmd.Parameters.AddWithValue("tid", tenantId);
                await using var rr = await rCmd.ExecuteReaderAsync(ct);
                if (await rr.ReadAsync(ct))
                {
                    requestId = rr.GetGuid(0);
                    status = rr.GetString(1);
                    licenseKey = rr.IsDBNull(2) ? null : rr.GetString(2);
                    posProfile = rr.GetString(3);
                    rejectionReason = rr.IsDBNull(4) ? null : rr.GetString(4);
                    trialDays = rr.GetInt32(5);
                    planType = rr.GetString(6);
                    approvedAt = rr.IsDBNull(7) ? null : rr.GetDateTime(7);
                    activatedAt = rr.IsDBNull(8) ? null : rr.GetDateTime(8);
                    expiresAt = rr.IsDBNull(9) ? null : rr.GetDateTime(9);
                }
            }

            if (!LicenseRequestStates.AllowsDownloads(status))
            {
                return Results.Ok(new
                {
                    unlocked = false,
                    status = status ?? "NONE",
                    rejectionReason,
                    message = status switch
                    {
                        LicenseRequestStates.PendingApproval => "Your payment/trial is confirmed and awaiting Platform Admin review.",
                        LicenseRequestStates.Rejected => $"License request was rejected: {rejectionReason}",
                        LicenseRequestStates.Suspended => "Your license is suspended. Contact platform support.",
                        _ => "Complete your POS configuration and payment/trial selection to unlock downloads."
                    },
                    artifacts = Array.Empty<object>()
                });
            }

            var artifacts = new List<object>();
            await using (var aCmd = new NpgsqlCommand(
                @"SELECT artifact_id, platform, display_name, description, version, file_name, sha256_hex
                  FROM public.software_releases_catalog
                  WHERE is_active = TRUE
                  ORDER BY CASE WHEN artifact_id = 'desktop-native-installer' THEN 0 WHEN platform = 'windows-desktop' THEN 1 ELSE 2 END, artifact_id;",
                session.Connection, session.Transaction))
            {
                await using var ar = await aCmd.ExecuteReaderAsync(ct);
                while (await ar.ReadAsync(ct))
                {
                    var aid = ar.GetString(0);
                    artifacts.Add(new
                    {
                        artifactId = aid,
                        platform = ar.GetString(1),
                        displayName = ar.GetString(2),
                        description = ar.GetString(3),
                        version = ar.GetString(4),
                        fileName = ar.GetString(5),
                        sha256Hex = ar.IsDBNull(6) ? null : ar.GetString(6),
                        signedDownloadUrl = signer.CreateSignedUrl(aid, tenantId, requestId, TimeSpan.FromMinutes(15))
                    });
                }
            }

            return Results.Ok(new
            {
                unlocked = true,
                requestId,
                status,
                licenseKey,
                posProfile,
                planType,
                trialDays,
                approvedAtUtc = approvedAt,
                activatedAtUtc = activatedAt,
                expiresAtUtc = expiresAt,
                artifacts
            });
        }).RequireAuthorization("TenantOwner");

        // Signed Download File Streamer (validates HMAC + live DB APPROVED/ACTIVE state before serving)
        app.MapMethods("/api/v1/downloads/file/{artifactId}", ["GET", "HEAD"], async (
            string artifactId,
            Guid tid,
            Guid rid,
            long exp,
            string sig,
            TenantDbSessionFactory db,
            SignedDownloadTokenService signer,
            CancellationToken ct) =>
        {
            if (!signer.Verify(artifactId, tid, rid, exp, sig))
            {
                return Results.Json(new { error = "INVALID_OR_EXPIRED_DOWNLOAD_LINK" }, statusCode: StatusCodes.Status403Forbidden);
            }

            await using var session = await db.OpenTenantSessionAsync(tid, ct);
            string? reqStatus = null;
            await using (var stCmd = new NpgsqlCommand(
                @"SELECT r.status FROM public.license_requests r
                  JOIN public.tenants t ON t.tenant_id = r.tenant_id
                  WHERE r.request_id = @rid AND r.tenant_id = @tid AND t.license_status <> 'REVOKED';",
                session.Connection, session.Transaction))
            {
                stCmd.Parameters.AddWithValue("rid", rid);
                stCmd.Parameters.AddWithValue("tid", tid);
                reqStatus = (await stCmd.ExecuteScalarAsync(ct)) as string;
            }

            if (!LicenseRequestStates.AllowsDownloads(reqStatus))
            {
                return Results.Json(new { error = "LICENSE_NOT_APPROVED_OR_SUSPENDED" }, statusCode: StatusCodes.Status403Forbidden);
            }

            string? fileName = null, platform = null;
            await using (var artCmd = new NpgsqlCommand(
                "SELECT file_name, platform FROM public.software_releases_catalog WHERE artifact_id = @aid AND is_active = TRUE;",
                session.Connection, session.Transaction))
            {
                artCmd.Parameters.AddWithValue("aid", artifactId);
                await using var r = await artCmd.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    fileName = r.GetString(0);
                    platform = r.GetString(1);
                }
            }

            if (fileName is null)
            {
                return Results.NotFound(new { error = "ARTIFACT_NOT_FOUND" });
            }

            var resolvedPath = ResolveArtifactDiskPath(platform!, fileName);
            if (resolvedPath is null || !File.Exists(resolvedPath))
            {
                return Results.NotFound(new { error = "ARTIFACT_FILE_MISSING_ON_SERVER", expected = fileName });
            }

            var contentType = fileName.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)
                ? "application/vnd.android.package-archive"
                : fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? "application/vnd.microsoft.portable-executable"
                    : "application/zip";
            return Results.File(resolvedPath, contentType, fileDownloadName: fileName, enableRangeProcessing: true);
        });

        // =====================================================================
        // ISOLATED ADMIN: ONE-TIME CREDENTIAL BOOTSTRAP + SETTINGS + STAGE 5 QUEUE
        // =====================================================================
        app.MapGet("/api/v1/admin/auth/bootstrap-status", async (HttpContext ctx, TenantDbSessionFactory db, IConfiguration config, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
            await using var cmd = new NpgsqlCommand(
                @"SELECT (SELECT COUNT(*)::int FROM control_admin.platform_admins WHERE is_active = TRUE) > 0
                      OR COALESCE((SELECT initialized FROM control_admin.admin_bootstrap_state WHERE lock_id = 1), FALSE);",
                conn);
            var initialized = Convert.ToBoolean(await cmd.ExecuteScalarAsync(ct));
            var bootstrapConfigured = ResolveAdminBootstrapSecretBytes(config) is not null;
            var mfaRequired = !IsLocalAdminTotpDisabled(ctx, config);
            return Results.Ok(new { initialized, signupAllowed = false, bootstrapSecretConfigured = !initialized && bootstrapConfigured, mfaRequired });
        });

        app.MapPost("/api/v1/admin/auth/bootstrap", async (
            AdminBootstrapRequest req,
            HttpContext ctx,
            TenantDbSessionFactory db,
            IHostEnvironment env,
            IConfiguration config,
            CancellationToken ct) =>
        {
            string[] dbAllowlist = [];
            try
            {
                await using var preConn = await db.OpenAdminCatalogConnectionAsync(ct);
                await using var setCmd = new NpgsqlCommand("SELECT admin_ip_allowlist FROM control_admin.platform_settings WHERE settings_id = 1;", preConn);
                dbAllowlist = (await setCmd.ExecuteScalarAsync(ct)) as string[] ?? [];
            }
            catch { /* Fail closed below in Production */ }

            if (!IsAdminIpAllowed(ctx, dbAllowlist, env, config))
            {
                return Results.Json(new { error = "ADMIN_IP_NOT_ALLOWLISTED", message = "Bootstrap rejected: client IP is not allowlisted for admin operations." }, statusCode: StatusCodes.Status403Forbidden);
            }

            var expectedSecret = ResolveAdminBootstrapSecretBytes(config);
            if (expectedSecret is null)
            {
                return Results.Json(
                    new { error = "BOOTSTRAP_SECRET_NOT_CONFIGURED", message = "Deployment-time high-entropy PINNACLE_ADMIN_BOOTSTRAP_SECRET (min 24 characters) is required." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var providedSecretRaw = (ctx.Request.Headers["X-Admin-Bootstrap-Secret"].FirstOrDefault() ?? req.BootstrapSecret)?.Trim();
            if (string.IsNullOrWhiteSpace(providedSecretRaw))
            {
                return Results.Json(new { error = "BOOTSTRAP_SECRET_REQUIRED", message = "A valid deployment bootstrap secret is required." }, statusCode: StatusCodes.Status401Unauthorized);
            }

            var expectedHash = SHA256.HashData(expectedSecret);
            var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(providedSecretRaw));
            if (!CryptographicOperations.FixedTimeEquals(expectedHash, providedHash))
            {
                return Results.Json(new { error = "INVALID_BOOTSTRAP_SECRET", message = "Invalid bootstrap secret." }, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (string.IsNullOrWhiteSpace(req.Username) || req.Username.Trim().Length < 3)
            {
                return Results.BadRequest(new { error = "INVALID_ADMIN_CREDENTIALS", message = "Username must be at least 3 characters." });
            }

            if (!IsStrongAdminPassword(req.Password, out var passError))
            {
                return Results.BadRequest(new { error = "WEAK_ADMIN_PASSWORD", message = passError });
            }

            var providedHashHex = Convert.ToHexString(providedHash);

            for (var attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
                    await using var tx = await conn.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);

                    await using (var lockCmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(998877661);", conn, tx))
                    {
                        await lockCmd.ExecuteNonQueryAsync(ct);
                    }

                    bool stateInitialized = false;
                    string? consumedHashHex = null;
                    await using (var stCmd = new NpgsqlCommand(
                        "SELECT initialized, bootstrap_token_sha256 FROM control_admin.admin_bootstrap_state WHERE lock_id = 1 FOR UPDATE;",
                        conn, tx))
                    {
                        await using var sr = await stCmd.ExecuteReaderAsync(ct);
                        if (await sr.ReadAsync(ct))
                        {
                            stateInitialized = sr.GetBoolean(0);
                            consumedHashHex = sr.IsDBNull(1) ? null : sr.GetString(1);
                        }
                    }

                    await using (var chk = new NpgsqlCommand("SELECT COUNT(*)::int FROM control_admin.platform_admins;", conn, tx))
                    {
                        var count = Convert.ToInt32(await chk.ExecuteScalarAsync(ct));
                        if (stateInitialized || count > 0 || string.Equals(consumedHashHex, providedHashHex, StringComparison.OrdinalIgnoreCase))
                        {
                            return Results.Json(
                                new { error = "ADMIN_ALREADY_INITIALIZED", message = "Admin credentials already exist or bootstrap token was already consumed. Public sign-up is permanently disabled." },
                                statusCode: StatusCodes.Status403Forbidden);
                        }
                    }

                    var adminId = Guid.NewGuid();
                    var username = req.Username.Trim();
                    var displayName = string.IsNullOrWhiteSpace(req.DisplayName) ? "Platform Super Admin" : req.DisplayName.Trim();
                    var (hash, salt) = PlatformAdminAuthenticator.HashPassword(req.Password);
                    var totpSecret = PlatformAdminAuthenticator.GenerateTotpSecretBase32();

                    await using (var ins = new NpgsqlCommand(
                        @"INSERT INTO control_admin.platform_admins
                          (admin_id, username, display_name, password_hash, password_salt, mfa_required, totp_secret_base32, is_active, is_bootstrap_admin, created_by_bootstrap_hash)
                          VALUES (@id, @u, @dn, @h, @s, TRUE, @totp, TRUE, TRUE, @bh);",
                        conn, tx))
                    {
                        ins.Parameters.AddWithValue("id", adminId);
                        ins.Parameters.AddWithValue("u", username);
                        ins.Parameters.AddWithValue("dn", displayName);
                        ins.Parameters.AddWithValue("h", hash);
                        ins.Parameters.AddWithValue("s", salt);
                        ins.Parameters.AddWithValue("totp", totpSecret);
                        ins.Parameters.AddWithValue("bh", providedHashHex);
                        await ins.ExecuteNonQueryAsync(ct);
                    }

                    await using (var updState = new NpgsqlCommand(
                        @"INSERT INTO control_admin.admin_bootstrap_state (lock_id, initialized, bootstrapped_admin_id, bootstrap_token_sha256, bootstrapped_at_utc)
                          VALUES (1, TRUE, @aid, @bh, NOW())
                          ON CONFLICT (lock_id) DO UPDATE SET
                              initialized = TRUE,
                              bootstrapped_admin_id = EXCLUDED.bootstrapped_admin_id,
                              bootstrap_token_sha256 = EXCLUDED.bootstrap_token_sha256,
                              bootstrapped_at_utc = NOW();",
                        conn, tx))
                    {
                        updState.Parameters.AddWithValue("aid", adminId);
                        updState.Parameters.AddWithValue("bh", providedHashHex);
                        await updState.ExecuteNonQueryAsync(ct);
                    }

                    await tx.CommitAsync(ct);

                    var mfaRequired = !IsLocalAdminTotpDisabled(ctx, config);
                    var otpauthUri = $"otpauth://totp/PINNACLE-Ops:{Uri.EscapeDataString(username)}?secret={totpSecret}&issuer=PINNACLE-Ops";
                    return Results.Created("/api/v1/admin/auth/login", new
                    {
                        adminId,
                        username,
                        displayName,
                        mfaRequired,
                        totpSecretBase32 = totpSecret,
                        otpauthUri
                    });
                }
                catch (PostgresException pex) when (pex.SqlState == "23505")
                {
                    return Results.Json(
                        new { error = "ADMIN_ALREADY_INITIALIZED", message = "Bootstrap administrator already exists." },
                        statusCode: StatusCodes.Status403Forbidden);
                }
                catch (PostgresException pex) when (pex.SqlState == "40001" && attempt < 3)
                {
                    await Task.Delay(15 + attempt * 20, ct);
                }
            }

            return Results.Json(new { error = "ADMIN_ALREADY_INITIALIZED" }, statusCode: StatusCodes.Status403Forbidden);
        });

        app.MapGet("/api/v1/admin/settings", async (TenantDbSessionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
            await using var cmd = new NpgsqlCommand(
                "SELECT approval_mode, auto_approve_paid, auto_approve_trial, default_trial_days, session_timeout_minutes, admin_ip_allowlist, updated_at_utc FROM control_admin.platform_settings WHERE settings_id = 1;",
                conn);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return Results.NotFound();
            return Results.Ok(new
            {
                approvalMode = r.GetString(0),
                autoApprovePaid = r.GetBoolean(1),
                autoApproveTrial = r.GetBoolean(2),
                defaultTrialDays = r.GetInt32(3),
                sessionTimeoutMinutes = r.GetInt32(4),
                adminIpAllowlist = r.GetFieldValue<string[]>(5),
                updatedAtUtc = r.GetDateTime(6)
            });
        }).RequireAuthorization("PlatformAdmin");

        app.MapPut("/api/v1/admin/settings", async (UpdatePlatformSettingsRequest req, TenantDbSessionFactory db, CancellationToken ct) =>
        {
            var mode = req.ApprovalMode?.Trim().ToUpperInvariant();
            if (mode != "MANUAL" && mode != "AUTO")
            {
                return Results.BadRequest(new { error = "INVALID_APPROVAL_MODE" });
            }

            await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
            await using var cmd = new NpgsqlCommand(
                @"UPDATE control_admin.platform_settings
                  SET approval_mode = @m, auto_approve_paid = @ap, auto_approve_trial = @at,
                      default_trial_days = @td, session_timeout_minutes = @stm, admin_ip_allowlist = @ips, updated_at_utc = NOW()
                  WHERE settings_id = 1;",
                conn);
            cmd.Parameters.AddWithValue("m", mode);
            cmd.Parameters.AddWithValue("ap", req.AutoApprovePaid);
            cmd.Parameters.AddWithValue("at", req.AutoApproveTrial);
            cmd.Parameters.AddWithValue("td", Math.Clamp(req.DefaultTrialDays, 1, 90));
            cmd.Parameters.AddWithValue("stm", Math.Clamp(req.SessionTimeoutMinutes, 5, 120));
            cmd.Parameters.AddWithValue("ips", req.AdminIpAllowlist ?? []);
            await cmd.ExecuteNonQueryAsync(ct);
            return Results.Ok(new { updated = true, approvalMode = mode, req.AutoApprovePaid, req.AutoApproveTrial, req.DefaultTrialDays, req.SessionTimeoutMinutes });
        }).RequireAuthorization("PlatformAdmin");

        app.MapGet("/api/v1/admin/license-requests", async (TenantDbSessionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
            await using var cmd = new NpgsqlCommand(
                @"SELECT r.request_id, r.tenant_id, r.outlet_id, r.pos_profile, r.requested_modules, r.terminal_counts_json::text,
                         r.requirements_notes, r.plan_type, r.billing_cycle, r.payment_gateway, r.payment_reference, r.payment_amount_minor,
                         r.payment_status, r.refund_status, r.status, r.license_key, r.rejection_reason, r.review_notes, r.trial_days,
                         r.approved_at_utc, r.activated_at_utc, r.expires_at_utc, r.bound_device_name, r.created_at_utc, r.updated_at_utc,
                         t.brand_name, t.jurisdiction_pack_id, o.display_name,
                         COALESCE(a.full_name, a.display_name, ''), COALESCE(a.email, a.username, ''), COALESCE(a.phone, '')
                  FROM public.license_requests r
                  JOIN public.tenants t ON t.tenant_id = r.tenant_id
                  JOIN public.outlets o ON o.outlet_id = r.outlet_id
                  LEFT JOIN public.tenant_owner_accounts a ON a.account_id = r.owner_account_id
                  ORDER BY CASE r.status WHEN 'PENDING_APPROVAL' THEN 0 WHEN 'APPROVED_AWAITING_ACTIVATION' THEN 1 WHEN 'ACTIVE' THEN 2 ELSE 3 END, r.created_at_utc DESC;",
                conn);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var list = new List<object>();
            while (await reader.ReadAsync(ct))
            {
                list.Add(MapAdminLicenseRequestRow(reader));
            }
            return Results.Ok(list);
        }).RequireAuthorization("PlatformAdmin");

        app.MapPost("/api/v1/admin/license-requests/{requestId:guid}/approve", async (
            Guid requestId,
            AdminApproveLicenseRequest? req,
            ClaimsPrincipal adminUser,
            TenantDbSessionFactory db,
            Ed25519KeyPair keys,
            CancellationToken ct) =>
        {
            var adminSub = adminUser.FindFirstValue(ClaimTypes.NameIdentifier) ?? adminUser.FindFirstValue("sub");
            Guid? adminId = Guid.TryParse(adminSub, out var aid) ? aid : null;

            Guid tenantId, outletId;
            string curStatus, posProfile, packId, planType, termsText;
            int trialDays;
            string[] mods;

            await using (var admConn = await db.OpenAdminCatalogConnectionAsync(ct))
            await using (var q = new NpgsqlCommand(
                @"SELECT r.tenant_id, r.outlet_id, r.status, r.pos_profile, r.requested_modules, r.terminal_counts_json::text,
                         r.plan_type, r.trial_days, t.jurisdiction_pack_id
                  FROM public.license_requests r
                  JOIN public.tenants t ON t.tenant_id = r.tenant_id
                  WHERE r.request_id = @rid;",
                admConn))
            {
                q.Parameters.AddWithValue("rid", requestId);
                await using var r = await q.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) return Results.NotFound(new { error = "LICENSE_REQUEST_NOT_FOUND" });
                tenantId = r.GetGuid(0);
                outletId = r.GetGuid(1);
                curStatus = r.GetString(2);
                posProfile = r.GetString(3);
                mods = r.GetFieldValue<string[]>(4);
                termsText = r.GetString(5);
                planType = r.GetString(6);
                trialDays = r.GetInt32(7);
                packId = r.GetString(8);
            }

            if (!LicenseRequestStates.CanTransition(curStatus, LicenseRequestStates.ApprovedAwaitingActivation))
            {
                return Results.Conflict(new { error = "INVALID_STATE_TRANSITION", currentStatus = curStatus });
            }

            var finalPos = string.IsNullOrWhiteSpace(req?.OverridePosProfile) ? posProfile : req.OverridePosProfile.Trim().ToUpperInvariant();
            var finalMods = req?.OverrideModules is { Length: > 0 } ? req.OverrideModules : mods;
            var validDays = req?.ValidDays ?? (planType == "FREE_TRIAL" ? trialDays : 365);
            var licenseKey = GenerateLicenseKey();
            var approvalExpiry = DateTimeOffset.UtcNow.AddDays(validDays);

            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);
            await using (var upd = new NpgsqlCommand(
                @"UPDATE public.license_requests
                  SET status = 'APPROVED_AWAITING_ACTIVATION', pos_profile = @pos, requested_modules = @mods,
                      license_key = COALESCE(license_key, @lk), review_notes = @rn, rejection_reason = NULL,
                      reviewed_by_admin_id = @adm,
                      approved_at_utc = COALESCE(approved_at_utc, NOW()),
                      expires_at_utc = COALESCE(expires_at_utc, @exp),
                      updated_at_utc = NOW()
                  WHERE request_id = @rid;",
                session.Connection, session.Transaction))
            {
                upd.Parameters.AddWithValue("pos", finalPos);
                upd.Parameters.AddWithValue("mods", finalMods);
                upd.Parameters.AddWithValue("lk", licenseKey);
                upd.Parameters.AddWithValue("rn", (object?)req?.ReviewNotes ?? DBNull.Value);
                upd.Parameters.AddWithValue("adm", (object?)adminId ?? DBNull.Value);
                upd.Parameters.AddWithValue("exp", approvalExpiry.UtcDateTime);
                upd.Parameters.AddWithValue("rid", requestId);
                await upd.ExecuteNonQueryAsync(ct);
            }

            await IssueBundleWithinSessionAsync(session, keys, tenantId, outletId, packId, finalPos, finalMods, termsText, validDays, 7, ct, approvalExpiry);
            await session.CommitAsync(ct);

            await PortalAndOpsExtensionEndpoints.RecordAdminAuditAsync(
                db,
                PortalAndOpsExtensionEndpoints.ResolveAdminUsername(adminUser),
                "LICENSE_REQUEST_APPROVED",
                tenantId,
                new { requestId, posProfile = finalPos, expiresAtUtc = approvalExpiry },
                null,
                ct);

            return Results.Ok(new { requestId, tenantId, status = LicenseRequestStates.ApprovedAwaitingActivation, licenseKey, posProfile = finalPos, enabledModules = finalMods, expiresAtUtc = approvalExpiry });
        }).RequireAuthorization("PlatformAdmin");

        app.MapPost("/api/v1/admin/license-requests/{requestId:guid}/reject", async (
            Guid requestId,
            AdminRejectLicenseRequest req,
            ClaimsPrincipal adminUser,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Reason))
            {
                return Results.BadRequest(new { error = "REJECTION_REASON_REQUIRED" });
            }

            var adminSub = adminUser.FindFirstValue(ClaimTypes.NameIdentifier) ?? adminUser.FindFirstValue("sub");
            Guid? adminId = Guid.TryParse(adminSub, out var aid) ? aid : null;

            Guid tenantId;
            string curStatus, paymentStatus;
            await using (var admConn = await db.OpenAdminCatalogConnectionAsync(ct))
            await using (var q = new NpgsqlCommand("SELECT tenant_id, status, payment_status FROM public.license_requests WHERE request_id = @rid;", admConn))
            {
                q.Parameters.AddWithValue("rid", requestId);
                await using var r = await q.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) return Results.NotFound(new { error = "LICENSE_REQUEST_NOT_FOUND" });
                tenantId = r.GetGuid(0);
                curStatus = r.GetString(1);
                paymentStatus = r.GetString(2);
            }

            if (!LicenseRequestStates.CanTransition(curStatus, LicenseRequestStates.Rejected))
            {
                return Results.Conflict(new { error = "INVALID_STATE_TRANSITION", currentStatus = curStatus });
            }

            var refundStatus = paymentStatus == "PAID" ? "REFUND_TRIGGERED" : "NONE";
            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);
            await using var upd = new NpgsqlCommand(
                @"UPDATE public.license_requests
                  SET status = 'REJECTED', rejection_reason = @reason, review_notes = @rn,
                      refund_status = @ref, reviewed_by_admin_id = @adm, updated_at_utc = NOW()
                  WHERE request_id = @rid;",
                session.Connection, session.Transaction);
            upd.Parameters.AddWithValue("reason", req.Reason.Trim());
            upd.Parameters.AddWithValue("rn", (object?)req.ReviewNotes ?? DBNull.Value);
            upd.Parameters.AddWithValue("ref", refundStatus);
            upd.Parameters.AddWithValue("adm", (object?)adminId ?? DBNull.Value);
            upd.Parameters.AddWithValue("rid", requestId);
            await upd.ExecuteNonQueryAsync(ct);
            await session.CommitAsync(ct);

            return Results.Ok(new { requestId, status = LicenseRequestStates.Rejected, rejectionReason = req.Reason.Trim(), refundStatus });
        }).RequireAuthorization("PlatformAdmin");

        app.MapPost("/api/v1/admin/license-requests/{requestId:guid}/suspend", async (
            Guid requestId,
            AdminSuspendLicenseRequest? req,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            Guid tenantId;
            await using (var admConn = await db.OpenAdminCatalogConnectionAsync(ct))
            await using (var q = new NpgsqlCommand("SELECT tenant_id FROM public.license_requests WHERE request_id = @rid;", admConn))
            {
                q.Parameters.AddWithValue("rid", requestId);
                var res = await q.ExecuteScalarAsync(ct);
                if (res is not Guid tid) return Results.NotFound(new { error = "LICENSE_REQUEST_NOT_FOUND" });
                tenantId = tid;
            }

            var reason = string.IsNullOrWhiteSpace(req?.Reason) ? "Suspended by Platform Admin." : req.Reason.Trim();
            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            await using (var updR = new NpgsqlCommand(
                "UPDATE public.license_requests SET status = 'SUSPENDED', rejection_reason = @rsn, updated_at_utc = NOW() WHERE request_id = @rid;",
                session.Connection, session.Transaction))
            {
                updR.Parameters.AddWithValue("rsn", reason);
                updR.Parameters.AddWithValue("rid", requestId);
                await updR.ExecuteNonQueryAsync(ct);
            }

            await using (var updT = new NpgsqlCommand(
                "UPDATE public.tenants SET license_status = 'REVOKED', revoked_at_utc = NOW(), revocation_reason = @rsn WHERE tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                updT.Parameters.AddWithValue("rsn", reason);
                updT.Parameters.AddWithValue("tid", tenantId);
                await updT.ExecuteNonQueryAsync(ct);
            }

            await session.CommitAsync(ct);
            return Results.Ok(new { requestId, tenantId, status = LicenseRequestStates.Suspended, reason });
        }).RequireAuthorization("PlatformAdmin");

        app.MapPut("/api/v1/admin/tenants/{tenantId:guid}/modules", async (
            Guid tenantId,
            AdminUpdateTenantModulesRequest req,
            TenantDbSessionFactory db,
            Ed25519KeyPair keys,
            CancellationToken ct) =>
        {
            var nextMods = (req.EnabledModules ?? [])
                .Select(m => m.Trim().ToLowerInvariant())
                .Where(m => !string.IsNullOrWhiteSpace(m))
                .Append("pos_core")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            string packId = "IN-GST-DPDP";
            string posProfile = "FULL_DINE_IN_TABLE";
            await using (var q = new NpgsqlCommand(
                "SELECT jurisdiction_pack_id FROM public.tenants WHERE tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                q.Parameters.AddWithValue("tid", tenantId);
                var p = await q.ExecuteScalarAsync(ct) as string;
                if (p is null) return Results.NotFound(new { error = "TENANT_NOT_FOUND" });
                packId = p;
            }

            var outlets = new List<(Guid OutletId, string PosProfile)>();
            await using (var oCmd = new NpgsqlCommand(
                "SELECT outlet_id, pos_profile FROM public.outlets WHERE tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                oCmd.Parameters.AddWithValue("tid", tenantId);
                await using var r = await oCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    outlets.Add((r.GetGuid(0), r.IsDBNull(1) ? posProfile : r.GetString(1)));
                }
            }

            await using (var updReq = new NpgsqlCommand(
                "UPDATE public.license_requests SET requested_modules = @mods, updated_at_utc = NOW() WHERE tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                updReq.Parameters.AddWithValue("mods", nextMods);
                updReq.Parameters.AddWithValue("tid", tenantId);
                await updReq.ExecuteNonQueryAsync(ct);
            }

            foreach (var (oid, opp) in outlets)
            {
                await IssueBundleWithinSessionAsync(session, keys, tenantId, oid, packId, opp, nextMods, "{}", 365, 7, ct);
            }

            await session.CommitAsync(ct);
            return Results.Ok(new { tenantId, enabledModules = nextMods, updatedOutlets = outlets.Count });
        }).RequireAuthorization("PlatformAdmin");

        app.MapPost("/api/v1/admin/license-requests/{requestId:guid}/restore", async (
            Guid requestId,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            Guid tenantId;
            bool wasActivated;
            await using (var admConn = await db.OpenAdminCatalogConnectionAsync(ct))
            await using (var q = new NpgsqlCommand("SELECT tenant_id, activated_at_utc IS NOT NULL FROM public.license_requests WHERE request_id = @rid;", admConn))
            {
                q.Parameters.AddWithValue("rid", requestId);
                await using var r = await q.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) return Results.NotFound(new { error = "LICENSE_REQUEST_NOT_FOUND" });
                tenantId = r.GetGuid(0);
                wasActivated = r.GetBoolean(1);
            }

            var restoredState = wasActivated ? LicenseRequestStates.Active : LicenseRequestStates.ApprovedAwaitingActivation;
            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            await using (var updR = new NpgsqlCommand(
                "UPDATE public.license_requests SET status = @st, rejection_reason = NULL, updated_at_utc = NOW() WHERE request_id = @rid;",
                session.Connection, session.Transaction))
            {
                updR.Parameters.AddWithValue("st", restoredState);
                updR.Parameters.AddWithValue("rid", requestId);
                await updR.ExecuteNonQueryAsync(ct);
            }

            await using (var updT = new NpgsqlCommand(
                "UPDATE public.tenants SET license_status = 'ACTIVE', revoked_at_utc = NULL, revocation_reason = NULL WHERE tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                updT.Parameters.AddWithValue("tid", tenantId);
                await updT.ExecuteNonQueryAsync(ct);
            }

            await session.CommitAsync(ct);
            return Results.Ok(new { requestId, tenantId, status = restoredState });
        }).RequireAuthorization("PlatformAdmin");

        app.MapGet("/api/v1/admin/software-releases", async (TenantDbSessionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
            await using var cmd = new NpgsqlCommand(
                @"SELECT artifact_id, platform, display_name, description, version, file_name, download_path, sha256_hex, is_active, updated_at_utc
                  FROM public.software_releases_catalog
                  ORDER BY CASE WHEN artifact_id = 'desktop-native-installer' THEN 0 WHEN platform = 'windows-desktop' THEN 1 ELSE 2 END, artifact_id;",
                conn);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            var list = new List<object>();
            while (await r.ReadAsync(ct))
            {
                list.Add(new
                {
                    artifactId = r.GetString(0),
                    platform = r.GetString(1),
                    displayName = r.GetString(2),
                    description = r.GetString(3),
                    version = r.GetString(4),
                    fileName = r.GetString(5),
                    downloadPath = r.GetString(6),
                    sha256Hex = r.IsDBNull(7) ? null : r.GetString(7),
                    isActive = r.GetBoolean(8),
                    updatedAtUtc = r.GetDateTime(9)
                });
            }
            return Results.Ok(list);
        }).RequireAuthorization("PlatformAdmin");

        app.MapPut("/api/v1/admin/software-releases/{artifactId}", async (
            string artifactId,
            UpdateSoftwareReleaseRequest req,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
            await using var cmd = new NpgsqlCommand(
                @"UPDATE public.software_releases_catalog
                  SET display_name = @dn, description = @desc, version = @ver, file_name = @fn,
                      download_path = @dp, sha256_hex = @sha, is_active = @act, updated_at_utc = NOW()
                  WHERE artifact_id = @aid;",
                conn);
            cmd.Parameters.AddWithValue("dn", req.DisplayName.Trim());
            cmd.Parameters.AddWithValue("desc", req.Description.Trim());
            cmd.Parameters.AddWithValue("ver", req.Version.Trim());
            cmd.Parameters.AddWithValue("fn", req.FileName.Trim());
            cmd.Parameters.AddWithValue("dp", req.DownloadPath.Trim());
            cmd.Parameters.AddWithValue("sha", (object?)req.Sha256Hex?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("act", req.IsActive);
            cmd.Parameters.AddWithValue("aid", artifactId);
            if (await cmd.ExecuteNonQueryAsync(ct) == 0) return Results.NotFound();
            return Results.Ok(new { updated = true, artifactId });
        }).RequireAuthorization("PlatformAdmin");

        // =====================================================================
        // STAGE 7: LOCAL PC MASTER APP ACTIVATION & GO-LIVE
        // =====================================================================
        app.MapPost("/api/v1/license/master-activate", async (
            MasterAppActivateRequest req,
            HttpContext httpCtx,
            TenantDbSessionFactory db,
            ControlPlaneJwtService jwt,
            Ed25519KeyPair keys,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.EmailOrUsername) ||
                string.IsNullOrWhiteSpace(req.Password) ||
                string.IsNullOrWhiteSpace(req.LicenseKey))
            {
                return Results.BadRequest(new { error = "EMAIL_PASSWORD_AND_LICENSE_KEY_REQUIRED" });
            }

            var loginId = req.EmailOrUsername.Trim().ToLowerInvariant();
            var licKeyNorm = req.LicenseKey.Trim().ToUpperInvariant();

            Guid accountId, tenantId, requestId, outletId;
            string hash, salt, brandName, outletName, packId, tenantStatus, reqStatus, posProfile, planType, termsText;
            string[] mods;
            int trialDays;
            bool isActive;
            DateTime? existingExpiresUtc = null;

            await using (var admConn = await db.OpenAdminCatalogConnectionAsync(ct))
            {
                await using (var accCmd = new NpgsqlCommand(
                    @"SELECT a.account_id, a.tenant_id, a.password_hash, a.password_salt, a.is_active,
                             t.brand_name, t.jurisdiction_pack_id, t.license_status
                      FROM public.tenant_owner_accounts a
                      JOIN public.tenants t ON t.tenant_id = a.tenant_id
                      WHERE LOWER(COALESCE(a.email, '')) = @id OR LOWER(a.username) = @id
                      LIMIT 1;",
                    admConn))
                {
                    accCmd.Parameters.AddWithValue("id", loginId);
                    await using var r = await accCmd.ExecuteReaderAsync(ct);
                    if (!await r.ReadAsync(ct)) return Results.Unauthorized();

                    accountId = r.GetGuid(0);
                    tenantId = r.GetGuid(1);
                    hash = r.GetString(2);
                    salt = r.GetString(3);
                    isActive = r.GetBoolean(4);
                    brandName = r.GetString(5);
                    packId = r.GetString(6);
                    tenantStatus = r.GetString(7);
                }

                if (!isActive || !PlatformAdminAuthenticator.VerifyPassword(req.Password, hash, salt))
                {
                    return Results.Unauthorized();
                }

                await using (var reqCmd = new NpgsqlCommand(
                    @"SELECT r.request_id, r.outlet_id, o.display_name, r.status, r.pos_profile, r.requested_modules,
                             r.terminal_counts_json::text, r.plan_type, r.trial_days, r.expires_at_utc
                      FROM public.license_requests r
                      JOIN public.outlets o ON o.outlet_id = r.outlet_id
                      WHERE r.tenant_id = @tid AND UPPER(r.license_key) = @lk
                      LIMIT 1;",
                    admConn))
                {
                    reqCmd.Parameters.AddWithValue("tid", tenantId);
                    reqCmd.Parameters.AddWithValue("lk", licKeyNorm);
                    await using var rr = await reqCmd.ExecuteReaderAsync(ct);
                    if (!await rr.ReadAsync(ct))
                    {
                        return Results.Json(new { error = "INVALID_LICENSE_KEY_FOR_ACCOUNT" }, statusCode: StatusCodes.Status403Forbidden);
                    }

                    requestId = rr.GetGuid(0);
                    outletId = rr.GetGuid(1);
                    outletName = rr.GetString(2);
                    reqStatus = rr.GetString(3);
                    posProfile = rr.GetString(4);
                    mods = rr.GetFieldValue<string[]>(5);
                    termsText = rr.GetString(6);
                    planType = rr.GetString(7);
                    trialDays = rr.GetInt32(8);
                    existingExpiresUtc = rr.IsDBNull(9) ? null : rr.GetDateTime(9);
                }
            }

                if (existingExpiresUtc.HasValue && existingExpiresUtc.Value <= DateTime.UtcNow)
                {
                    return Results.Json(new { error = "LICENSE_SUSPENDED_OR_EXPIRED", status = LicenseRequestStates.Expired }, statusCode: StatusCodes.Status403Forbidden);
                }

                if (tenantStatus == "REVOKED" || reqStatus == LicenseRequestStates.Suspended || reqStatus == LicenseRequestStates.Expired)
                {
                    return Results.Json(new { error = "LICENSE_SUSPENDED_OR_EXPIRED", status = reqStatus }, statusCode: StatusCodes.Status403Forbidden);
                }

                if (reqStatus != LicenseRequestStates.ApprovedAwaitingActivation && reqStatus != LicenseRequestStates.Active)
                {
                    return Results.Json(new { error = "LICENSE_NOT_APPROVED_FOR_ACTIVATION", status = reqStatus }, statusCode: StatusCodes.Status403Forbidden);
                }

                var validDays = planType == "FREE_TRIAL" ? trialDays : 365;
                var anchoredExpiry = existingExpiresUtc.HasValue
                    ? new DateTimeOffset(existingExpiresUtc.Value, TimeSpan.Zero)
                    : DateTimeOffset.UtcNow.AddDays(validDays);
                var deviceName = string.IsNullOrWhiteSpace(req.DeviceName) ? Environment.MachineName : req.DeviceName.Trim();
                var fingerprint = string.IsNullOrWhiteSpace(req.MachineFingerprint) ? $"FP-{Guid.NewGuid():N}"[..16] : req.MachineFingerprint.Trim();

                await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

                await using (var actReq = new NpgsqlCommand(
                    @"UPDATE public.license_requests
                      SET status = 'ACTIVE',
                          activated_at_utc = COALESCE(activated_at_utc, NOW()),
                          expires_at_utc = COALESCE(expires_at_utc, @exp),
                          bound_device_name = @dn,
                          bound_device_fingerprint = @fp,
                          updated_at_utc = NOW()
                      WHERE request_id = @rid;",
                    session.Connection, session.Transaction))
                {
                    actReq.Parameters.AddWithValue("exp", anchoredExpiry.UtcDateTime);
                    actReq.Parameters.AddWithValue("dn", deviceName);
                    actReq.Parameters.AddWithValue("fp", fingerprint);
                    actReq.Parameters.AddWithValue("rid", requestId);
                    await actReq.ExecuteNonQueryAsync(ct);
                }

                await using (var actT = new NpgsqlCommand(
                    "UPDATE public.tenants SET license_status = 'ACTIVE', revoked_at_utc = NULL, revocation_reason = NULL WHERE tenant_id = @tid;",
                    session.Connection, session.Transaction))
                {
                    actT.Parameters.AddWithValue("tid", tenantId);
                    await actT.ExecuteNonQueryAsync(ct);
                }

                await using (var actO = new NpgsqlCommand(
                    "UPDATE public.outlets SET status = 'ACTIVE', pos_profile = @pos WHERE outlet_id = @oid;",
                    session.Connection, session.Transaction))
                {
                    actO.Parameters.AddWithValue("pos", posProfile);
                    actO.Parameters.AddWithValue("oid", outletId);
                    await actO.ExecuteNonQueryAsync(ct);
                }

                await using (var upsertLive = new NpgsqlCommand(
                    @"INSERT INTO public.cloud_outlet_live_status
                      (outlet_id, tenant_id, outlet_name, pos_profile, app_version, license_state, last_heartbeat_utc, last_sync_utc)
                      VALUES (@oid, @tid, @oname, @pos, '2026.2-master', 'ACTIVE', NOW(), NOW())
                      ON CONFLICT (outlet_id) DO UPDATE SET
                        pos_profile = EXCLUDED.pos_profile, license_state = 'ACTIVE', last_heartbeat_utc = NOW(), last_sync_utc = NOW();",
                    session.Connection, session.Transaction))
                {
                    upsertLive.Parameters.AddWithValue("oid", outletId);
                    upsertLive.Parameters.AddWithValue("tid", tenantId);
                    upsertLive.Parameters.AddWithValue("oname", outletName);
                    upsertLive.Parameters.AddWithValue("pos", posProfile);
                    await upsertLive.ExecuteNonQueryAsync(ct);
                }

                var (bundleJson, bundleSig) = await IssueBundleWithinSessionAsync(session, keys, tenantId, outletId, packId, posProfile, mods, termsText, validDays, 7, ct, anchoredExpiry);
            var storeProfile = await StoreProfileConfigEndpoints.ReadOrInitInSessionAsync(session.Connection, session.Transaction, tenantId, outletId, ct);
            await session.CommitAsync(ct);

            var scheme = httpCtx.Request.Headers["X-Forwarded-Proto"].FirstOrDefault() ?? httpCtx.Request.Scheme;
            var cloudOrigin = $"{scheme}://{httpCtx.Request.Host}";
            var syncToken = jwt.IssueOutletScopedToken(tenantId, outletId, packId, TimeSpan.FromDays(365));

            return Results.Ok(new
            {
                activated = true,
                status = LicenseRequestStates.Active,
                accountId,
                tenantId,
                outletId,
                brandName,
                outletName,
                posProfile,
                storeProfileConfig = storeProfile,
                licenseKey = licKeyNorm,
                validUntilUtc = anchoredExpiry,
                enabledModules = mods,
                boundDeviceName = deviceName,
                cloudControlPlaneUrl = cloudOrigin,
                cloudSyncToken = syncToken,
                ed25519PublicKeyB64 = Convert.ToBase64String(keys.PublicKey32),
                signedBundleJson = bundleJson,
                signedBundleSignature = bundleSig
            });
        });
    }

    public static byte[]? ResolveAdminBootstrapSecretBytes(IConfiguration? config = null)
    {
        var filePath = config?["PINNACLE_ADMIN_BOOTSTRAP_SECRET_FILE"]
            ?? Environment.GetEnvironmentVariable("PINNACLE_ADMIN_BOOTSTRAP_SECRET_FILE");
        string? raw = null;
        if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
        {
            raw = File.ReadAllText(filePath).Trim();
        }
        if (string.IsNullOrWhiteSpace(raw))
        {
            raw = config?["PINNACLE_ADMIN_BOOTSTRAP_SECRET"]
                ?? Environment.GetEnvironmentVariable("PINNACLE_ADMIN_BOOTSTRAP_SECRET");
            raw = raw?.Trim();
        }

        // Reject missing or weak secrets (< 24 characters) to enforce high-entropy deployment-time provisioning
        if (string.IsNullOrWhiteSpace(raw) || raw.Length < 24)
        {
            return null;
        }

        return Encoding.UTF8.GetBytes(raw);
    }

    public static bool IsStrongAdminPassword(string? password, out string error)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 12)
        {
            error = "Super Admin password must be at least 12 characters long.";
            return false;
        }

        bool hasUpper = false, hasLower = false, hasDigit = false, hasSymbol = false;
        foreach (var ch in password)
        {
            if (char.IsUpper(ch)) hasUpper = true;
            else if (char.IsLower(ch)) hasLower = true;
            else if (char.IsDigit(ch)) hasDigit = true;
            else if (!char.IsControl(ch)) hasSymbol = true;
        }

        if (!hasUpper || !hasLower || !hasDigit || !hasSymbol)
        {
            error = "Super Admin password must include uppercase, lowercase, numeric, and symbol characters.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static IPAddress? ResolveEffectiveAdminClientIp(HttpContext ctx, IConfiguration? config)
    {
        var peerIp = NetworkBoundaryPolicy.NormalizeIp(ctx.Connection.RemoteIpAddress);
        var trustedProxiesRaw = config?["PINNACLE_TRUSTED_PROXIES"]
            ?? Environment.GetEnvironmentVariable("PINNACLE_TRUSTED_PROXIES");
        return NetworkBoundaryPolicy.ResolveTrustedClientIp(
            peerIp,
            ctx.Request.Headers["X-Real-IP"].FirstOrDefault(),
            ctx.Request.Headers["X-Forwarded-For"].FirstOrDefault(),
            trustedProxiesRaw);
    }

    /// <summary>
    /// Allows password-only admin sign-in strictly when PINNACLE_LOCAL_DISABLE_ADMIN_TOTP=true
    /// and the effective client IP resolves to loopback (127.0.0.1 / ::1).
    /// </summary>
    public static bool IsLocalAdminTotpDisabled(HttpContext ctx, IConfiguration? config = null)
    {
        var raw = config?["PINNACLE_LOCAL_DISABLE_ADMIN_TOTP"]
            ?? Environment.GetEnvironmentVariable("PINNACLE_LOCAL_DISABLE_ADMIN_TOTP");
        if (!string.Equals(raw?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var clientIp = ResolveEffectiveAdminClientIp(ctx, config);
        return clientIp is not null && IPAddress.IsLoopback(clientIp);
    }

    public static bool IsAdminIpAllowed(
        HttpContext ctx,
        string[] dbAllowlist,
        IHostEnvironment? env = null,
        IConfiguration? config = null)
    {
        var envIps = config?["PINNACLE_ADMIN_ALLOWED_IPS"]
            ?? Environment.GetEnvironmentVariable("PINNACLE_ADMIN_ALLOWED_IPS");
        var effectiveList = !string.IsNullOrWhiteSpace(envIps)
            ? NetworkBoundaryPolicy.ParseList(envIps)
            : dbAllowlist;

        var isProduction = env?.IsProduction() ?? false;
        var peerIp = NetworkBoundaryPolicy.NormalizeIp(ctx.Connection.RemoteIpAddress);

        if (effectiveList.Length == 0)
        {
            if (isProduction)
            {
                return false;
            }

            return peerIp is null || IPAddress.IsLoopback(peerIp);
        }

        var clientIp = ResolveEffectiveAdminClientIp(ctx, config);
        if (clientIp is null)
        {
            return false;
        }

        return NetworkBoundaryPolicy.IsIpInAllowlist(clientIp, effectiveList);
    }

    private static async Task<(string Mode, bool AutoPaid, bool AutoTrial, int TrialDays)> ReadApprovalSettingsAsync(TenantDbSessionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT approval_mode, auto_approve_paid, auto_approve_trial, default_trial_days FROM control_admin.platform_settings WHERE settings_id = 1;",
            conn);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return ("MANUAL", true, true, 14);
        return (r.GetString(0), r.GetBoolean(1), r.GetBoolean(2), r.GetInt32(3));
    }

    internal static async Task<(string Json, string Signature)> IssueBundleWithinSessionAsync(
        TenantDbSession session,
        Ed25519KeyPair keys,
        Guid tenantId,
        Guid outletId,
        string packId,
        string posProfile,
        IReadOnlyList<string> enabledModules,
        string terminalCountsJson,
        int validDays,
        int graceDays,
        CancellationToken ct,
        DateTimeOffset? exactValidUntilUtc = null)
    {
        var limits = new Dictionary<StaffRole, int>();
        try
        {
            using var doc = JsonDocument.Parse(terminalCountsJson);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (Enum.TryParse<StaffRole>(prop.Name, true, out var role) && prop.Value.TryGetInt32(out var val))
                {
                    limits[role] = val;
                }
            }
        }
        catch { /* Fallback defaults below */ }

        if (limits.Count == 0)
        {
            limits[StaffRole.Owner] = 2;
            limits[StaffRole.Manager] = 4;
            limits[StaffRole.Cashier] = 4;
            limits[StaffRole.Captain] = 8;
            limits[StaffRole.KitchenStaff] = 4;
            limits[StaffRole.Employee] = 30;
        }

        var now = DateTimeOffset.UtcNow;
        var effectiveValidUntil = exactValidUntilUtc ?? now.AddDays(validDays);
        var bundleId = Guid.NewGuid();
        var payload = new EntitlementPayload(
            bundleId,
            tenantId,
            outletId,
            packId,
            enabledModules,
            limits,
            now,
            effectiveValidUntil,
            effectiveValidUntil.AddDays(graceDays),
            "ed25519-control-k1",
            posProfile,
            7);

        var signed = Ed25519LicenseAuthority.SignBundle(payload, keys.PrivateKey32);
        var sig = signed.SignatureBase64;
        var json = Encoding.UTF8.GetString(payload.ToCanonicalUtf8Bytes());

        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO public.entitlement_bundles
              (bundle_id, tenant_id, outlet_id, payload_json, ed25519_signature, issued_at_utc, valid_until_utc, pos_profile, offline_max_days)
              VALUES (@bid, @tid, @oid, @json::jsonb, @sig, @issued, @valid, @pos, 7);",
            session.Connection, session.Transaction);
        cmd.Parameters.AddWithValue("bid", bundleId);
        cmd.Parameters.AddWithValue("tid", tenantId);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("json", json);
        cmd.Parameters.AddWithValue("sig", sig);
        cmd.Parameters.AddWithValue("issued", now.UtcDateTime);
        cmd.Parameters.AddWithValue("valid", effectiveValidUntil.UtcDateTime);
        cmd.Parameters.AddWithValue("pos", posProfile);
        await cmd.ExecuteNonQueryAsync(ct);

        return (json, sig);
    }

    private static string? ResolveArtifactDiskPath(string platform, string fileName)
    {
        var safeFile = Path.GetFileName(fileName);
        var candidates = new List<string>();
        var customArtifactsRoot = Environment.GetEnvironmentVariable("PINNACLE_ARTIFACTS_DIR");
        if (!string.IsNullOrWhiteSpace(customArtifactsRoot))
        {
            candidates.Add(Path.Combine(customArtifactsRoot, platform == "android-apk" ? "apks" : "downloads", safeFile));
        }

        candidates.Add(Path.Combine("/app/artifacts", platform == "android-apk" ? "apks" : "downloads", safeFile));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "artifacts", platform == "android-apk" ? "apks" : "downloads", safeFile));

        // Standalone Windows host layout fallback
        var baseDir = AppContext.BaseDirectory;
        var parent2 = Directory.GetParent(baseDir)?.Parent?.FullName;
        if (!string.IsNullOrWhiteSpace(parent2))
        {
            candidates.Add(Path.Combine(parent2, platform == "android-apk" ? "android-apks\\release-signed" : "downloads", safeFile));
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            candidates.Add(Path.Combine(localAppData, "PINNACLE", "Live", "artifacts", platform == "android-apk" ? "apks" : "downloads", safeFile));
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    internal static string ResolveCurrencyForJurisdiction(string? packId) =>
        (packId ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "IN-GST-DPDP" => "INR",
            _ => "USD"
        };

    internal static long GetMonthlyPriceMajor(string? posProfile, string currency) =>
        currency.ToUpperInvariant() == "INR"
            ? posProfile switch
            {
                "QUICK_SERVICE_COUNTER" => 1999,
                "CAFE_BAKERY_SCALE" => 2499,
                "FULL_DINE_IN_TABLE" => 3499,
                "CLOUD_KITCHEN_AGGREGATOR" => 3999,
                "ENTERPRISE_FRANCHISE" => 7999,
                _ => 2999
            }
            : posProfile switch
            {
                "QUICK_SERVICE_COUNTER" => 29,
                "CAFE_BAKERY_SCALE" => 39,
                "FULL_DINE_IN_TABLE" => 59,
                "CLOUD_KITCHEN_AGGREGATOR" => 69,
                "ENTERPRISE_FRANCHISE" => 149,
                _ => 49
            };

    internal static long ComputeAuthoritativePlanAmountMinor(
        string? posProfile,
        string? billingCycle,
        string currency,
        int outletCount)
    {
        var monthlyMajor = GetMonthlyPriceMajor(posProfile, currency);
        var outlets = Math.Max(1, outletCount);
        var isAnnual = string.Equals(billingCycle?.Trim(), "ANNUAL", StringComparison.OrdinalIgnoreCase);
        return isAnnual
            ? monthlyMajor * 12L * 80L * outlets
            : monthlyMajor * 100L * outlets;
    }

    internal static string GenerateLicenseKey()
    {
        var hex = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToUpperInvariant();
        return $"PINNACLE-{hex[..4]}-{hex[4..8]}-{hex[8..12]}-{hex[12..16]}";
    }

    private static Dictionary<string, object?> MapLicenseRequestCore(NpgsqlDataReader r) => new()
    {
        ["requestId"] = r.GetGuid(0),
        ["tenantId"] = r.GetGuid(1),
        ["outletId"] = r.GetGuid(2),
        ["posProfile"] = r.GetString(3),
        ["requestedModules"] = r.GetFieldValue<string[]>(4),
        ["terminalCounts"] = JsonSerializer.Deserialize<Dictionary<string, int>>(r.GetString(5)),
        ["requirementsNotes"] = r.IsDBNull(6) ? null : r.GetString(6),
        ["planType"] = r.GetString(7),
        ["billingCycle"] = r.GetString(8),
        ["paymentGateway"] = r.IsDBNull(9) ? null : r.GetString(9),
        ["paymentReference"] = r.IsDBNull(10) ? null : r.GetString(10),
        ["paymentAmountMinor"] = r.GetInt64(11),
        ["paymentStatus"] = r.GetString(12),
        ["refundStatus"] = r.GetString(13),
        ["status"] = r.GetString(14),
        ["licenseKey"] = r.IsDBNull(15) ? null : r.GetString(15),
        ["rejectionReason"] = r.IsDBNull(16) ? null : r.GetString(16),
        ["reviewNotes"] = r.IsDBNull(17) ? null : r.GetString(17),
        ["trialDays"] = r.GetInt32(18),
        ["approvedAtUtc"] = r.IsDBNull(19) ? null : r.GetDateTime(19),
        ["activatedAtUtc"] = r.IsDBNull(20) ? null : r.GetDateTime(20),
        ["expiresAtUtc"] = r.IsDBNull(21) ? null : r.GetDateTime(21),
        ["boundDeviceName"] = r.IsDBNull(22) ? null : r.GetString(22),
        ["createdAtUtc"] = r.GetDateTime(23),
        ["updatedAtUtc"] = r.GetDateTime(24),
        ["brandName"] = r.GetString(25),
        ["jurisdictionPackId"] = r.GetString(26),
        ["outletName"] = r.GetString(27)
    };

    private static object MapLicenseRequestRow(NpgsqlDataReader r) => MapLicenseRequestCore(r);

    private static object MapAdminLicenseRequestRow(NpgsqlDataReader r)
    {
        var row = MapLicenseRequestCore(r);
        row["ownerFullName"] = r.GetString(28);
        row["ownerEmail"] = r.GetString(29);
        row["ownerPhone"] = r.GetString(30);
        return row;
    }
}
