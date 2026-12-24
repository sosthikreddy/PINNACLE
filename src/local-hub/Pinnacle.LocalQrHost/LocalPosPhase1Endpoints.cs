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
using Pinnacle.Data.Attendance;
using Pinnacle.Data.Customers;
using Pinnacle.Data.EBills;
using Pinnacle.Data.Hardware;
using Pinnacle.Data.Inventory;
using Pinnacle.Data.Khata;
using Pinnacle.Data.Ledger;
using Pinnacle.Data.Orders;
using Pinnacle.Data.Payments;
using Pinnacle.Data.Pos;
using Pinnacle.Data.Reporting;
using Pinnacle.Data.Security;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.Hal.Payments;

namespace Pinnacle.LocalQrHost;

public sealed record OperatorSwitchHttpRequest(string? Pin, string? NfcBadgeUid, Guid? UserId, Guid? TerminalId);
public sealed record EnrollOperatorHttpRequest(Guid? UserId, string FullName, string Role, string Pin, string? NfcBadgeUid, int? MaxDiscountBps, long? MaxRefundMinor);
public sealed record OpenShiftHttpRequest(long OpeningFloatMinor, Guid? TerminalId);
public sealed record BlindCloseShiftHttpRequest(long CountedCashMinor);
public sealed record IssuePettyCashHttpRequest(Guid? ShiftId, string ExpenseCategory, long AmountMinor, string Reason, Guid? ReceiptMediaId, string? ManagerOverridePin);
public sealed record KotPolicyHttpRequest(int KotResetHourLocal, string? OutletTimezone);
public sealed record InitiatePaymentIntentHttpRequest(Guid InvoiceId, Guid? ShiftId, string ProviderId, long AmountMinor, string? CurrencyCode, bool AwaitWebhook = true);
public sealed record OfflineUtrFallbackHttpRequest(Guid TerminalTxnId, Guid? ShiftId, string UtrReference, string Reason);
public sealed record ConfigureProviderWebhookHttpRequest(string MerchantVpaOrMid, string SignatureScheme, string? HmacSecretUtf8, string? Ed25519PublicKeyBase64, int ReplayWindowSeconds = 300, bool IsEnabled = true);
public sealed record SimulateWebhookHttpRequest(Guid OutletId, Guid TerminalTxnId, string ProviderId, string? MaskedLast4);
public sealed record LocalOrderCreateKotHttpRequest(Guid? OrderId, string? TableLabel, string Channel, IReadOnlyList<LocalOrderLineSimpleInput> Lines, int DiscountBps = 0, string? B2bGstin = null, string? B2bLegalName = null, string? TenderMode = null, Guid? KhataAccountId = null, IReadOnlyList<SplitTenderAllocation>? Tenders = null);
public sealed record CreateKhataCustomerHttpRequest(string CustomerName, string Phone, long CreditLimitMinor = 2500000, int PaymentTermsDays = 30);
public sealed record CreateStockItemHttpRequest(string Sku, string Name, string BaseUnit = "kg", string PurchaseUnit = "kg", decimal ConversionFactor = 1m, decimal MinLevelQty = 5m, decimal ParLevelQty = 20m, long UnitCostMinor = 0, decimal InitialQty = 0m, bool IsPerishable = true);
public sealed record LocalOrderLineSimpleInput(string ItemName, long UnitPriceMinor, int Quantity, string KitchenStation, int TaxRateBps = 500, string HsnSacCode = "996331");
public sealed record UpsertPrinterHttpRequest(Guid? PrinterId, string FriendlyName, string ConnectionType, string IpAddress, int Port, int PaperWidthMm, string PrinterProfile, bool IsEnabled);
public sealed record UpsertPrinterRouteHttpRequest(string RouteType, string StationOrCounterKey, Guid PrimaryPrinterId, Guid? FallbackPrinterId, int Copies, bool AutoCut);
public sealed record KhataRepayHttpRequest(Guid? ShiftId, string TenderMode, long AmountPaidMinor);
public sealed record KhataUnmaskPhoneHttpRequest(Guid CustomerId, string ReasonCode);
public sealed record SubmitPhysicalCountHttpRequest(string? Notes, IReadOnlyList<StockCountLineInput> Lines);
public sealed record LeaseTerminalBlockHttpRequest(Guid? TerminalId, string TerminalCode, int? BlockSize);

public static class LocalPosPhase1Endpoints
{
    public sealed record OutletPgDiagnosticState(string? Error, string? CloudControlPlaneUrl);

    public sealed class OutletPgRegistry
    {
        public string ConnectionString { get; }
        public InvoiceLedgerService Ledger { get; }
        public PosOrderLifecycleService Pos { get; }
        public PaymentWebhookService Payments { get; }
        public PaymentTerminalRegistry TerminalRegistry { get; }
        public PettyCashService PettyCash { get; }
        public KhataLedgerService Khata { get; }
        public CustomerCrmAndLoyaltyService Crm { get; }
        public InventoryBomService Inventory { get; }
        public StockCountService StockCount { get; }
        public PrinterStationService Printers { get; }
        public StaffOperatorService Operators { get; }
        public TerminalBlockLeaseService TerminalBlocks { get; }
        public MenuPricingDepthService MenuPricing { get; }
        public ProcurementAndPrepService Procurement { get; }
        public GstAccountingBridgeService GstBridge { get; }
        public OwnerPulseAndRemoteApprovalService OwnerPulse { get; }
        public KitchenExpoAndThrottleService ExpoThrottle { get; }
        public GrowthEngagementService Growth { get; }
        public DirectOrderingAndPrepaidService DirectAndPrepaid { get; }
        public AdvancedPosService AdvancedPos { get; }
        public AttendanceShiftService Attendance { get; }
        public EBillService EBills { get; }
        public InMemoryWhatsAppBusinessAdapter WhatsAppProvider { get; }
        public StoreProfileConfigService StoreConfig { get; }
        public PayFirstAtomicCheckoutService PayFirst { get; }
        public BakeryPreorderAndScaleService BakeryScale { get; }
        public CloudKitchenAndFoodCourtService CloudKitchenAndCourt { get; }
        public BarAndCateringService BarAndCatering { get; }

        public OutletPgRegistry(string connectionString, string dataDir, LocalHubTokenAuthority? tokenAuthority = null, bool isProduction = false)
        {
            ConnectionString = connectionString;
            var hmacKey = tokenAuthority?.SigningKeyCopy() ?? LoadOrCreateSecret(Path.Combine(dataDir, "outlet-secret.bin"), 32);
            var pepper = SHA256.HashData(Encoding.UTF8.GetBytes($"pepper:{Convert.ToHexString(hmacKey)}"));
            var piiKey = SHA256.HashData(Encoding.UTF8.GetBytes($"pii:{Convert.ToHexString(hmacKey)}"));

            Ledger = new InvoiceLedgerService(connectionString);
            Pos = new PosOrderLifecycleService(connectionString, Ledger);
            Payments = new PaymentWebhookService(connectionString, hmacKey);
            TerminalRegistry = PaymentTerminalRegistry.CreateForEnvironment(
                Environment.GetEnvironmentVariable("PINNACLE_UPI_VPA") ?? "pinnacle@okaxis",
                Environment.GetEnvironmentVariable("PINNACLE_MERCHANT_NAME") ?? "PINNACLE Restaurant",
                isProduction);
            PettyCash = new PettyCashService(connectionString);
            Khata = new KhataLedgerService(connectionString);
            Crm = new CustomerCrmAndLoyaltyService(connectionString, pepper, piiKey);
            Inventory = new InventoryBomService(connectionString);
            StockCount = new StockCountService(connectionString);
            Printers = new PrinterStationService(connectionString);
            Operators = new StaffOperatorService(connectionString, hmacKey, tokenAuthority);
            TerminalBlocks = new TerminalBlockLeaseService(connectionString);
            MenuPricing = new MenuPricingDepthService(connectionString);
            Procurement = new ProcurementAndPrepService(connectionString);
            GstBridge = new GstAccountingBridgeService(connectionString);
            OwnerPulse = new OwnerPulseAndRemoteApprovalService(connectionString, hmacKey);
            ExpoThrottle = new KitchenExpoAndThrottleService(connectionString);
            Growth = new GrowthEngagementService(connectionString);
            DirectAndPrepaid = new DirectOrderingAndPrepaidService(connectionString);
            AdvancedPos = new AdvancedPosService(connectionString, Ledger);
            Attendance = new AttendanceShiftService(connectionString, hmacKey);
            EBills = new EBillService(connectionString, hmacKey);
            WhatsAppProvider = new InMemoryWhatsAppBusinessAdapter();
            StoreConfig = new StoreProfileConfigService(connectionString);
            PayFirst = new PayFirstAtomicCheckoutService(connectionString, Ledger, Inventory);
            BakeryScale = new BakeryPreorderAndScaleService(connectionString, Ledger, Inventory);
            CloudKitchenAndCourt = new CloudKitchenAndFoodCourtService(connectionString, Ledger, Inventory);
            BarAndCatering = new BarAndCateringService(connectionString, Ledger, Inventory);
        }

        private static byte[] LoadOrCreateSecret(string path, int bytes)
        {
            if (File.Exists(path))
            {
                var existing = File.ReadAllBytes(path);
                if (existing.Length >= bytes) return existing[..bytes];
            }

            var created = RandomNumberGenerator.GetBytes(bytes);
            File.WriteAllBytes(path, created);
            return created;
        }
    }

    public static void MapLocalPosPhase1Endpoints(WebApplication app, string? ownerMenuPin)
    {
        app.MapGet("/api/local-pos/status", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, requireStaffSubject: true, checkLicense: false, requirePg: false, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;

            var lic = auth.Lic;
            var pg = auth.Pg;
            var diag = ctx.RequestServices.GetService<OutletPgDiagnosticState>();
            var cloudUrl = !string.IsNullOrWhiteSpace(lic.CloudControlPlaneUrl) ? lic.CloudControlPlaneUrl : diag?.CloudControlPlaneUrl;
            if (pg is null)
            {
                return Results.Ok(new
                {
                    pgConfigured = false,
                    pgError = diag?.Error ?? "Outlet PostgreSQL connection not configured.",
                    cloudControlPlaneUrl = cloudUrl,
                    license = lic,
                    activeShift = (object?)null,
                    todayKotCount = 0
                });
            }

            try
            {
                await using var conn = new NpgsqlConnection(pg.ConnectionString);
                await conn.OpenAsync(ct);

                Guid? activeShiftId = null;
                long openingFloat = 0;
                DateTimeOffset? openedAt = null;
                await using (var sCmd = new NpgsqlCommand(
                    "SELECT shift_id, opening_float_minor, opened_at_utc FROM public.register_shifts WHERE outlet_id = @oid AND status = 'OPEN' ORDER BY opened_at_utc DESC LIMIT 1;",
                    conn))
                {
                    sCmd.Parameters.AddWithValue("oid", lic.OutletId);
                    await using var r = await sCmd.ExecuteReaderAsync(ct);
                    if (await r.ReadAsync(ct))
                    {
                        activeShiftId = r.GetGuid(0);
                        openingFloat = r.GetInt64(1);
                        openedAt = r.GetFieldValue<DateTimeOffset>(2);
                    }
                }

                var kotResetHour = 4;
                var tz = "Asia/Kolkata";
                await using (var pCmd = new NpgsqlCommand(
                    "SELECT kot_reset_hour_local, outlet_timezone FROM public.outlet_shift_policies WHERE outlet_id = @oid;",
                    conn))
                {
                    pCmd.Parameters.AddWithValue("oid", lic.OutletId);
                    await using var pr = await pCmd.ExecuteReaderAsync(ct);
                    if (await pr.ReadAsync(ct))
                    {
                        kotResetHour = pr.GetInt32(0);
                        tz = pr.GetString(1);
                    }
                }

                var bdate = PosOrderLifecycleService.ComputeOutletBusinessDate(DateTimeOffset.UtcNow, kotResetHour, tz);
                await using var kCmd = new NpgsqlCommand(
                    "SELECT COALESCE(last_sequence_no, 0)::int FROM public.kot_daily_sequences WHERE outlet_id = @oid AND business_date = @bd;",
                    conn);
                kCmd.Parameters.AddWithValue("oid", lic.OutletId);
                kCmd.Parameters.AddWithValue("bd", bdate);
                var kotSeq = Convert.ToInt32(await kCmd.ExecuteScalarAsync(ct) ?? 0);

                static async Task<int> CountRowsAsync(NpgsqlConnection c, string sql, Guid outletId, CancellationToken cancel)
                {
                    await using var cmd = new NpgsqlCommand(sql, c);
                    cmd.Parameters.AddWithValue("oid", outletId);
                    return Convert.ToInt32(await cmd.ExecuteScalarAsync(cancel) ?? 0);
                }

                var tableCount = await CountRowsAsync(conn, "SELECT COUNT(*)::int FROM public.dining_tables WHERE outlet_id = @oid;", lic.OutletId, ct);
                var stockCount = await CountRowsAsync(conn, "SELECT COUNT(*)::int FROM public.stock_items WHERE outlet_id = @oid;", lic.OutletId, ct);
                var khataCount = await CountRowsAsync(conn, "SELECT COUNT(*)::int FROM public.khata_accounts WHERE outlet_id = @oid;", lic.OutletId, ct);

                return Results.Ok(new
                {
                    pgConfigured = true,
                    pgError = (string?)null,
                    cloudControlPlaneUrl = cloudUrl,
                    license = lic,
                    activeShift = activeShiftId.HasValue ? new { shiftId = activeShiftId.Value, openingFloatMinor = openingFloat, openedAtUtc = openedAt } : null,
                    todayBusinessDate = bdate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    todayKotCount = kotSeq,
                    kotResetHourLocal = kotResetHour,
                    outletTimezone = tz,
                    tableCount,
                    stockItemCount = stockCount,
                    khataAccountCount = khataCount
                });
            }
            catch (Exception ex)
            {
                return Results.Ok(new { pgConfigured = false, pgError = ex.Message, cloudControlPlaneUrl = cloudUrl, license = lic });
            }
        });

        app.MapPost("/api/local-pos/auth/switch-operator", async ([FromBody] OperatorSwitchHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.StaffPinNfcSwitch, requireStaffSubject: false, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg!;
            var lic = auth.Lic;

            try
            {
                var termId = req.TerminalId ?? lic.OutletId;
                OperatorSwitchResult switched;
                if (!string.IsNullOrWhiteSpace(req.NfcBadgeUid))
                {
                    switched = await pg.Operators.SwitchOperatorByNfcBadgeAsync(lic.TenantId, lic.OutletId, termId, req.NfcBadgeUid, DateTimeOffset.UtcNow, ct);
                }
                else if (req.UserId.HasValue)
                {
                    switched = await pg.Operators.VerifyOperatorPinForUserAsync(lic.TenantId, lic.OutletId, req.UserId.Value, termId, req.Pin ?? string.Empty, DateTimeOffset.UtcNow, ct);
                }
                else
                {
                    switched = await pg.Operators.SwitchOperatorByPinAsync(lic.TenantId, lic.OutletId, termId, req.Pin ?? string.Empty, DateTimeOffset.UtcNow, ct);
                }

                return Results.Ok(switched);
            }
            catch (UnauthorizedAccessException ex)
            {
                return Results.Json(new { code = "OPERATOR_AUTH_FAILED", message = ex.Message }, statusCode: 401);
            }
        });

        app.MapPost("/api/local-pos/auth/owner-pin-login", ([FromBody] MenuPinVerifyRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, LocalHubTokenAuthority tokenAuthority) =>
        {
            if (!IsConstantTimePinMatch(req.Pin, ownerMenuPin))
            {
                return Results.Json(new { code = "INVALID_OWNER_PIN", message = "Invalid Owner PIN." }, statusCode: 401);
            }

            var lic = licSync.GetStatusSnapshot();
            var ownerUid = lic.TenantId != Guid.Empty ? lic.TenantId : Guid.NewGuid();
            var (tok, _, exp) = tokenAuthority.IssueSignedToken(
                lic.TenantId, lic.OutletId, ownerUid, "Outlet Owner", StaffRole.Owner,
                10_000, -1, lic.OutletId, tokenVersion: 1);
            return Results.Ok(new OperatorSwitchResult(ownerUid, lic.OutletId, "Outlet Owner", StaffRole.Owner, 10_000, -1, "OWNER_PIN", tok, exp));
        });

        app.MapPost("/api/local-pos/auth/logout", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, LocalHubTokenAuthority tokenAuthority, CancellationToken ct) =>
        {
            var rawToken = ExtractOperatorToken(ctx);
            if (string.IsNullOrWhiteSpace(rawToken))
            {
                return Results.Json(new { code = "OPERATOR_AUTH_REQUIRED" }, statusCode: 401);
            }

            var lic = licSync.GetStatusSnapshot();
            var pg = ctx.RequestServices.GetService<OutletPgRegistry>();
            var check = pg is not null
                ? await pg.Operators.ValidateOperatorTokenAsync(rawToken, lic.TenantId, lic.OutletId, null, DateTimeOffset.UtcNow, ct)
                : tokenAuthority.ValidateToken(rawToken, lic.TenantId, lic.OutletId);

            if (!check.IsValid || check.Subject is null)
            {
                return Results.Json(new { code = check.ErrorCode, message = check.Message }, statusCode: check.HttpStatusCode);
            }

            if (pg is not null)
            {
                await pg.Operators.RevokeOperatorTokenAsync(
                    lic.TenantId, lic.OutletId, check.Subject.UserId, check.Subject.TerminalId ?? lic.OutletId, rawToken, "Operator sign out", ct);
            }
            else if (check.TokenId != Guid.Empty)
            {
                tokenAuthority.RevokeTokenId(check.TokenId, check.ExpiresAtUtc);
            }

            return Results.Ok(new { revoked = true });
        });

        app.MapGet("/api/local-pos/staff/operators", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.StaffPinNfcSwitch, true, Permissions.ApprovalIssueOverride, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            if (auth.Actor!.Role is not (StaffRole.Owner or StaffRole.Manager))
                return Results.Json(new { code = "MANAGER_OR_OWNER_REQUIRED" }, statusCode: 403);

            var operators = await auth.Pg!.Operators.ListOperatorsAsync(auth.Lic.OutletId, ct);
            return Results.Ok(operators);
        });

        app.MapPost("/api/local-pos/staff/operators", async ([FromBody] EnrollOperatorHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.StaffPinNfcSwitch, true, Permissions.ApprovalIssueOverride, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var actor = auth.Actor!;
            if (actor.Role is not (StaffRole.Owner or StaffRole.Manager))
                return Results.Json(new { code = "MANAGER_OR_OWNER_REQUIRED" }, statusCode: 403);
            if (!StaffRoleExtensions.TryParseRole(req.Role, out var targetRole))
                return Results.BadRequest(new { code = "INVALID_STAFF_ROLE" });

            try
            {
                var saved = await auth.Pg!.Operators.EnrollOrUpdateOperatorAsync(
                    auth.Lic.TenantId, auth.Lic.OutletId, actor.UserId, actor.TerminalId ?? auth.Lic.OutletId,
                    req.UserId, req.FullName, targetRole, req.Pin, req.NfcBadgeUid, req.MaxDiscountBps, req.MaxRefundMinor,
                    actor.Role, actor.MaxDiscountBps, actor.MaxRefundMinor, ct);
                return Results.Ok(saved);
            }
            catch (UnauthorizedAccessException ex)
            {
                return Results.Json(new { code = "PRIVILEGE_ESCALATION_DENIED", message = ex.Message }, statusCode: 403);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { code = "INVALID_OPERATOR_INPUT", message = ex.Message });
            }
        });

        app.MapPost("/api/local-pos/staff/operators/{userId:guid}/revoke", async (Guid userId, [FromQuery] bool deactivate, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.StaffPinNfcSwitch, true, Permissions.ApprovalIssueOverride, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var actor = auth.Actor!;
            if (actor.Role is not (StaffRole.Owner or StaffRole.Manager))
                return Results.Json(new { code = "MANAGER_OR_OWNER_REQUIRED" }, statusCode: 403);

            var existingOps = await auth.Pg!.Operators.ListOperatorsAsync(auth.Lic.OutletId, ct);
            var target = existingOps.FirstOrDefault(o => o.UserId == userId);
            if (target is null) return Results.NotFound(new { code = "OPERATOR_NOT_FOUND" });
            if (actor.Role != StaffRole.Owner && target.Role == StaffRole.Owner)
                return Results.Json(new { code = "OWNER_ROLE_REQUIRED_TO_REVOKE_OWNER" }, statusCode: 403);

            await auth.Pg.Operators.RevokeAllUserSessionsAsync(
                auth.Lic.TenantId, auth.Lic.OutletId, userId, actor.UserId, actor.TerminalId ?? auth.Lic.OutletId,
                deactivate, deactivate ? "Manager/Owner deactivation" : "Manager/Owner session revocation", ct);
            return Results.Ok(new { userId, sessionsRevoked = true, deactivated = deactivate });
        });

        app.MapGet("/api/local-pos/shifts/current", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.ShiftOpenClose, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg!;
            var lic = auth.Lic;

            await using var conn = new NpgsqlConnection(pg!.ConnectionString);
            await conn.OpenAsync(ct);
            await using var cmd = new NpgsqlCommand(
                @"SELECT shift_id, terminal_id, opened_by_user_id, opening_float_minor, status, opened_at_utc, closed_at_utc, variance_minor
                  FROM public.register_shifts
                  WHERE outlet_id = @oid
                  ORDER BY opened_at_utc DESC
                  LIMIT 10;",
                conn);
            cmd.Parameters.AddWithValue("oid", lic.OutletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            var list = new List<object>();
            while (await r.ReadAsync(ct))
            {
                list.Add(new
                {
                    shiftId = r.GetGuid(0),
                    terminalId = r.GetGuid(1),
                    openedByUserId = r.GetGuid(2),
                    openingFloatMinor = r.GetInt64(3),
                    status = r.GetString(4),
                    openedAtUtc = r.GetFieldValue<DateTimeOffset>(5),
                    closedAtUtc = r.IsDBNull(6) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(6),
                    varianceMinor = r.IsDBNull(7) ? (long?)null : r.GetInt64(7)
                });
            }
            return Results.Ok(list);
        });

        app.MapPost("/api/local-pos/shifts/open", async ([FromBody] OpenShiftHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.ShiftOpenClose, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg!;
            var lic = auth.Lic;
            var actor = auth.Actor!;
            var shiftId = await pg.Pos.OpenShiftAsync(lic.OutletId, req.TerminalId ?? actor.TerminalId ?? lic.OutletId, actor.UserId, req.OpeningFloatMinor, ct);
            return Results.Ok(new { shiftId, outletId = lic.OutletId, openingFloatMinor = req.OpeningFloatMinor, status = "OPEN" });
        });

        app.MapPost("/api/local-pos/shifts/{shiftId:guid}/blind-close", async (Guid shiftId, [FromBody] BlindCloseShiftHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.ShiftOpenClose, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var closed = await auth.Pg!.Pos.BlindCloseShiftAsync(shiftId, req.CountedCashMinor, ct);
            return Results.Ok(closed);
        });

        app.MapGet("/api/local-pos/petty-cash", async ([FromQuery] Guid? shiftId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PettyCashVouchers, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var items = await auth.Pg!.PettyCash.ListVouchersAsync(auth.Lic.OutletId, shiftId, ct);
            return Results.Ok(items);
        });

        app.MapPost("/api/local-pos/petty-cash", async ([FromBody] IssuePettyCashHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PettyCashVouchers, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg!;
            var lic = auth.Lic;
            var actor = auth.Actor!;

            var effectiveShiftId = req.ShiftId ?? await ResolveOpenShiftIdAsync(pg.ConnectionString, lic.OutletId, ct);
            if (!effectiveShiftId.HasValue)
                return Results.BadRequest(new { code = "NO_OPEN_SHIFT", message = "Open a register shift before issuing a petty cash payout." });

            var subject = actor;
            Guid? approverId = actor.Role is StaffRole.Owner or StaffRole.Manager ? actor.UserId : null;
            if (!string.IsNullOrWhiteSpace(req.ManagerOverridePin))
            {
                try
                {
                    var mgr = await pg.Operators.SwitchOperatorByPinAsync(lic.TenantId, lic.OutletId, actor.TerminalId ?? lic.OutletId, req.ManagerOverridePin, DateTimeOffset.UtcNow, ct);
                    if (mgr.Role is StaffRole.Manager or StaffRole.Owner)
                    {
                        approverId = mgr.UserId;
                        subject = actor with
                        {
                            OverrideTicket = new OverrideApprovalTicket($"OV-{Guid.NewGuid():N}"[..16], lic.TenantId, lic.OutletId, Permissions.CashDrawerNoSale, DateTimeOffset.UtcNow.AddSeconds(-2), DateTimeOffset.UtcNow.AddSeconds(58), false)
                        };
                    }
                }
                catch { /* falls through to standard threshold denial if invalid */ }
            }

            try
            {
                var voucher = await pg.PettyCash.IssueVoucherAsync(new IssuePettyCashVoucherRequest(
                    UuidV7.NewGuid(),
                    lic.TenantId,
                    lic.OutletId,
                    effectiveShiftId.Value,
                    req.ExpenseCategory,
                    req.AmountMinor,
                    req.Reason,
                    req.ReceiptMediaId,
                    subject,
                    actor.TerminalId ?? lic.OutletId,
                    DateTimeOffset.UtcNow,
                    approverId), ct);
                return Results.Ok(voucher);
            }
            catch (UnauthorizedAccessException ex)
            {
                return Results.Json(new { code = "PETTY_CASH_MANAGER_APPROVAL_REQUIRED", message = ex.Message }, statusCode: 403);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { code = "PETTY_CASH_ERROR", message = ex.Message });
            }
        });

        app.MapGet("/api/local-pos/kot/tickets", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderFireKot, Permissions.KitchenTicketStream, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var list = await auth.Pg!.Pos.ListKitchenTicketsForOutletAsync(auth.Lic.OutletId, ct: ct);
            return Results.Ok(list);
        });

        app.MapPost("/api/local-pos/orders/create-kot-and-invoice", async ([FromBody] LocalOrderCreateKotHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg!;
            var lic = auth.Lic;
            var actor = auth.Actor;
            if (req.Lines is null || req.Lines.Count == 0)
                return Results.BadRequest(new { code = "EMPTY_ORDER_LINES" });

            if (req.DiscountBps > 0)
            {
                var discDecision = RbacPolicyEngine.EvaluateDiscountCap(actor!, lic.OutletId, req.DiscountBps, DateTimeOffset.UtcNow);
                if (!discDecision.Allowed)
                    return Results.Json(new { code = discDecision.DenialCode, message = discDecision.Message }, statusCode: 403);
            }

            var shiftId = await ResolveOpenShiftIdAsync(pg!.ConnectionString, lic.OutletId, ct)
                ?? await pg.Pos.OpenShiftAsync(lic.OutletId, actor!.TerminalId ?? lic.OutletId, actor.UserId, 50_000L, ct);

            await using var conn = new NpgsqlConnection(pg.ConnectionString);
            await conn.OpenAsync(ct);

            var orderId = UuidV7.NewGuid();
            var ordNum = $"ORD-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % 1_000_000:D6}";
            var taxLines = new List<Pinnacle.Domain.Tax.TaxCalculationLineInput>();

            await using (var insOrd = new NpgsqlCommand(
                "INSERT INTO public.pos_orders (order_id, outlet_id, order_number, channel, status) VALUES (@oid, @out, @num, @ch, 'OPEN');",
                conn))
            {
                insOrd.Parameters.AddWithValue("oid", orderId);
                insOrd.Parameters.AddWithValue("out", lic.OutletId);
                insOrd.Parameters.AddWithValue("num", ordNum);
                insOrd.Parameters.AddWithValue("ch", string.IsNullOrWhiteSpace(req.Channel) ? "DINE_IN" : req.Channel.Trim().ToUpperInvariant());
                await insOrd.ExecuteNonQueryAsync(ct);
            }

            foreach (var l in req.Lines)
            {
                var taxRule = new Pinnacle.Domain.Tax.TaxRuleGroup(
                    $"GST-{l.TaxRateBps / 100}",
                    false,
                    [new Pinnacle.Domain.Tax.TaxComponentRule("CGST", "CGST", l.TaxRateBps / 2), new Pinnacle.Domain.Tax.TaxComponentRule("SGST", "SGST", l.TaxRateBps - (l.TaxRateBps / 2))]);
                var lineDisc = (long)Math.Round(l.UnitPriceMinor * l.Quantity * (req.DiscountBps / 10_000m), MidpointRounding.AwayFromZero);
                taxLines.Add(new Pinnacle.Domain.Tax.TaxCalculationLineInput(l.ItemName, l.HsnSacCode, l.Quantity, l.UnitPriceMinor, lineDisc, false, taxRule));

                // Ensure synthetic menu category + item exist for FK integrity when fired via quick browser register
                var catId = Guid.NewGuid();
                var itemId = Guid.NewGuid();
                await using (var insCat = new NpgsqlCommand(
                    "INSERT INTO public.menu_categories (category_id, outlet_id, name_guest_lang, name_kitchen_lang) VALUES (@cid, @out, 'POS Register', 'POS Register');",
                    conn))
                {
                    insCat.Parameters.AddWithValue("cid", catId);
                    insCat.Parameters.AddWithValue("out", lic.OutletId);
                    await insCat.ExecuteNonQueryAsync(ct);
                }

                await using (var insItem = new NpgsqlCommand(
                    @"INSERT INTO public.menu_items (item_id, outlet_id, category_id, short_code, sku, name_guest_lang, name_kitchen_lang, dietary_type, tax_group_id, hsn_sac_code, kitchen_station_id, base_price_minor)
                      VALUES (@iid, @out, @cid, @sc, @sku, @nm, @nm, 'VEG', 'GST-5', @hsn, @st, @up);",
                    conn))
                {
                    insItem.Parameters.AddWithValue("iid", itemId);
                    insItem.Parameters.AddWithValue("out", lic.OutletId);
                    insItem.Parameters.AddWithValue("cid", catId);
                    insItem.Parameters.AddWithValue("sc", Guid.NewGuid().ToString("N")[..6].ToUpperInvariant());
                    insItem.Parameters.AddWithValue("sku", $"REG-{Guid.NewGuid():N}"[..12].ToUpperInvariant());
                    insItem.Parameters.AddWithValue("nm", l.ItemName);
                    insItem.Parameters.AddWithValue("hsn", l.HsnSacCode);
                    insItem.Parameters.AddWithValue("st", string.IsNullOrWhiteSpace(l.KitchenStation) ? "Main Kitchen" : l.KitchenStation);
                    insItem.Parameters.AddWithValue("up", l.UnitPriceMinor);
                    await insItem.ExecuteNonQueryAsync(ct);
                }

                await using (var insLine = new NpgsqlCommand(
                    @"INSERT INTO public.pos_order_lines (order_line_id, order_id, item_id, item_name_snapshot, quantity, unit_price_minor, tax_rate_bps, hsn_sac_code, modifier_snapshot_json, kitchen_station_id)
                      VALUES (@lid, @oid, @iid, @nm, @q, @up, @bps, @hsn, '[]'::jsonb, @st);",
                    conn))
                {
                    insLine.Parameters.AddWithValue("lid", UuidV7.NewGuid());
                    insLine.Parameters.AddWithValue("oid", orderId);
                    insLine.Parameters.AddWithValue("iid", itemId);
                    insLine.Parameters.AddWithValue("nm", l.ItemName);
                    insLine.Parameters.AddWithValue("q", l.Quantity);
                    insLine.Parameters.AddWithValue("up", l.UnitPriceMinor);
                    insLine.Parameters.AddWithValue("bps", l.TaxRateBps);
                    insLine.Parameters.AddWithValue("hsn", l.HsnSacCode);
                    insLine.Parameters.AddWithValue("st", string.IsNullOrWhiteSpace(l.KitchenStation) ? "Main Kitchen" : l.KitchenStation);
                    await insLine.ExecuteNonQueryAsync(ct);
                }
            }

            var kot = await pg.Pos.FireOrderKotIdempotentAsync(UuidV7.NewGuid(), lic.OutletId, orderId, ct);

            var b2b = string.IsNullOrWhiteSpace(req.B2bGstin)
                ? null
                : new B2bGstinDetails(req.B2bGstin.Trim().ToUpperInvariant(), req.B2bLegalName ?? "Corporate Buyer");
            var inv = await pg.Ledger.IssueClosedInvoiceAsync(new IssueInvoiceRequest(
                lic.TenantId, lic.OutletId, orderId, shiftId, actor!.UserId, actor.TerminalId ?? lic.OutletId,
                "INV", "IN-GST-DPDP", "INR", taxLines, b2b), ct);

            await using (var updOrd = new NpgsqlCommand(
                @"UPDATE public.pos_orders
                  SET subtotal_minor = @sub, tax_total_minor = @tax, grand_total_minor = @grand, status = 'CLOSED'
                  WHERE order_id = @oid;",
                conn))
            {
                updOrd.Parameters.AddWithValue("sub", inv.SubtotalMinor);
                updOrd.Parameters.AddWithValue("tax", inv.TaxTotalMinor);
                updOrd.Parameters.AddWithValue("grand", inv.GrandTotalMinor);
                updOrd.Parameters.AddWithValue("oid", orderId);
                await updOrd.ExecuteNonQueryAsync(ct);
            }

            var tenders = (req.Tenders is { Count: > 0 })
                ? req.Tenders.ToList()
                : [new SplitTenderAllocation(
                    string.IsNullOrWhiteSpace(req.TenderMode) ? "CASH" : req.TenderMode.Trim().ToUpperInvariant(),
                    inv.GrandTotalMinor,
                    $"LOC-{inv.InvoiceNumber}",
                    null,
                    req.KhataAccountId)];

            if (tenders.Sum(t => t.AmountMinor) != inv.GrandTotalMinor && tenders.Count == 1)
            {
                tenders[0] = tenders[0] with { AmountMinor = inv.GrandTotalMinor };
            }

            foreach (var t in tenders)
            {
                var mode = string.IsNullOrWhiteSpace(t.TenderMode) ? "CASH" : t.TenderMode.Trim().ToUpperInvariant();
                if (string.Equals(mode, "KHATA", StringComparison.OrdinalIgnoreCase))
                {
                    if (!t.KhataAccountId.HasValue || t.KhataAccountId.Value == Guid.Empty)
                    {
                        return Results.BadRequest(new { code = "KHATA_ACCOUNT_REQUIRED", message = "Select a Khata customer account before posting on credit." });
                    }
                    await pg.Khata.PostBillToKhataAsync(UuidV7.NewGuid(), lic.OutletId, t.KhataAccountId.Value, inv.InvoiceId, t.AmountMinor, actor!, DateTimeOffset.UtcNow, ct);
                }
                else
                {
                    await using var payCmd = new NpgsqlCommand(
                        @"INSERT INTO public.payments (payment_id, outlet_id, invoice_id, shift_id, tender_mode, amount_minor, gateway_reference)
                          VALUES (@pid, @oid, @iid, @sid, @tm, @amt, @gref);",
                        conn);
                    payCmd.Parameters.AddWithValue("pid", UuidV7.NewGuid());
                    payCmd.Parameters.AddWithValue("oid", lic.OutletId);
                    payCmd.Parameters.AddWithValue("iid", inv.InvoiceId);
                    payCmd.Parameters.AddWithValue("sid", shiftId);
                    payCmd.Parameters.AddWithValue("tm", mode);
                    payCmd.Parameters.AddWithValue("amt", t.AmountMinor);
                    payCmd.Parameters.AddWithValue("gref", $"LOC-{inv.InvoiceNumber}");
                    await payCmd.ExecuteNonQueryAsync(ct);
                }
            }

            return Results.Ok(new { orderId, orderNumber = ordNum, shiftId, kot, invoice = inv, tenders });
        });

        // Real cryptographically-verified provider webhook endpoint (provider secret NEVER supplied by client)
        app.MapPost("/api/local-pos/payments/webhooks/{providerId}", async (string providerId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var lic = licSync.GetStatusSnapshot();
            var gate = licSync.EvaluateAccess(PlatformModuleFlags.PaymentsDynamicQrEdc);
            if (!gate.Allowed) return Results.Json(new { code = gate.Code, message = gate.Message }, statusCode: gate.HttpStatus);

            var pg = ctx.RequestServices.GetService<OutletPgRegistry>();
            if (pg is null)
                return Results.Json(new { code = "OUTLET_PG_NOT_CONFIGURED" }, statusCode: 503);

            const int MaxWebhookBytes = 256 * 1024;
            if (ctx.Request.ContentLength > MaxWebhookBytes)
                return Results.Json(new { code = "WEBHOOK_PAYLOAD_TOO_LARGE" }, statusCode: 413);

            using var ms = new MemoryStream();
            var buffer = new byte[8192];
            int totalRead = 0;
            int bytesRead;
            while ((bytesRead = await ctx.Request.Body.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
            {
                totalRead += bytesRead;
                if (totalRead > MaxWebhookBytes)
                    return Results.Json(new { code = "WEBHOOK_PAYLOAD_TOO_LARGE" }, statusCode: 413);
                ms.Write(buffer, 0, bytesRead);
            }

            var rawBody = ms.ToArray();
            var sigHeader = ctx.Request.Headers["X-Pinnacle-Signature"].FirstOrDefault()
                ?? ctx.Request.Headers["X-Razorpay-Signature"].FirstOrDefault()
                ?? ctx.Request.Headers["X-Webhook-Signature"].FirstOrDefault()
                ?? ctx.Request.Headers["X-Signature"].FirstOrDefault();
            var eventIdHeader = ctx.Request.Headers["X-Webhook-Event-Id"].FirstOrDefault()
                ?? ctx.Request.Headers["X-Event-Id"].FirstOrDefault();
            long? tsHeader = long.TryParse(ctx.Request.Headers["X-Webhook-Timestamp"].FirstOrDefault(), out var tsVal) ? tsVal : null;
            var gwHint = ctx.Request.Headers["X-Gateway-Reference"].FirstOrDefault();

            try
            {
                var res = await pg.Payments.ProcessVerifiedProviderWebhookAsync(
                    new VerifiedProviderWebhookRequest(
                        providerId,
                        lic.TenantId,
                        lic.OutletId,
                        eventIdHeader,
                        sigHeader,
                        tsHeader,
                        rawBody,
                        DateTimeOffset.UtcNow,
                        gwHint),
                    ct);
                return Results.Ok(res);
            }
            catch (WebhookSecurityException ex)
            {
                return Results.Json(new { code = ex.ErrorCode, message = ex.Message }, statusCode: ex.HttpStatusCode);
            }
        });

        app.MapPost("/api/local-pos/payments/providers/{providerId}/webhook-config", async (string providerId, [FromBody] ConfigureProviderWebhookHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PaymentsDynamicQrEdc, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            if (auth.Actor!.Role != StaffRole.Owner)
                return Results.Json(new { code = "OWNER_ROLE_REQUIRED" }, statusCode: 403);

            try
            {
                var secretBytes = string.IsNullOrWhiteSpace(req.HmacSecretUtf8) ? null : Encoding.UTF8.GetBytes(req.HmacSecretUtf8);
                await auth.Pg!.Payments.ConfigureProviderWebhookAsync(
                    new ProviderWebhookConfigInput(
                        auth.Lic.OutletId,
                        providerId,
                        req.MerchantVpaOrMid,
                        req.SignatureScheme,
                        secretBytes,
                        req.Ed25519PublicKeyBase64,
                        req.ReplayWindowSeconds,
                        req.IsEnabled),
                    ct);
                return Results.Ok(new { configured = true, providerId = providerId.Trim().ToUpperInvariant(), req.SignatureScheme, req.ReplayWindowSeconds, req.IsEnabled });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { code = "INVALID_PROVIDER_CONFIG", message = ex.Message });
            }
        });

        app.MapGet("/api/local-pos/payments/webhooks/history", async ([FromQuery] Guid? terminalTxnId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PaymentsDynamicQrEdc, true, Permissions.OrderSettleInvoice, Permissions.ReportingView, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var history = await auth.Pg!.Payments.ListWebhookHistoryAsync(auth.Lic.OutletId, terminalTxnId, ct: ct);
            return Results.Ok(history);
        });

        // Development-only webhook simulator: NEVER registered in Production
        if (!app.Environment.IsProduction() &&
            (app.Environment.IsDevelopment() || string.Equals(Environment.GetEnvironmentVariable("PINNACLE_ENABLE_DEV_PAYMENT_SIMULATOR"), "true", StringComparison.OrdinalIgnoreCase)))
        {
            app.MapPost("/api/local-pos/payments/simulate-webhook", async ([FromBody] SimulateWebhookHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
            {
                var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PaymentsDynamicQrEdc, true, Permissions.OrderSettleInvoice, requestedOutletId: req.OutletId, ct: ct);
                if (!auth.Allowed) return auth.DenyResult!;
                var pg = auth.Pg!;
                var lic = auth.Lic;

                var secret = RandomNumberGenerator.GetBytes(32);
                var now = DateTimeOffset.UtcNow;
                var body = Encoding.UTF8.GetBytes($"{{\"event\":\"payment.captured\",\"txn\":\"{req.TerminalTxnId:D}\"}}");
                var sig = Pinnacle.Security.Webhooks.WebhookSignatureValidator.ComputeHmacSha256SignatureHeader(secret, now.ToUnixTimeSeconds(), body);
                var gwRef = $"{req.ProviderId}-{Guid.NewGuid():N}"[..18].ToUpperInvariant();
                var res = await pg.Payments.ProcessHmacWebhookAsync(
                    req.ProviderId, lic.OutletId, $"evt_{Guid.NewGuid():N}", secret, sig, body,
                    req.TerminalTxnId, gwRef, req.MaskedLast4, now, ct);
                return Results.Ok(res);
            });
        }

        app.MapPut("/api/local-pos/kot/policy", async ([FromBody] KotPolicyHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            if (auth.Actor!.Role is not (StaffRole.Owner or StaffRole.Manager))
                return Results.Json(new { code = "MANAGER_OR_OWNER_REQUIRED" }, statusCode: 403);

            await auth.Pg!.Pos.UpdateOutletKotResetPolicyAsync(auth.Lic.OutletId, req.KotResetHourLocal, req.OutletTimezone ?? "Asia/Kolkata", ct);
            return Results.Ok(new { updated = true, req.KotResetHourLocal, outletTimezone = req.OutletTimezone ?? "Asia/Kolkata" });
        });

        app.MapPost("/api/local-pos/payments/terminal-intent", async ([FromBody] InitiatePaymentIntentHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PaymentsDynamicQrEdc, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg!;
            var lic = auth.Lic;
            if (req.AmountMinor <= 0)
                return Results.BadRequest(new { code = "INVALID_AMOUNT", message = "Payment amount must be positive." });

            await using (var invConn = new NpgsqlConnection(pg.ConnectionString))
            {
                await invConn.OpenAsync(ct);
                await using var invCmd = new NpgsqlCommand("SELECT outlet_id FROM public.invoices WHERE invoice_id = @iid;", invConn);
                invCmd.Parameters.AddWithValue("iid", req.InvoiceId);
                var invOutletObj = await invCmd.ExecuteScalarAsync(ct);
                if (invOutletObj is null)
                    return Results.NotFound(new { code = "INVOICE_NOT_FOUND", message = "Target invoice not found on this outlet." });
                if ((Guid)invOutletObj != lic.OutletId)
                    return Results.Json(new { code = "CROSS_OUTLET_FORBIDDEN", message = "Invoice belongs to another outlet." }, statusCode: 403);
            }

            var forceAwaitWebhook = app.Environment.IsProduction()
                || req.ProviderId.Equals("MANUAL_DYNAMIC_UPI", StringComparison.OrdinalIgnoreCase)
                || req.AwaitWebhook;

            try
            {
                var intent = await pg.Payments.InitiateTerminalIntentWithQrAsync(
                    UuidV7.NewGuid(),
                    lic.OutletId,
                    req.InvoiceId,
                    req.ProviderId,
                    req.AmountMinor,
                    string.IsNullOrWhiteSpace(req.CurrencyCode) ? "INR" : req.CurrencyCode,
                    pg.TerminalRegistry,
                    req.ShiftId,
                    forceAwaitWebhook,
                    ct: ct);
                return Results.Ok(intent);
            }
            catch (InvalidOperationException ex)
            {
                return Results.Json(new { code = "PAYMENT_GATEWAY_ERROR", message = ex.Message }, statusCode: 400);
            }
        });

        app.MapGet("/api/local-pos/payments/terminal-intent/{terminalTxnId:guid}", async (Guid terminalTxnId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PaymentsDynamicQrEdc, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var intent = await auth.Pg!.Payments.GetTerminalIntentStatusAsync(auth.Lic.OutletId, terminalTxnId, ct);
            return intent is null ? Results.NotFound() : Results.Ok(intent);
        });

        app.MapPost("/api/local-pos/payments/offline-utr", async ([FromBody] OfflineUtrFallbackHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PaymentsDynamicQrEdc, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg!;
            var lic = auth.Lic;
            var actor = auth.Actor!;

            var effectiveShift = req.ShiftId ?? await ResolveOpenShiftIdAsync(pg.ConnectionString, lic.OutletId, ct);
            if (!effectiveShift.HasValue)
                return Results.BadRequest(new { code = "NO_OPEN_SHIFT" });

            try
            {
                var res = await pg.Payments.RecordOfflineUtrFallbackAsync(new OfflineUtrFallbackRequest(
                    UuidV7.NewGuid(),
                    lic.TenantId,
                    lic.OutletId,
                    req.TerminalTxnId,
                    effectiveShift.Value,
                    actor,
                    actor.TerminalId ?? lic.OutletId,
                    req.UtrReference,
                    req.Reason,
                    DateTimeOffset.UtcNow), ct);
                return Results.Ok(res);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { code = "OFFLINE_UTR_ERROR", message = ex.Message });
            }
        });

        app.MapGet("/api/local-pos/printers", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogRead, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var (printers, routes) = await auth.Pg!.Printers.ListPrintersAndRoutesAsync(auth.Lic.OutletId, ct);
            return Results.Ok(new { printers, routes });
        });

        app.MapPut("/api/local-pos/printers", async ([FromBody] UpsertPrinterHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var actor = auth.Actor!;
            if (actor.Role is not (StaffRole.Owner or StaffRole.Manager))
                return Results.Json(new { code = "MANAGER_OR_OWNER_REQUIRED" }, statusCode: 403);

            var saved = await auth.Pg!.Printers.UpsertPrinterAsync(
                auth.Lic.TenantId, auth.Lic.OutletId, actor.UserId, actor.TerminalId ?? auth.Lic.OutletId,
                new PrinterDeviceInput(req.PrinterId, req.FriendlyName, req.ConnectionType, req.IpAddress, req.Port, req.PaperWidthMm, req.PrinterProfile, req.IsEnabled), ct);
            return Results.Ok(saved);
        });

        app.MapPut("/api/local-pos/printers/routes", async ([FromBody] UpsertPrinterRouteHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var actor = auth.Actor!;
            if (actor.Role is not (StaffRole.Owner or StaffRole.Manager))
                return Results.Json(new { code = "MANAGER_OR_OWNER_REQUIRED" }, statusCode: 403);

            var saved = await auth.Pg!.Printers.UpsertStationRouteAsync(
                auth.Lic.TenantId, auth.Lic.OutletId, actor.UserId, actor.TerminalId ?? auth.Lic.OutletId,
                new StationPrinterRouteInput(req.RouteType, req.StationOrCounterKey, req.PrimaryPrinterId, req.FallbackPrinterId, req.Copies, req.AutoCut), ct);
            return Results.Ok(saved);
        });

        app.MapPost("/api/local-pos/printers/{printerId:guid}/test-print", async (Guid printerId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var outcome = await auth.Pg!.Printers.RunTestPrintAsync(auth.Lic.OutletId, printerId, auth.Lic.OutletName, simulateOnly: false, ct);
            return Results.Ok(outcome);
        });

        app.MapGet("/api/local-pos/reconciliation/summary", async ([FromQuery] Guid? shiftId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.ReportingView, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg!;
            var lic = auth.Lic;

            var chains = await pg.Ledger.VerifyAllSeriesHashChainsAsync(lic.OutletId, ct);
            var aging = await pg.Khata.GetAgingSummaryAsync(lic.OutletId, DateTimeOffset.UtcNow, ct);
            var targetShift = shiftId ?? await ResolveLatestShiftIdAsync(pg.ConnectionString, lic.OutletId, ct);
            ShiftRevenueAndDrawerReconciliation? recon = targetShift.HasValue
                ? await pg.Khata.ReconcileShiftAsync(lic.OutletId, targetShift.Value, 0L, ct)
                : null;
            var vouchers = targetShift.HasValue
                ? await pg.PettyCash.ListVouchersAsync(lic.OutletId, targetShift.Value, ct)
                : Array.Empty<PettyCashVoucherRecord>();

            return Results.Ok(new
            {
                outletId = lic.OutletId,
                targetShiftId = targetShift,
                shiftReconciliation = recon,
                khataAging = aging,
                pettyCashVouchers = vouchers,
                hashChainAllValid = chains.Values.All(c => c.IsValid),
                hashChainsBySeries = chains
            });
        });

        app.MapGet("/api/local-pos/reconciliation/export.csv", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            // License invariant: Emergency CSV export remains allowed cleanly even when grace expired / revoked,
            // strictly for authenticated Owner/Manager roles (Permissions.ReportingView).
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.ReportingView, checkLicense: false, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg!;
            var lic = auth.Lic;

            var sb = new StringBuilder("shift_id,status,opening_float_minor,cash_sales_minor,khata_cash_minor,cash_refunds_minor,petty_cash_minor,expected_cash_minor,counted_cash_minor,variance_minor,opened_at_utc,closed_at_utc\n");
            await using var conn = new NpgsqlConnection(pg.ConnectionString);
            await conn.OpenAsync(ct);
            await using var cmd = new NpgsqlCommand(
                @"SELECT shift_id, status, opening_float_minor, cash_sales_minor, khata_cash_collected_minor, cash_refunds_minor, petty_cash_payouts_minor, expected_cash_minor, counted_cash_minor, variance_minor, opened_at_utc, closed_at_utc
                  FROM public.register_shifts WHERE outlet_id = @oid ORDER BY opened_at_utc DESC LIMIT 100;",
                conn);
            cmd.Parameters.AddWithValue("oid", lic.OutletId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                sb.AppendLine(string.Join(',',
                    r.GetGuid(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4),
                    r.GetInt64(5), r.GetInt64(6), r.IsDBNull(7) ? 0 : r.GetInt64(7), r.IsDBNull(8) ? 0 : r.GetInt64(8),
                    r.IsDBNull(9) ? 0 : r.GetInt64(9), r.GetFieldValue<DateTimeOffset>(10).ToString("O"),
                    r.IsDBNull(11) ? "" : r.GetFieldValue<DateTimeOffset>(11).ToString("O")));
            }
            return Results.File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv; charset=utf-8", $"pinnacle-dayend-{DateTime.UtcNow:yyyyMMdd}.csv");
        });

        app.MapGet("/api/local-pos/khata/aging", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.Khata, true, Permissions.KhataRepayment, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var summary = await auth.Pg!.Khata.GetAgingSummaryAsync(auth.Lic.OutletId, DateTimeOffset.UtcNow, ct);
            var accounts = await auth.Pg.Khata.GetMaskedKhataAgingAccountsAsync(auth.Lic.OutletId, DateTimeOffset.UtcNow, ct);
            return Results.Ok(new { summary, accounts });
        });

        app.MapPost("/api/local-pos/khata/{accountId:guid}/repay", async (Guid accountId, [FromBody] KhataRepayHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.Khata, true, Permissions.KhataRepayment, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg!;
            var lic = auth.Lic;
            var actor = auth.Actor!;

            var shiftId = req.ShiftId ?? await ResolveOpenShiftIdAsync(pg.ConnectionString, lic.OutletId, ct);
            if (!shiftId.HasValue) return Results.BadRequest(new { code = "NO_OPEN_SHIFT" });

            var receipt = await pg.Khata.RecordRepaymentAsync(
                UuidV7.NewGuid(), lic.OutletId, accountId, shiftId.Value,
                req.TenderMode, req.AmountPaidMinor, actor, ct: ct);
            return Results.Ok(receipt);
        });

        app.MapPost("/api/local-pos/khata/unmask-phone", async ([FromBody] KhataUnmaskPhoneHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.Khata, true, Permissions.CustomerPiiReveal, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            try
            {
                var revealed = await auth.Pg!.Crm.RevealCustomerPiiAsync(auth.Lic.TenantId, auth.Lic.OutletId, req.CustomerId, auth.Actor!, req.ReasonCode, ct);
                return Results.Ok(revealed);
            }
            catch (UnauthorizedAccessException ex)
            {
                return Results.Json(new { code = "PII_REVEAL_FORBIDDEN", message = ex.Message }, statusCode: 403);
            }
        });

        app.MapGet("/api/local-pos/inventory/stock-items", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.InventoryBom, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var items = await auth.Pg!.StockCount.ListStockSnapshotAsync(auth.Lic.OutletId, ct);
            return Results.Ok(items);
        });

        app.MapPost("/api/local-pos/inventory/physical-counts", async ([FromBody] SubmitPhysicalCountHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.InventoryBom, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var actor = auth.Actor!;

            var summary = await auth.Pg!.StockCount.SubmitPhysicalStockCountAsync(new SubmitStockCountRequest(
                UuidV7.NewGuid(), auth.Lic.TenantId, auth.Lic.OutletId, actor, actor.TerminalId ?? auth.Lic.OutletId,
                req.Notes, DateTimeOffset.UtcNow, req.Lines), ct);
            return Results.Ok(summary);
        });

        app.MapGet("/api/local-pos/inventory/avt-variance", async ([FromQuery] DateTimeOffset? fromUtc, [FromQuery] DateTimeOffset? toUtc, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.InventoryBom, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var end = toUtc ?? DateTimeOffset.UtcNow;
            var start = fromUtc ?? end.AddDays(-7);
            var lines = await auth.Pg!.Inventory.ComputeAvTVarianceReportAsync(auth.Lic.OutletId, start, end, ct);
            return Results.Ok(new { fromUtc = start, toUtc = end, lines });
        });

        app.MapPost("/api/local-pos/terminal-blocks/lease", async ([FromBody] LeaseTerminalBlockHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.LanMultiTerminalFailover, true, Permissions.OrderSettleInvoice, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var actor = auth.Actor!;

            var blk = await auth.Pg!.TerminalBlocks.LeaseOrResumeOfflineBlockAsync(
                auth.Lic.OutletId,
                req.TerminalId ?? actor.TerminalId ?? Guid.NewGuid(),
                req.TerminalCode,
                actor.UserId,
                req.BlockSize ?? 50,
                ct: ct);
            return Results.Ok(blk);
        });

        app.MapGet("/api/local-pos/orders/recent", async ([FromQuery] int? limit, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.ReportingView, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var pg = auth.Pg!;
            var lic = auth.Lic;
            var take = Math.Clamp(limit ?? 25, 1, 100);

            await using var conn = new NpgsqlConnection(pg.ConnectionString);
            await conn.OpenAsync(ct);
            var list = new List<object>();
            await using var cmd = new NpgsqlCommand(
                @"SELECT i.invoice_id, i.invoice_number, i.order_id, o.order_number, o.channel,
                         i.subtotal_minor, i.discount_minor, i.tax_total_minor, i.grand_total_minor,
                         i.customer_b2b_gstin, i.customer_b2b_legal_name, i.issued_at_utc,
                         COALESCE((SELECT string_agg(DISTINCT p.tender_mode, ' + ') FROM public.payments p WHERE p.invoice_id = i.invoice_id), 'CASH') AS tender_summary
                  FROM public.invoices i
                  LEFT JOIN public.pos_orders o ON o.order_id = i.order_id
                  WHERE i.outlet_id = @oid
                  ORDER BY i.issued_at_utc DESC
                  LIMIT @lim;",
                conn);
            cmd.Parameters.AddWithValue("oid", lic.OutletId);
            cmd.Parameters.AddWithValue("lim", take);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new
                {
                    invoiceId = r.GetGuid(0),
                    invoiceNumber = r.GetString(1),
                    orderId = r.GetGuid(2),
                    orderNumber = r.IsDBNull(3) ? "" : r.GetString(3),
                    channel = r.IsDBNull(4) ? "COUNTER" : r.GetString(4),
                    subtotalMinor = r.GetInt64(5),
                    discountMinor = r.GetInt64(6),
                    taxTotalMinor = r.GetInt64(7),
                    grandTotalMinor = r.GetInt64(8),
                    b2bGstin = r.IsDBNull(9) ? null : r.GetString(9),
                    b2bLegalName = r.IsDBNull(10) ? null : r.GetString(10),
                    issuedAtUtc = r.GetFieldValue<DateTimeOffset>(11),
                    tenderSummary = r.GetString(12)
                });
            }
            return Results.Ok(list);
        });

        app.MapPost("/api/local-pos/khata/customers", async ([FromBody] CreateKhataCustomerHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.Khata, true, Permissions.KhataRepayment, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            if (string.IsNullOrWhiteSpace(req.CustomerName) || string.IsNullOrWhiteSpace(req.Phone))
                return Results.BadRequest(new { code = "CUSTOMER_NAME_AND_PHONE_REQUIRED" });

            var pg = auth.Pg!;
            var lic = auth.Lic;
            try
            {
                var customer = await pg.Crm.CreateOrUpdateCustomerAsync(lic.OutletId, req.CustomerName.Trim(), req.Phone.Trim(), ct: ct);
                var account = await pg.Khata.OpenAccountAsync(lic.OutletId, customer.CustomerId, Math.Max(0, req.CreditLimitMinor), Math.Clamp(req.PaymentTermsDays, 1, 180), ct);
                return Results.Ok(new { customer, account });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { code = "KHATA_CUSTOMER_ERROR", message = ex.Message });
            }
        });

        app.MapPost("/api/local-pos/inventory/stock-items", async ([FromBody] CreateStockItemHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.InventoryBom, true, Permissions.InventoryManage, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            if (string.IsNullOrWhiteSpace(req.Sku) || string.IsNullOrWhiteSpace(req.Name))
                return Results.BadRequest(new { code = "SKU_AND_NAME_REQUIRED" });

            var pg = auth.Pg!;
            var lic = auth.Lic;
            var normalizedSku = req.Sku.Trim().ToUpperInvariant();

            await using var conn = new NpgsqlConnection(pg.ConnectionString);
            await conn.OpenAsync(ct);
            await using var idCmd = new NpgsqlCommand("SELECT stock_item_id FROM public.stock_items WHERE outlet_id = @oid AND sku = @sku LIMIT 1;", conn);
            idCmd.Parameters.AddWithValue("oid", lic.OutletId);
            idCmd.Parameters.AddWithValue("sku", normalizedSku);
            var existingObj = await idCmd.ExecuteScalarAsync(ct);
            var isNewItem = existingObj is null || existingObj is DBNull;
            var effectiveId = isNewItem ? UuidV7.NewGuid() : (Guid)existingObj!;

            await pg.Inventory.UpsertStockItemAsync(
                lic.OutletId, effectiveId, normalizedSku, req.Name.Trim(),
                string.IsNullOrWhiteSpace(req.BaseUnit) ? "kg" : req.BaseUnit.Trim(),
                string.IsNullOrWhiteSpace(req.PurchaseUnit) ? "kg" : req.PurchaseUnit.Trim(),
                req.ConversionFactor <= 0 ? 1m : req.ConversionFactor,
                "FIFO", Math.Max(0, req.MinLevelQty), Math.Max(req.MinLevelQty, req.ParLevelQty), Math.Max(0, req.UnitCostMinor), req.IsPerishable, ct);

            if (isNewItem && req.InitialQty > 0)
            {
                await pg.Inventory.RecordStockIntakeAsync(
                    UuidV7.NewGuid(), lic.OutletId, effectiveId, "OPENING_STOCK",
                    req.InitialQty, Math.Max(0, req.UnitCostMinor), $"INIT-{DateTime.UtcNow:yyyyMMdd}", null, DateTimeOffset.UtcNow, ct);
            }

            return Results.Ok(new { stockItemId = effectiveId, sku = normalizedSku, name = req.Name.Trim(), initialQty = req.InitialQty, created = isNewItem });
        });

        app.MapPost("/api/local-pos/starter-pack", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, GuestQrHostEngine engine, CancellationToken ct) =>
        {
            var auth = await AuthorizePosRequestAsync(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, true, Permissions.CatalogWrite, ct: ct);
            if (!auth.Allowed) return auth.DenyResult!;
            var (addedMenu, totalMenu) = engine.SeedStarterHospitalityMenu();
            var dbSeed = await SeedStarterOutletDataAsync(auth.Pg!, auth.Lic, auth.Actor!, ct);
            return Results.Ok(new { addedMenuItems = addedMenu, totalMenuItems = totalMenu, starterPack = dbSeed });
        });
    }

    internal static async Task<object> SeedStarterOutletDataAsync(
        OutletPgRegistry pg,
        LocalLicensePersistedState lic,
        AuthorizationSubject actor,
        CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(pg.ConnectionString);
        await conn.OpenAsync(ct);

        Guid? openShiftId = await ResolveOpenShiftIdAsync(pg.ConnectionString, lic.OutletId, ct);
        bool createdShift = false;
        if (!openShiftId.HasValue)
        {
            openShiftId = await pg.Pos.OpenShiftAsync(lic.OutletId, actor.TerminalId ?? lic.OutletId, actor.UserId, 200_000L, ct);
            createdShift = true;
        }

        int createdTables = 0;
        var starterTables = new (string Code, string Zone, int Seats, string Shape)[]
        {
            ("T-01", "Main Hall", 4, "RECT"),
            ("T-02", "Main Hall", 4, "RECT"),
            ("T-03", "Main Hall", 2, "ROUND"),
            ("T-04", "AC Lounge", 6, "RECT"),
            ("T-05", "AC Lounge", 4, "RECT"),
            ("T-06", "AC Lounge", 8, "RECT"),
            ("T-07", "Patio", 4, "ROUND"),
            ("T-08", "Patio", 4, "ROUND")
        };
        foreach (var t in starterTables)
        {
            await using var cmd = new NpgsqlCommand(
                @"INSERT INTO public.dining_tables (table_id, outlet_id, table_code, floor_zone, seat_capacity, status, shape, target_turn_minutes)
                  VALUES (@tid, @oid, @code, @zone, @seats, 'VACANT', @shape, 45)
                  ON CONFLICT (outlet_id, table_code) DO NOTHING;",
                conn);
            cmd.Parameters.AddWithValue("tid", UuidV7.NewGuid());
            cmd.Parameters.AddWithValue("oid", lic.OutletId);
            cmd.Parameters.AddWithValue("code", t.Code);
            cmd.Parameters.AddWithValue("zone", t.Zone);
            cmd.Parameters.AddWithValue("seats", t.Seats);
            cmd.Parameters.AddWithValue("shape", t.Shape);
            createdTables += await cmd.ExecuteNonQueryAsync(ct);
        }

        int createdStock = 0;
        await using (var chkStk = new NpgsqlCommand("SELECT COUNT(*)::int FROM public.stock_items WHERE outlet_id = @oid;", conn))
        {
            chkStk.Parameters.AddWithValue("oid", lic.OutletId);
            if (Convert.ToInt32(await chkStk.ExecuteScalarAsync(ct) ?? 0) == 0)
            {
                var stockDefs = new (string Sku, string Name, string Unit, decimal MinQty, decimal ParQty, long CostMinor, decimal InitQty, bool Perishable)[]
                {
                    ("ING-101", "Paneer Fresh (kg)", "kg", 5m, 25m, 32000, 18.5m, true),
                    ("ING-104", "Cooking Cream (L)", "L", 8m, 20m, 21000, 6.0m, true),
                    ("ING-108", "Aged Basmati Rice (kg)", "kg", 15m, 60m, 11500, 42.0m, false),
                    ("ING-110", "Cultured Butter Block (kg)", "kg", 4m, 15m, 48000, 9.0m, true),
                    ("ING-112", "Single Malt Whisky 750ml", "btl", 3m, 12m, 280000, 8.0m, false)
                };
                foreach (var s in stockDefs)
                {
                    var sid = UuidV7.NewGuid();
                    await pg.Inventory.UpsertStockItemAsync(lic.OutletId, sid, s.Sku, s.Name, s.Unit, s.Unit, 1m, "FIFO", s.MinQty, s.ParQty, s.CostMinor, s.Perishable, ct);
                    await pg.Inventory.RecordStockIntakeAsync(UuidV7.NewGuid(), lic.OutletId, sid, "OPENING_STOCK", s.InitQty, s.CostMinor, $"SEED-{s.Sku}", null, DateTimeOffset.UtcNow, ct);
                    createdStock++;
                }

                // Seed 1 default 750ml bottle for Dip Variance tracker
                await using var whiskIdCmd = new NpgsqlCommand("SELECT stock_item_id FROM public.stock_items WHERE outlet_id = @oid AND sku = 'ING-112' LIMIT 1;", conn);
                whiskIdCmd.Parameters.AddWithValue("oid", lic.OutletId);
                if (await whiskIdCmd.ExecuteScalarAsync(ct) is Guid whiskId)
                {
                    await pg.BarAndCatering.AddLiquorBottleIntakeAsync(lic.OutletId, whiskId, "BTL-SEED-001", 750, null, null, ct);
                }
            }
        }

        int createdPrinters = 0;
        var (existingPrinters, _) = await pg.Printers.ListPrintersAndRoutesAsync(lic.OutletId, ct);
        if (existingPrinters.Count == 0)
        {
            var actorDevId = actor.TerminalId ?? lic.OutletId;
            var mainPrinter = await pg.Printers.UpsertPrinterAsync(
                lic.TenantId, lic.OutletId, actor.UserId, actorDevId,
                new PrinterDeviceInput(null, "Front Counter 80mm Thermal", "LAN_TCP_9100", "127.0.0.1", 9100, 80, "EPSON_ESC_POS", true), ct);
            var kitPrinter = await pg.Printers.UpsertPrinterAsync(
                lic.TenantId, lic.OutletId, actor.UserId, actorDevId,
                new PrinterDeviceInput(null, "Main Kitchen KOT 80mm", "LAN_TCP_9100", "127.0.0.1", 9101, 80, "EPSON_ESC_POS", true), ct);
            await pg.Printers.UpsertStationRouteAsync(lic.TenantId, lic.OutletId, actor.UserId, actorDevId,
                new StationPrinterRouteInput("BILLING_COUNTER", "COUNTER", mainPrinter.PrinterId, null, 1, true), ct);
            await pg.Printers.UpsertStationRouteAsync(lic.TenantId, lic.OutletId, actor.UserId, actorDevId,
                new StationPrinterRouteInput("KDS_KOT_STATION", "Main Kitchen", kitPrinter.PrinterId, mainPrinter.PrinterId, 1, true), ct);
            await pg.Printers.UpsertStationRouteAsync(lic.TenantId, lic.OutletId, actor.UserId, actorDevId,
                new StationPrinterRouteInput("KDS_KOT_STATION", "Tandoor", kitPrinter.PrinterId, mainPrinter.PrinterId, 1, true), ct);
            createdPrinters = 2;
        }

        int createdKhata = 0;
        var existingKhata = await pg.Khata.GetMaskedKhataAgingAccountsAsync(lic.OutletId, DateTimeOffset.UtcNow, ct);
        if (existingKhata.Count == 0)
        {
            var cust = await pg.Crm.CreateOrUpdateCustomerAsync(lic.OutletId, "Apex Corporate Hospitality Account", "+919900001001", ct: ct);
            await pg.Khata.OpenAccountAsync(lic.OutletId, cust.CustomerId, 5_000_000L, 30, ct);
            createdKhata = 1;
        }

        return new
        {
            openShiftId,
            createdShift,
            createdTables,
            createdStockItems = createdStock,
            createdPrinters,
            createdKhataAccounts = createdKhata
        };
    }

    internal sealed record LocalPosAuthContext(
        bool Allowed,
        OutletPgRegistry? Pg,
        LocalLicensePersistedState Lic,
        AuthorizationSubject? Actor,
        IResult? DenyResult);

    internal static string? ExtractOperatorToken(HttpContext ctx)
    {
        var opToken = ctx.Request.Headers["x-pinnacle-operator-token"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(opToken))
        {
            return opToken.Trim();
        }

        var authHeader = ctx.Request.Headers["Authorization"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(authHeader) && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return authHeader["Bearer ".Length..].Trim();
        }

        return null;
    }

    internal static bool IsConstantTimePinMatch(string? suppliedPin, string? configuredPin)
    {
        if (string.IsNullOrWhiteSpace(configuredPin) || string.IsNullOrWhiteSpace(suppliedPin))
        {
            return false;
        }

        var expectedBytes = Encoding.UTF8.GetBytes(configuredPin.Trim());
        var actualBytes = Encoding.UTF8.GetBytes(suppliedPin.Trim());
        return expectedBytes.Length == actualBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }

    internal static async Task<LocalPosAuthContext> AuthorizePosRequestAsync(
        HttpContext ctx,
        LocalLicenseAndSyncEngine licSync,
        string? ownerMenuPin,
        string requiredModule,
        bool requireStaffSubject = true,
        string? requiredPermission = null,
        string? alternatePermission = null,
        bool checkLicense = true,
        bool requirePg = true,
        Guid? requestedOutletId = null,
        Guid? requestedTenantId = null,
        CancellationToken ct = default)
    {
        var lic = licSync.GetStatusSnapshot();
        var pg = ctx.RequestServices.GetService<OutletPgRegistry>();
        var tokenAuth = ctx.RequestServices.GetService<LocalHubTokenAuthority>();
        AuthorizationSubject? actor = null;

        if (requireStaffSubject)
        {
            var rawToken = ExtractOperatorToken(ctx);
            if (!string.IsNullOrWhiteSpace(rawToken))
            {
                var tokenCheck = pg is not null
                    ? await pg.Operators.ValidateOperatorTokenAsync(rawToken, lic.TenantId, lic.OutletId, null, DateTimeOffset.UtcNow, ct)
                    : tokenAuth is not null
                        ? tokenAuth.ValidateToken(rawToken, lic.TenantId, lic.OutletId, null, DateTimeOffset.UtcNow)
                        : new OperatorTokenValidationResult(false, 401, "OPERATOR_AUTH_REQUIRED", "Cryptographic token authority unavailable.", null);

                if (!tokenCheck.IsValid || tokenCheck.Subject is null)
                {
                    return new LocalPosAuthContext(false, pg, lic, null,
                        Results.Json(new { code = tokenCheck.ErrorCode, message = tokenCheck.Message }, statusCode: tokenCheck.HttpStatusCode));
                }

                actor = tokenCheck.Subject;
            }
            else
            {
                var pin = ctx.Request.Headers["X-Owner-Pin"].FirstOrDefault();
                if (IsConstantTimePinMatch(pin, ownerMenuPin))
                {
                    actor = new AuthorizationSubject(
                        RbacPolicyEngine.StaffAudience,
                        lic.TenantId,
                        lic.TenantId,
                        StaffRole.Owner,
                        new HashSet<Guid> { lic.OutletId },
                        new HashSet<string>(),
                        TerminalId: lic.OutletId);
                }
                else
                {
                    return new LocalPosAuthContext(false, pg, lic, null,
                        Results.Json(new { code = "OPERATOR_AUTH_REQUIRED", message = "Sign in with a valid cryptographic Operator token or configured Owner PIN." }, statusCode: 401));
                }
            }

            if (requestedTenantId.HasValue && requestedTenantId.Value != Guid.Empty && requestedTenantId.Value != actor.TenantId)
            {
                return new LocalPosAuthContext(false, pg, lic, actor,
                    Results.Json(new { code = "CROSS_TENANT_FORBIDDEN", message = "Request tenant does not match authenticated session." }, statusCode: 403));
            }

            if ((ctx.Request.Query.TryGetValue("tenantId", out var qTenantRaw) || ctx.Request.Headers.TryGetValue("X-Tenant-Id", out qTenantRaw))
                && Guid.TryParse(qTenantRaw.FirstOrDefault(), out var qTenantId)
                && qTenantId != Guid.Empty
                && (qTenantId != actor.TenantId || qTenantId != lic.TenantId))
            {
                return new LocalPosAuthContext(false, pg, lic, actor,
                    Results.Json(new { code = "CROSS_TENANT_FORBIDDEN", message = "Requested tenant parameter does not match authenticated session." }, statusCode: 403));
            }

            if (requestedOutletId.HasValue && requestedOutletId.Value != Guid.Empty &&
                (!actor.AssignedOutletIds.Contains(requestedOutletId.Value) || requestedOutletId.Value != lic.OutletId))
            {
                return new LocalPosAuthContext(false, pg, lic, actor,
                    Results.Json(new { code = "CROSS_OUTLET_FORBIDDEN", message = "Authenticated staff member cannot access another outlet." }, statusCode: 403));
            }

            if ((ctx.Request.Query.TryGetValue("outletId", out var qOutletRaw) || ctx.Request.Headers.TryGetValue("X-Outlet-Id", out qOutletRaw))
                && Guid.TryParse(qOutletRaw.FirstOrDefault(), out var qOutletId)
                && qOutletId != Guid.Empty
                && (!actor.AssignedOutletIds.Contains(qOutletId) || qOutletId != lic.OutletId))
            {
                return new LocalPosAuthContext(false, pg, lic, actor,
                    Results.Json(new { code = "CROSS_OUTLET_FORBIDDEN", message = "Authenticated staff member cannot access another outlet via request parameters." }, statusCode: 403));
            }

            if (!string.IsNullOrWhiteSpace(requiredPermission))
            {
                var dec = RbacPolicyEngine.Evaluate(actor, lic.OutletId, requiredPermission, DateTimeOffset.UtcNow);
                if (!dec.Allowed && !string.IsNullOrWhiteSpace(alternatePermission))
                {
                    dec = RbacPolicyEngine.Evaluate(actor, lic.OutletId, alternatePermission, DateTimeOffset.UtcNow);
                }

                if (!dec.Allowed)
                {
                    return new LocalPosAuthContext(false, pg, lic, actor,
                        Results.Json(new { code = dec.DenialCode, message = dec.Message }, statusCode: 403));
                }
            }
        }

        if (checkLicense)
        {
            var gate = licSync.EvaluateAccess(requiredModule);
            if (!gate.Allowed)
            {
                return new LocalPosAuthContext(false, pg, lic, actor,
                    Results.Json(new { code = gate.Code, message = gate.Message, licenseStatus = lic.LicenseStatus }, statusCode: gate.HttpStatus));
            }
        }

        if (requirePg && pg is null)
        {
            return new LocalPosAuthContext(false, null, lic, actor,
                Results.Json(new { code = "OUTLET_PG_NOT_CONFIGURED", message = "Local store PostgreSQL connection (PINNACLE_OUTLET_PG_CONN) is not active." }, statusCode: 503));
        }

        return new LocalPosAuthContext(true, pg, lic, actor, null);
    }

    internal static async Task<Guid?> ResolveOpenShiftIdAsync(string connStr, Guid outletId, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(connStr);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT shift_id FROM public.register_shifts WHERE outlet_id = @oid AND status = 'OPEN' ORDER BY opened_at_utc DESC LIMIT 1;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        return await cmd.ExecuteScalarAsync(ct) as Guid?;
    }

    private static async Task<Guid?> ResolveLatestShiftIdAsync(string connStr, Guid outletId, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(connStr);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT shift_id FROM public.register_shifts WHERE outlet_id = @oid ORDER BY opened_at_utc DESC LIMIT 1;",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        return await cmd.ExecuteScalarAsync(ct) as Guid?;
    }
}
