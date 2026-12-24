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

using System.Diagnostics;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using Pinnacle.ControlPlane.Auth;
using Pinnacle.ControlPlane.Data;
using Pinnacle.Security.Licensing;

namespace Pinnacle.ControlPlane.Endpoints;

public sealed record CreateBillingOrderRequest(Guid RequestId, string? BillingCycle, string? PaymentGateway);
public sealed record UpdateTenantProfileRequest(string? BrandName, string? LegalName, string? StateOrRegion);
public sealed record CreateBranchOutletRequest(string? OutletCode, string? OutletName, string? PosProfile);
public sealed record RotateClientPasswordRequest(string? CurrentPassword, string? NewPassword);
public sealed record CreateSupportTicketRequest(Guid OutletId, string? Severity, string? Subject);
public sealed record ExtendTenantTrialRequest(int AdditionalDays, string? Reason);
public sealed record RevokeDeviceRequest(string? Reason);
public sealed record UpdateSupportTicketRequest(string? Status);

public static class PortalAndOpsExtensionEndpoints
{
    private static readonly string[] SupportedGateways = ["RAZORPAY", "STRIPE"];

    public static void MapPortalAndOpsExtensionRoutes(this WebApplication app)
    {
        // ==================== CUSTOMER VERIFIED BILLING ====================

        app.MapPost("/api/v1/client/billing/create-order", async (
            CreateBillingOrderRequest req,
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            IConfiguration config,
            CancellationToken ct) =>
        {
            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            var cycle = string.Equals(req.BillingCycle?.Trim(), "ANNUAL", StringComparison.OrdinalIgnoreCase)
                ? "ANNUAL"
                : "MONTHLY";
            var gateway = (req.PaymentGateway ?? "RAZORPAY").Trim().ToUpperInvariant();
            if (!SupportedGateways.Contains(gateway, StringComparer.Ordinal))
            {
                return Results.BadRequest(new { error = "UNSUPPORTED_PAYMENT_GATEWAY" });
            }

            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            string posProfile;
            int outletCount;
            string packId;
            await using (var q = new NpgsqlCommand(
                @"SELECT r.pos_profile,
                         GREATEST(1, (SELECT COUNT(*)::int FROM public.outlets o2 WHERE o2.tenant_id = r.tenant_id)),
                         t.jurisdiction_pack_id
                  FROM public.license_requests r
                  JOIN public.tenants t ON t.tenant_id = r.tenant_id
                  WHERE r.request_id = @rid AND r.tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                q.Parameters.AddWithValue("rid", req.RequestId);
                q.Parameters.AddWithValue("tid", tenantId);
                await using var r = await q.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                {
                    return Results.NotFound(new { error = "LICENSE_REQUEST_NOT_FOUND" });
                }

                posProfile = r.GetString(0);
                outletCount = Math.Max(1, r.GetInt32(1));
                packId = r.GetString(2);
            }

            var currency = SaasPlatformFlowEndpoints.ResolveCurrencyForJurisdiction(packId);
            var amountMinor = SaasPlatformFlowEndpoints.ComputeAuthoritativePlanAmountMinor(
                posProfile, cycle, currency, outletCount);

            var orderId = Guid.NewGuid();
            var orderRef = $"ORD-{gateway[..3]}-{Guid.NewGuid().ToString("N")[..12].ToUpperInvariant()}";
            var invoiceNo = $"INV-{DateTime.UtcNow:yyyyMM}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

            await using (var ins = new NpgsqlCommand(
                @"INSERT INTO public.payment_orders
                  (order_id, tenant_id, request_id, invoice_number, plan_type, billing_cycle, gateway, gateway_order_ref, amount_minor, currency_code, status)
                  VALUES (@oid, @tid, @rid, @inv, 'PAID_PREMIUM', @bc, @gw, @gref, @amt, @cur, 'CREATED');",
                session.Connection, session.Transaction))
            {
                ins.Parameters.AddWithValue("oid", orderId);
                ins.Parameters.AddWithValue("tid", tenantId);
                ins.Parameters.AddWithValue("rid", req.RequestId);
                ins.Parameters.AddWithValue("inv", invoiceNo);
                ins.Parameters.AddWithValue("bc", cycle);
                ins.Parameters.AddWithValue("gw", gateway);
                ins.Parameters.AddWithValue("gref", orderRef);
                ins.Parameters.AddWithValue("amt", amountMinor);
                ins.Parameters.AddWithValue("cur", currency);
                await ins.ExecuteNonQueryAsync(ct);
            }

            await session.CommitAsync(ct);

            var gatewayConfigured = IsGatewayWebhookSecretConfigured(config, gateway);
            var message = gatewayConfigured
                ? $"Order {orderRef} created. Awaiting verified {gateway} webhook settlement before license issuance."
                : $"Order {orderRef} staged safely. Live commercial {gateway} webhook secret is not configured on Control Plane; PAID activation remains blocked until verified.";

            return Results.Ok(new
            {
                orderId,
                requestId = req.RequestId,
                gateway,
                gatewayOrderRef = orderRef,
                expectedAmountMinor = amountMinor,
                currencyCode = currency,
                billingCycle = cycle,
                status = "CREATED",
                verificationRequired = true,
                gatewayConfigured,
                message,
                createdAtUtc = DateTimeOffset.UtcNow
            });
        }).RequireAuthorization("TenantOwner");

        app.MapGet("/api/v1/client/billing/history", async (
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);
            var items = new List<object>();

            await using var cmd = new NpgsqlCommand(
                @"SELECT order_id, invoice_number, plan_type, billing_cycle, gateway, gateway_order_ref,
                         amount_minor, currency_code, status, webhook_verified_at_utc, created_at_utc
                  FROM public.payment_orders
                  WHERE tenant_id = @tid
                  ORDER BY created_at_utc DESC;",
                session.Connection, session.Transaction);
            cmd.Parameters.AddWithValue("tid", tenantId);

            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                items.Add(new
                {
                    orderId = r.GetGuid(0),
                    invoiceNumber = r.GetString(1),
                    planType = r.GetString(2),
                    billingCycle = r.GetString(3),
                    gateway = r.GetString(4),
                    gatewayOrderRef = r.GetString(5),
                    amountMinor = r.GetInt64(6),
                    currencyCode = r.GetString(7),
                    status = r.GetString(8),
                    webhookVerifiedAtUtc = r.IsDBNull(9) ? (DateTime?)null : r.GetDateTime(9),
                    createdAtUtc = r.GetDateTime(10)
                });
            }

            return Results.Ok(new { items });
        }).RequireAuthorization("TenantOwner");

        // Fail-closed HMAC-verified payment gateway webhook with idempotency & out-of-order state guards
        app.MapPost("/api/v1/webhooks/payments/{provider}", async (
            string provider,
            HttpContext httpCtx,
            TenantDbSessionFactory db,
            Ed25519KeyPair keys,
            IConfiguration config,
            CancellationToken ct) =>
        {
            var gw = provider.Trim().ToUpperInvariant();
            if (!SupportedGateways.Contains(gw, StringComparer.Ordinal))
            {
                return Results.NotFound(new { error = "UNSUPPORTED_WEBHOOK_PROVIDER" });
            }

            var secret = ResolveGatewayWebhookSecret(config, gw);
            if (string.IsNullOrWhiteSpace(secret))
            {
                return Results.Json(
                    new { error = "PAYMENT_GATEWAY_NOT_CONFIGURED", provider = gw },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            using var reader = new StreamReader(httpCtx.Request.Body, Encoding.UTF8);
            var rawBody = await reader.ReadToEndAsync(ct);
            if (string.IsNullOrWhiteSpace(rawBody))
            {
                return Results.BadRequest(new { error = "EMPTY_WEBHOOK_PAYLOAD" });
            }

            if (!VerifyWebhookSignature(httpCtx.Request.Headers, gw, rawBody, secret))
            {
                return Results.Json(
                    new { error = "INVALID_WEBHOOK_SIGNATURE" },
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            string eventId;
            string eventType;
            string orderRef;
            long? reportedAmountMinor = null;
            string? reportedCurrency = null;

            try
            {
                using var doc = JsonDocument.Parse(rawBody);
                var root = doc.RootElement;
                eventId = ReadJsonString(root, "eventId", "id", "event_id")
                    ?? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawBody))).ToLowerInvariant();
                eventType = (ReadJsonString(root, "eventType", "event", "type") ?? "payment.captured").ToLowerInvariant();
                orderRef = ReadJsonString(root, "gatewayOrderRef", "order_id", "orderRef")
                    ?? ReadNestedGatewayOrderRef(root)
                    ?? string.Empty;

                if (root.TryGetProperty("amountMinor", out var amtEl) && amtEl.TryGetInt64(out var parsedAmt))
                {
                    reportedAmountMinor = parsedAmt;
                }
                if (root.TryGetProperty("currencyCode", out var curEl) && curEl.ValueKind == JsonValueKind.String)
                {
                    reportedCurrency = curEl.GetString();
                }
            }
            catch
            {
                return Results.BadRequest(new { error = "MALFORMED_WEBHOOK_JSON" });
            }

            if (string.IsNullOrWhiteSpace(orderRef))
            {
                return Results.BadRequest(new { error = "MISSING_ORDER_REFERENCE" });
            }

            var payloadSha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawBody))).ToLowerInvariant();

            await using var admConn = await db.OpenAdminCatalogConnectionAsync(ct);
            await using var tx = await admConn.BeginTransactionAsync(ct);

            await using (var dupCmd = new NpgsqlCommand(
                @"INSERT INTO control_admin.payment_webhook_events
                  (event_pk, provider, event_id, gateway_order_ref, event_type, signature_verified, payload_sha256)
                  VALUES (@epk, @prov, @eid, @ref, @et, TRUE, @sha)
                  ON CONFLICT (provider, event_id) DO NOTHING
                  RETURNING event_pk;",
                admConn, tx))
            {
                dupCmd.Parameters.AddWithValue("epk", Guid.NewGuid());
                dupCmd.Parameters.AddWithValue("prov", gw);
                dupCmd.Parameters.AddWithValue("eid", eventId);
                dupCmd.Parameters.AddWithValue("ref", orderRef);
                dupCmd.Parameters.AddWithValue("et", eventType);
                dupCmd.Parameters.AddWithValue("sha", payloadSha);

                if (await dupCmd.ExecuteScalarAsync(ct) is null)
                {
                    await tx.RollbackAsync(ct);
                    return Results.Ok(new { processed = false, duplicateIgnored = true, eventId });
                }
            }

            Guid orderId;
            Guid tenantId;
            Guid requestId;
            string currentStatus;
            long expectedAmountMinor;
            string expectedCurrency;
            string billingCycle;

            await using (var ordCmd = new NpgsqlCommand(
                @"SELECT order_id, tenant_id, request_id, status, amount_minor, currency_code, billing_cycle
                  FROM public.payment_orders
                  WHERE gateway_order_ref = @ref AND gateway = @gw
                  FOR UPDATE;",
                admConn, tx))
            {
                ordCmd.Parameters.AddWithValue("ref", orderRef);
                ordCmd.Parameters.AddWithValue("gw", gw);
                await using var r = await ordCmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                {
                    await tx.RollbackAsync(ct);
                    return Results.NotFound(new { error = "PAYMENT_ORDER_NOT_FOUND" });
                }

                orderId = r.GetGuid(0);
                tenantId = r.GetGuid(1);
                requestId = r.GetGuid(2);
                currentStatus = r.GetString(3);
                expectedAmountMinor = r.GetInt64(4);
                expectedCurrency = r.GetString(5);
                billingCycle = r.GetString(6);
            }

            var isFailure = eventType.Contains("fail", StringComparison.Ordinal) || eventType.Contains("cancel", StringComparison.Ordinal);
            var isPaidEvent = eventType is "payment.captured" or "order.paid" or "checkout.session.completed" or "payment_intent.succeeded";

            if (reportedAmountMinor.HasValue && reportedAmountMinor.Value != expectedAmountMinor)
            {
                await tx.RollbackAsync(ct);
                return Results.BadRequest(new { error = "WEBHOOK_AMOUNT_MISMATCH" });
            }
            if (!string.IsNullOrWhiteSpace(reportedCurrency) &&
                !string.Equals(reportedCurrency, expectedCurrency, StringComparison.OrdinalIgnoreCase))
            {
                await tx.RollbackAsync(ct);
                return Results.BadRequest(new { error = "WEBHOOK_CURRENCY_MISMATCH" });
            }

            // Monotonic transition guard handles out-of-order failure after capture safely
            if (currentStatus == "PAID")
            {
                await tx.CommitAsync(ct);
                return Results.Ok(new { processed = true, orderId, status = "PAID", outOfOrderIgnored = true });
            }

            if (isFailure && !isPaidEvent)
            {
                await using var failCmd = new NpgsqlCommand(
                    "UPDATE public.payment_orders SET status = 'FAILED' WHERE order_id = @oid;",
                    admConn, tx);
                failCmd.Parameters.AddWithValue("oid", orderId);
                await failCmd.ExecuteNonQueryAsync(ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new { processed = true, orderId, status = "FAILED" });
            }

            if (!isPaidEvent)
            {
                await tx.CommitAsync(ct);
                return Results.Ok(new { processed = false, ignoredEventType = eventType, orderId, status = currentStatus });
            }

            await using (var markOrder = new NpgsqlCommand(
                "UPDATE public.payment_orders SET status = 'PAID', webhook_verified_at_utc = NOW() WHERE order_id = @oid;",
                admConn, tx))
            {
                markOrder.Parameters.AddWithValue("oid", orderId);
                await markOrder.ExecuteNonQueryAsync(ct);
            }

            var autoApprovePaid = false;
            await using (var cfgCmd = new NpgsqlCommand(
                "SELECT approval_mode, auto_approve_paid FROM control_admin.platform_settings WHERE settings_id = 1;",
                admConn, tx))
            {
                await using var cr = await cfgCmd.ExecuteReaderAsync(ct);
                if (await cr.ReadAsync(ct))
                {
                    autoApprovePaid = string.Equals(cr.GetString(0), "AUTO", StringComparison.OrdinalIgnoreCase) && cr.GetBoolean(1);
                }
            }

            var validDays = billingCycle == "ANNUAL" ? 365 : 30;
            var newExpiry = DateTimeOffset.UtcNow.AddDays(validDays);

            await using (var updReq = new NpgsqlCommand(
                @"UPDATE public.license_requests
                  SET plan_type = 'PAID_PREMIUM',
                      billing_cycle = @bc,
                      payment_gateway = @gw,
                      payment_reference = @ref,
                      payment_amount_minor = @amt,
                      payment_status = 'PAID',
                      status = CASE WHEN @auto THEN 'APPROVED_AWAITING_ACTIVATION' ELSE 'PENDING_APPROVAL' END,
                      license_key = CASE WHEN @auto THEN COALESCE(license_key, @lk) ELSE license_key END,
                      approved_at_utc = CASE WHEN @auto THEN COALESCE(approved_at_utc, NOW()) ELSE approved_at_utc END,
                      expires_at_utc = CASE WHEN @auto THEN COALESCE(expires_at_utc, @exp) ELSE expires_at_utc END,
                      updated_at_utc = NOW()
                  WHERE request_id = @rid;",
                admConn, tx))
            {
                updReq.Parameters.AddWithValue("bc", billingCycle);
                updReq.Parameters.AddWithValue("gw", gw);
                updReq.Parameters.AddWithValue("ref", orderRef);
                updReq.Parameters.AddWithValue("amt", expectedAmountMinor);
                updReq.Parameters.AddWithValue("auto", autoApprovePaid);
                updReq.Parameters.AddWithValue("lk", SaasPlatformFlowEndpoints.GenerateLicenseKey());
                updReq.Parameters.AddWithValue("exp", newExpiry.UtcDateTime);
                updReq.Parameters.AddWithValue("rid", requestId);
                await updReq.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);

            if (autoApprovePaid)
            {
                await using var tenSession = await db.OpenTenantSessionAsync(tenantId, ct);
                Guid outletId = Guid.Empty;
                string posProfile = "FULL_DINE_IN_TABLE";
                string[] mods = ["pos_core"];
                string termsJson = "{}";
                string packId = "IN-GST-DPDP";

                await using (var infoCmd = new NpgsqlCommand(
                    @"SELECT r.outlet_id, r.pos_profile, r.requested_modules, r.terminal_counts_json::text, t.jurisdiction_pack_id
                      FROM public.license_requests r
                      JOIN public.tenants t ON t.tenant_id = r.tenant_id
                      WHERE r.request_id = @rid;",
                    tenSession.Connection, tenSession.Transaction))
                {
                    infoCmd.Parameters.AddWithValue("rid", requestId);
                    await using var ir = await infoCmd.ExecuteReaderAsync(ct);
                    if (await ir.ReadAsync(ct))
                    {
                        outletId = ir.GetGuid(0);
                        posProfile = ir.GetString(1);
                        mods = ir.GetFieldValue<string[]>(2);
                        termsJson = ir.GetString(3);
                        packId = ir.GetString(4);
                    }
                }

                if (outletId != Guid.Empty)
                {
                    await SaasPlatformFlowEndpoints.IssueBundleWithinSessionAsync(
                        tenSession, keys, tenantId, outletId, packId, posProfile, mods, termsJson, validDays, 7, ct, newExpiry);
                }
                await tenSession.CommitAsync(ct);
            }

            return Results.Ok(new { processed = true, orderId, requestId, status = "PAID", autoApproved = autoApprovePaid });
        }).AllowAnonymous();

        // ==================== CUSTOMER SELF-SERVICE PORTAL EXTENSIONS ====================

        app.MapPut("/api/v1/tenants/me/profile", async (
            UpdateTenantProfileRequest req,
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.BrandName))
            {
                return Results.BadRequest(new { error = "BRAND_NAME_REQUIRED" });
            }

            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            await using var cmd = new NpgsqlCommand(
                @"UPDATE public.tenants
                  SET brand_name = @brand,
                      legal_name = @legal,
                      state_or_region = COALESCE(@region, state_or_region)
                  WHERE tenant_id = @tid;",
                session.Connection, session.Transaction);
            cmd.Parameters.AddWithValue("brand", req.BrandName.Trim());
            cmd.Parameters.AddWithValue("legal", string.IsNullOrWhiteSpace(req.LegalName) ? req.BrandName.Trim() : req.LegalName.Trim());
            cmd.Parameters.AddWithValue("region", string.IsNullOrWhiteSpace(req.StateOrRegion) ? DBNull.Value : req.StateOrRegion.Trim());
            cmd.Parameters.AddWithValue("tid", tenantId);
            await cmd.ExecuteNonQueryAsync(ct);

            await session.CommitAsync(ct);
            return Results.Ok(new
            {
                tenantId,
                brandName = req.BrandName.Trim(),
                legalName = string.IsNullOrWhiteSpace(req.LegalName) ? req.BrandName.Trim() : req.LegalName.Trim(),
                updatedAtUtc = DateTimeOffset.UtcNow
            });
        }).RequireAuthorization("TenantOwner");

        app.MapGet("/api/v1/tenants/me/outlets/{outletId:guid}/payment-providers", async (
            Guid outletId,
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            var (isOutletRestricted, scopedOutletId) = TenantDbSessionFactory.GetAuthenticatedOutletScope(user);
            if (isOutletRestricted && scopedOutletId != outletId)
            {
                return Results.Json(new { error = "CROSS_OUTLET_FORBIDDEN" }, statusCode: StatusCodes.Status403Forbidden);
            }

            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);
            var list = new List<object>();

            await using var cmd = new NpgsqlCommand(
                @"SELECT provider_id, payment_mode, merchant_ref_masked, is_enabled, updated_at_utc
                  FROM public.outlet_payment_configs
                  WHERE outlet_id = @oid AND tenant_id = @tid
                  ORDER BY provider_id;",
                session.Connection, session.Transaction);
            cmd.Parameters.AddWithValue("oid", outletId);
            cmd.Parameters.AddWithValue("tid", tenantId);

            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new
                {
                    providerId = r.GetString(0),
                    paymentMode = r.GetString(1),
                    merchantRefMasked = r.GetString(2),
                    isEnabled = r.GetBoolean(3),
                    updatedAtUtc = r.GetDateTime(4)
                });
            }

            return Results.Ok(list);
        }).RequireAuthorization("TenantOwner");

        app.MapPost("/api/v1/tenants/me/outlets", async (
            CreateBranchOutletRequest req,
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.OutletCode) || string.IsNullOrWhiteSpace(req.OutletName))
            {
                return Results.BadRequest(new { error = "OUTLET_CODE_AND_NAME_REQUIRED" });
            }

            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            var code = req.OutletCode.Trim().ToUpperInvariant();
            var name = req.OutletName.Trim();

            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            string countryCode;
            string stateOrRegion;
            string packId;
            await using (var tCmd = new NpgsqlCommand(
                "SELECT country_code, state_or_region, jurisdiction_pack_id FROM public.tenants WHERE tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                tCmd.Parameters.AddWithValue("tid", tenantId);
                await using var tr = await tCmd.ExecuteReaderAsync(ct);
                if (!await tr.ReadAsync(ct)) return Results.NotFound(new { error = "TENANT_NOT_FOUND" });
                countryCode = tr.GetString(0);
                stateOrRegion = tr.GetString(1);
                packId = tr.GetString(2);
            }

            var outletId = Guid.NewGuid();
            var posProfile = string.IsNullOrWhiteSpace(req.PosProfile) ? "FULL_DINE_IN_TABLE" : req.PosProfile.Trim().ToUpperInvariant();

            try
            {
                await using var ins = new NpgsqlCommand(
                    @"INSERT INTO public.outlets
                      (outlet_id, tenant_id, outlet_code, display_name, country_code, state_or_region, jurisdiction_pack_id, pos_profile, status)
                      VALUES (@oid, @tid, @code, @name, @cc, @sr, @pack, @pos, 'ACTIVE');",
                    session.Connection, session.Transaction);
                ins.Parameters.AddWithValue("oid", outletId);
                ins.Parameters.AddWithValue("tid", tenantId);
                ins.Parameters.AddWithValue("code", code);
                ins.Parameters.AddWithValue("name", name);
                ins.Parameters.AddWithValue("cc", countryCode);
                ins.Parameters.AddWithValue("sr", stateOrRegion);
                ins.Parameters.AddWithValue("pack", packId);
                ins.Parameters.AddWithValue("pos", posProfile);
                await ins.ExecuteNonQueryAsync(ct);
                await session.CommitAsync(ct);
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                return Results.Conflict(new { error = "DUPLICATE_OUTLET_CODE" });
            }

            return Results.Created($"/api/v1/tenants/me/outlets/{outletId:D}", new
            {
                outletId,
                outletCode = code,
                outletName = name,
                posProfile,
                status = "ACTIVE"
            });
        }).RequireAuthorization("TenantOwner");

        app.MapGet("/api/v1/tenants/me/devices", async (
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);
            var devices = new List<object>();

            await using var cmd = new NpgsqlCommand(
                @"SELECT d.device_id, d.outlet_id, o.display_name, d.staff_role, d.cert_thumbprint_sha256,
                         d.is_revoked, d.issued_at_utc, d.revoked_at_utc
                  FROM public.device_certificates_meta d
                  JOIN public.outlets o ON o.outlet_id = d.outlet_id
                  WHERE d.tenant_id = @tid
                  ORDER BY d.issued_at_utc DESC;",
                session.Connection, session.Transaction);
            cmd.Parameters.AddWithValue("tid", tenantId);

            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var revoked = r.GetBoolean(5);
                devices.Add(new
                {
                    deviceId = r.GetGuid(0),
                    outletId = r.GetGuid(1),
                    outletName = r.GetString(2),
                    deviceRole = r.GetString(3),
                    certFingerprint = r.GetString(4),
                    trustStatus = revoked ? "REVOKED" : "TRUSTED",
                    issuedAtUtc = r.GetDateTime(6),
                    revokedAtUtc = r.IsDBNull(7) ? (DateTime?)null : r.GetDateTime(7)
                });
            }

            return Results.Ok(devices);
        }).RequireAuthorization("TenantOwner");

        app.MapPut("/api/v1/client/account/password", async (
            RotateClientPasswordRequest req,
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.CurrentPassword) || string.IsNullOrWhiteSpace(req.NewPassword) || req.NewPassword.Length < 8)
            {
                return Results.BadRequest(new { error = "PASSWORD_POLICY_FAILED", minLength = 8 });
            }

            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            Guid? matchedAccountId = null;
            await using (var q = new NpgsqlCommand(
                @"SELECT account_id, password_hash, password_salt, is_active
                  FROM public.tenant_owner_accounts
                  WHERE tenant_id = @tid AND is_active = TRUE;",
                session.Connection, session.Transaction))
            {
                q.Parameters.AddWithValue("tid", tenantId);
                await using var r = await q.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    if (PlatformAdminAuthenticator.VerifyPassword(req.CurrentPassword, r.GetString(1), r.GetString(2)))
                    {
                        matchedAccountId = r.GetGuid(0);
                        break;
                    }
                }
            }

            if (matchedAccountId is null)
            {
                return Results.Json(new { error = "INVALID_CURRENT_PASSWORD" }, statusCode: StatusCodes.Status401Unauthorized);
            }

            var (newHash, newSalt) = PlatformAdminAuthenticator.HashPassword(req.NewPassword);
            await using (var upd = new NpgsqlCommand(
                "UPDATE public.tenant_owner_accounts SET password_hash = @h, password_salt = @s WHERE account_id = @aid;",
                session.Connection, session.Transaction))
            {
                upd.Parameters.AddWithValue("h", newHash);
                upd.Parameters.AddWithValue("s", newSalt);
                upd.Parameters.AddWithValue("aid", matchedAccountId.Value);
                await upd.ExecuteNonQueryAsync(ct);
            }

            await session.CommitAsync(ct);
            return Results.Ok(new { updated = true, updatedAtUtc = DateTimeOffset.UtcNow });
        }).RequireAuthorization("TenantOwner");

        app.MapGet("/api/v1/client/support-tickets", async (
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);
            var list = new List<object>();

            await using var cmd = new NpgsqlCommand(
                @"SELECT t.ticket_id, t.outlet_id, o.display_name, t.severity, t.subject, t.status, t.created_at_utc
                  FROM public.support_ticket_headers t
                  JOIN public.outlets o ON o.outlet_id = t.outlet_id
                  WHERE t.tenant_id = @tid
                  ORDER BY t.created_at_utc DESC;",
                session.Connection, session.Transaction);
            cmd.Parameters.AddWithValue("tid", tenantId);

            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new
                {
                    ticketId = r.GetGuid(0),
                    outletId = r.GetGuid(1),
                    outletName = r.GetString(2),
                    severity = r.GetString(3),
                    subject = r.GetString(4),
                    status = r.GetString(5),
                    createdAtUtc = r.GetDateTime(6)
                });
            }

            return Results.Ok(list);
        }).RequireAuthorization("TenantOwner");

        app.MapPost("/api/v1/client/support-tickets", async (
            CreateSupportTicketRequest req,
            ClaimsPrincipal user,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            if (req.OutletId == Guid.Empty || string.IsNullOrWhiteSpace(req.Subject))
            {
                return Results.BadRequest(new { error = "OUTLET_AND_SUBJECT_REQUIRED" });
            }

            var tenantId = TenantDbSessionFactory.GetAuthenticatedTenantId(user);
            var sev = string.IsNullOrWhiteSpace(req.Severity) ? "NORMAL" : req.Severity.Trim().ToUpperInvariant();
            var subject = req.Subject.Trim();
            var ticketId = Guid.NewGuid();

            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);
            await using (var chk = new NpgsqlCommand(
                "SELECT 1 FROM public.outlets WHERE outlet_id = @oid AND tenant_id = @tid;",
                session.Connection, session.Transaction))
            {
                chk.Parameters.AddWithValue("oid", req.OutletId);
                chk.Parameters.AddWithValue("tid", tenantId);
                if (await chk.ExecuteScalarAsync(ct) is null)
                {
                    return Results.NotFound(new { error = "OUTLET_NOT_IN_TENANT" });
                }
            }

            await using (var ins = new NpgsqlCommand(
                @"INSERT INTO public.support_ticket_headers (ticket_id, tenant_id, outlet_id, subject, severity, status)
                  VALUES (@id, @tid, @oid, @sub, @sev, 'OPEN');",
                session.Connection, session.Transaction))
            {
                ins.Parameters.AddWithValue("id", ticketId);
                ins.Parameters.AddWithValue("tid", tenantId);
                ins.Parameters.AddWithValue("oid", req.OutletId);
                ins.Parameters.AddWithValue("sub", subject);
                ins.Parameters.AddWithValue("sev", sev);
                await ins.ExecuteNonQueryAsync(ct);
            }

            await session.CommitAsync(ct);
            return Results.Created($"/api/v1/client/support-tickets/{ticketId:D}", new
            {
                ticketId,
                outletId = req.OutletId,
                severity = sev,
                subject,
                status = "OPEN",
                createdAtUtc = DateTimeOffset.UtcNow
            });
        }).RequireAuthorization("TenantOwner");

        // ==================== PLATFORM ADMIN CONSOLE EXTENSIONS ====================

        app.MapGet("/api/v1/admin/payments", async (
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
            var list = new List<object>();

            await using var cmd = new NpgsqlCommand(
                @"SELECT po.order_id, po.request_id, po.tenant_id, t.brand_name, po.gateway, po.gateway_order_ref,
                         po.amount_minor, po.currency_code, po.billing_cycle, po.status, po.webhook_verified_at_utc, po.created_at_utc
                  FROM public.payment_orders po
                  JOIN public.tenants t ON t.tenant_id = po.tenant_id
                  ORDER BY po.created_at_utc DESC
                  LIMIT 200;",
                conn);

            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new
                {
                    orderId = r.GetGuid(0),
                    requestId = r.GetGuid(1),
                    tenantId = r.GetGuid(2),
                    brandName = r.GetString(3),
                    gateway = r.GetString(4),
                    gatewayOrderRef = r.GetString(5),
                    amountMinor = r.GetInt64(6),
                    currencyCode = r.GetString(7),
                    billingCycle = r.GetString(8),
                    status = r.GetString(9),
                    webhookVerifiedAtUtc = r.IsDBNull(10) ? (DateTime?)null : r.GetDateTime(10),
                    createdAtUtc = r.GetDateTime(11)
                });
            }

            return Results.Ok(list);
        }).RequireAuthorization("PlatformAdmin");

        app.MapPost("/api/v1/admin/tenants/{tenantId:guid}/extend-trial", async (
            Guid tenantId,
            ExtendTenantTrialRequest req,
            ClaimsPrincipal adminUser,
            HttpContext httpCtx,
            TenantDbSessionFactory db,
            Ed25519KeyPair keys,
            CancellationToken ct) =>
        {
            if (req.AdditionalDays <= 0 || req.AdditionalDays > 90)
            {
                return Results.BadRequest(new { error = "ADDITIONAL_DAYS_OUT_OF_RANGE" });
            }

            await using var session = await db.OpenTenantSessionAsync(tenantId, ct);

            Guid requestId;
            Guid outletId;
            string posProfile;
            string[] mods;
            string termsJson;
            string packId;
            DateTime? curExpires;

            await using (var q = new NpgsqlCommand(
                @"SELECT r.request_id, r.outlet_id, r.pos_profile, r.requested_modules, r.terminal_counts_json::text,
                         t.jurisdiction_pack_id, r.expires_at_utc
                  FROM public.license_requests r
                  JOIN public.tenants t ON t.tenant_id = r.tenant_id
                  WHERE r.tenant_id = @tid
                  ORDER BY r.created_at_utc DESC
                  LIMIT 1;",
                session.Connection, session.Transaction))
            {
                q.Parameters.AddWithValue("tid", tenantId);
                await using var r = await q.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) return Results.NotFound(new { error = "LICENSE_REQUEST_NOT_FOUND" });
                requestId = r.GetGuid(0);
                outletId = r.GetGuid(1);
                posProfile = r.GetString(2);
                mods = r.GetFieldValue<string[]>(3);
                termsJson = r.GetString(4);
                packId = r.GetString(5);
                curExpires = r.IsDBNull(6) ? null : r.GetDateTime(6);
            }

            var baseline = curExpires.HasValue && curExpires.Value > DateTime.UtcNow
                ? new DateTimeOffset(curExpires.Value, TimeSpan.Zero)
                : DateTimeOffset.UtcNow;
            var newExpiry = baseline.AddDays(req.AdditionalDays);

            await using (var upd = new NpgsqlCommand(
                @"UPDATE public.license_requests
                  SET expires_at_utc = @exp,
                      trial_days = trial_days + @add,
                      updated_at_utc = NOW()
                  WHERE request_id = @rid;",
                session.Connection, session.Transaction))
            {
                upd.Parameters.AddWithValue("exp", newExpiry.UtcDateTime);
                upd.Parameters.AddWithValue("add", req.AdditionalDays);
                upd.Parameters.AddWithValue("rid", requestId);
                await upd.ExecuteNonQueryAsync(ct);
            }

            await SaasPlatformFlowEndpoints.IssueBundleWithinSessionAsync(
                session, keys, tenantId, outletId, packId, posProfile, mods, termsJson,
                Math.Max(1, (int)Math.Ceiling((newExpiry - DateTimeOffset.UtcNow).TotalDays)),
                7, ct, newExpiry);

            await session.CommitAsync(ct);

            await RecordAdminAuditAsync(
                db,
                ResolveAdminUsername(adminUser),
                "TRIAL_EXTENDED",
                tenantId,
                new { requestId, additionalDays = req.AdditionalDays, newExpiresAtUtc = newExpiry, reason = req.Reason },
                httpCtx.Connection.RemoteIpAddress?.ToString(),
                ct);

            return Results.Ok(new { tenantId, requestId, newExpiresAtUtc = newExpiry });
        }).RequireAuthorization("PlatformAdmin");

        app.MapGet("/api/v1/admin/devices", async (
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
            var list = new List<object>();

            await using var cmd = new NpgsqlCommand(
                @"SELECT d.device_id, d.tenant_id, t.brand_name, d.outlet_id, o.display_name,
                         d.staff_role, d.cert_thumbprint_sha256, d.is_revoked, d.issued_at_utc, d.revoked_at_utc
                  FROM public.device_certificates_meta d
                  JOIN public.tenants t ON t.tenant_id = d.tenant_id
                  JOIN public.outlets o ON o.outlet_id = d.outlet_id
                  ORDER BY d.issued_at_utc DESC
                  LIMIT 250;",
                conn);

            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var revoked = r.GetBoolean(7);
                list.Add(new
                {
                    deviceId = r.GetGuid(0),
                    tenantId = r.GetGuid(1),
                    brandName = r.GetString(2),
                    outletId = r.GetGuid(3),
                    outletName = r.GetString(4),
                    deviceRole = r.GetString(5),
                    certFingerprint = r.GetString(6),
                    trustStatus = revoked ? "REVOKED" : "TRUSTED",
                    issuedAtUtc = r.GetDateTime(8),
                    revokedAtUtc = r.IsDBNull(9) ? (DateTime?)null : r.GetDateTime(9)
                });
            }

            return Results.Ok(list);
        }).RequireAuthorization("PlatformAdmin");

        app.MapPost("/api/v1/admin/devices/{deviceId:guid}/revoke", async (
            Guid deviceId,
            RevokeDeviceRequest req,
            ClaimsPrincipal adminUser,
            HttpContext httpCtx,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
            Guid? tenantId = null;

            await using (var q = new NpgsqlCommand(
                @"UPDATE public.device_certificates_meta
                  SET is_revoked = TRUE, revoked_at_utc = NOW()
                  WHERE device_id = @did
                  RETURNING tenant_id;",
                conn))
            {
                q.Parameters.AddWithValue("did", deviceId);
                if (await q.ExecuteScalarAsync(ct) is Guid tid) tenantId = tid;
            }

            if (tenantId is null) return Results.NotFound(new { error = "DEVICE_NOT_FOUND" });

            await RecordAdminAuditAsync(
                db,
                ResolveAdminUsername(adminUser),
                "DEVICE_CERTIFICATE_REVOKED",
                tenantId,
                new { deviceId, reason = req.Reason ?? "Operator revocation" },
                httpCtx.Connection.RemoteIpAddress?.ToString(),
                ct);

            return Results.Ok(new { deviceId, trustStatus = "REVOKED" });
        }).RequireAuthorization("PlatformAdmin");

        app.MapGet("/api/v1/admin/audit-logs", async (
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
            var list = new List<object>();

            await using var cmd = new NpgsqlCommand(
                @"SELECT audit_id, admin_username, action, target_tenant_id, metadata_json::text, source_ip, occurred_at_utc
                  FROM control_admin.admin_audit_logs
                  ORDER BY occurred_at_utc DESC
                  LIMIT 250;",
                conn);

            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new
                {
                    auditId = r.GetGuid(0),
                    adminUsername = r.GetString(1),
                    action = r.GetString(2),
                    targetTenantId = r.IsDBNull(3) ? (Guid?)null : r.GetGuid(3),
                    metadataJson = r.GetString(4),
                    sourceIp = r.IsDBNull(5) ? null : r.GetString(5),
                    occurredAtUtc = r.GetDateTime(6)
                });
            }

            return Results.Ok(list);
        }).RequireAuthorization("PlatformAdmin");

        app.MapGet("/api/v1/admin/operators", async (
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
            var list = new List<object>();

            await using var cmd = new NpgsqlCommand(
                @"SELECT admin_id, username, display_name, is_active, mfa_required, created_at_utc
                  FROM control_admin.platform_admins
                  ORDER BY created_at_utc ASC;",
                conn);

            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new
                {
                    adminId = r.GetGuid(0),
                    username = r.GetString(1),
                    displayName = r.GetString(2),
                    role = "PLATFORM_SUPER_ADMIN",
                    isActive = r.GetBoolean(3),
                    mfaEnabled = r.GetBoolean(4),
                    createdAtUtc = r.GetDateTime(5)
                });
            }

            return Results.Ok(list);
        }).RequireAuthorization("PlatformAdmin");

        app.MapGet("/api/v1/admin/support-tickets", async (
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
            var list = new List<object>();

            await using var cmd = new NpgsqlCommand(
                @"SELECT st.ticket_id, st.tenant_id, t.brand_name, st.outlet_id, o.display_name,
                         st.severity, st.subject, st.status, st.created_at_utc
                  FROM public.support_ticket_headers st
                  JOIN public.tenants t ON t.tenant_id = st.tenant_id
                  JOIN public.outlets o ON o.outlet_id = st.outlet_id
                  ORDER BY st.created_at_utc DESC
                  LIMIT 200;",
                conn);

            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new
                {
                    ticketId = r.GetGuid(0),
                    tenantId = r.GetGuid(1),
                    brandName = r.GetString(2),
                    outletId = r.GetGuid(3),
                    outletName = r.GetString(4),
                    severity = r.GetString(5),
                    subject = r.GetString(6),
                    status = r.GetString(7),
                    createdAtUtc = r.GetDateTime(8)
                });
            }

            return Results.Ok(list);
        }).RequireAuthorization("PlatformAdmin");

        app.MapPatch("/api/v1/admin/support-tickets/{ticketId:guid}", async (
            Guid ticketId,
            UpdateSupportTicketRequest req,
            ClaimsPrincipal adminUser,
            HttpContext httpCtx,
            TenantDbSessionFactory db,
            CancellationToken ct) =>
        {
            var nextStatus = (req.Status ?? "").Trim().ToUpperInvariant();
            if (nextStatus is not ("OPEN" or "IN_PROGRESS" or "RESOLVED"))
            {
                return Results.BadRequest(new { error = "INVALID_TICKET_STATUS" });
            }

            await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
            Guid? tenantId = null;

            await using (var upd = new NpgsqlCommand(
                "UPDATE public.support_ticket_headers SET status = @st WHERE ticket_id = @id RETURNING tenant_id;",
                conn))
            {
                upd.Parameters.AddWithValue("st", nextStatus);
                upd.Parameters.AddWithValue("id", ticketId);
                if (await upd.ExecuteScalarAsync(ct) is Guid tid) tenantId = tid;
            }

            if (tenantId is null) return Results.NotFound(new { error = "SUPPORT_TICKET_NOT_FOUND" });

            await RecordAdminAuditAsync(
                db,
                ResolveAdminUsername(adminUser),
                "SUPPORT_TICKET_UPDATED",
                tenantId,
                new { ticketId, status = nextStatus },
                httpCtx.Connection.RemoteIpAddress?.ToString(),
                ct);

            return Results.Ok(new { ticketId, status = nextStatus });
        }).RequireAuthorization("PlatformAdmin");

        app.MapGet("/api/v1/admin/system-health", async (
            TenantDbSessionFactory db,
            Ed25519KeyPair keys,
            IConfiguration config,
            CancellationToken ct) =>
        {
            var sw = Stopwatch.StartNew();
            var migrationsApplied = 0;
            var dbHealthy = false;
            try
            {
                await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
                await using var cmd = new NpgsqlCommand("SELECT COUNT(*) FROM public.schema_migrations;", conn);
                migrationsApplied = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
                dbHealthy = true;
            }
            catch
            {
                dbHealthy = false;
            }
            sw.Stop();

            return Results.Ok(new
            {
                controlPlaneStatus = "HEALTHY",
                databaseStatus = dbHealthy ? "HEALTHY" : "DEGRADED",
                databaseLatencyMs = (int)sw.ElapsedMilliseconds,
                migrationsApplied,
                ed25519KeyConfigured = keys.PrivateKey32.Length == 32,
                downloadSigningConfigured = keys.PublicKey32.Length == 32,
                paymentGatewaysConfigured = SupportedGateways.ToDictionary(
                    gw => gw,
                    gw => IsGatewayWebhookSecretConfigured(config, gw)),
                checkedAtUtc = DateTimeOffset.UtcNow
            });
        }).RequireAuthorization("PlatformAdmin");
    }

    internal static async Task RecordAdminAuditAsync(
        TenantDbSessionFactory db,
        string adminUsername,
        string action,
        Guid? targetTenantId,
        object metadata,
        string? sourceIp,
        CancellationToken ct)
    {
        try
        {
            await using var conn = await db.OpenAdminCatalogConnectionAsync(ct);
            await using var cmd = new NpgsqlCommand(
                @"INSERT INTO control_admin.admin_audit_logs
                  (audit_id, admin_username, action, target_tenant_id, metadata_json, source_ip)
                  VALUES (@aid, @user, @act, @tid, @meta::jsonb, @ip);",
                conn);
            cmd.Parameters.AddWithValue("aid", Guid.NewGuid());
            cmd.Parameters.AddWithValue("user", adminUsername);
            cmd.Parameters.AddWithValue("act", action);
            cmd.Parameters.AddWithValue("tid", (object?)targetTenantId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("meta", JsonSerializer.Serialize(metadata));
            cmd.Parameters.AddWithValue("ip", (object?)sourceIp ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch
        {
            // Do not break primary flow if called prior to migration 009 in isolated unit harnesses
        }
    }

    internal static string ResolveAdminUsername(ClaimsPrincipal adminUser) =>
        adminUser.FindFirstValue(ClaimTypes.Name)
        ?? adminUser.FindFirstValue("unique_name")
        ?? adminUser.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? adminUser.FindFirstValue("sub")
        ?? "platform_admin";

    internal static bool IsGatewayWebhookSecretConfigured(IConfiguration config, string gateway) =>
        !string.IsNullOrWhiteSpace(ResolveGatewayWebhookSecret(config, gateway));

    private static string? ResolveGatewayWebhookSecret(IConfiguration config, string gateway) =>
        config[$"PaymentGateways:{gateway}:WebhookSecret"]
        ?? Environment.GetEnvironmentVariable($"PINNACLE_PAY_{gateway}_WEBHOOK_SECRET");

    private static bool VerifyWebhookSignature(
        IHeaderDictionary headers,
        string gateway,
        string rawBody,
        string secret)
    {
        if (gateway == "RAZORPAY" && headers.TryGetValue("X-Razorpay-Signature", out var rzpSig))
        {
            return VerifyHmacHex(rawBody, secret, rzpSig.ToString());
        }

        if (gateway == "STRIPE" && headers.TryGetValue("Stripe-Signature", out var stripeSig))
        {
            var parts = stripeSig.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string? timestamp = null;
            string? v1 = null;
            foreach (var part in parts)
            {
                if (part.StartsWith("t=", StringComparison.Ordinal)) timestamp = part[2..];
                if (part.StartsWith("v1=", StringComparison.Ordinal)) v1 = part[3..];
            }
            if (!string.IsNullOrEmpty(timestamp) && !string.IsNullOrEmpty(v1))
            {
                return VerifyHmacHex($"{timestamp}.{rawBody}", secret, v1);
            }
        }

        if (headers.TryGetValue("X-Pinnacle-Webhook-Signature", out var genSig))
        {
            return VerifyHmacHex(rawBody, secret, genSig.ToString());
        }

        return false;
    }

    private static bool VerifyHmacHex(string payload, string secret, string providedHex)
    {
        if (string.IsNullOrWhiteSpace(providedHex)) return false;
        try
        {
            var expectedBytes = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload));
            var providedBytes = Convert.FromHexString(providedHex.Trim());
            return providedBytes.Length == expectedBytes.Length &&
                   CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
        }
        catch
        {
            return false;
        }
    }

    private static string? ReadJsonString(JsonElement el, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (el.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.String)
            {
                return val.GetString();
            }
        }
        return null;
    }

    private static string? ReadNestedGatewayOrderRef(JsonElement root)
    {
        if (root.TryGetProperty("payload", out var p) &&
            p.TryGetProperty("payment", out var pay) &&
            pay.TryGetProperty("entity", out var ent) &&
            ent.TryGetProperty("order_id", out var oid) &&
            oid.ValueKind == JsonValueKind.String)
        {
            return oid.GetString();
        }
        if (root.TryGetProperty("data", out var data) &&
            data.TryGetProperty("object", out var obj) &&
            obj.TryGetProperty("metadata", out var meta) &&
            meta.TryGetProperty("gatewayOrderRef", out var mref) &&
            mref.ValueKind == JsonValueKind.String)
        {
            return mref.GetString();
        }
        return null;
    }
}
