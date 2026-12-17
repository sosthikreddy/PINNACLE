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
public sealed record SimulateWebhookHttpRequest(Guid OutletId, Guid TerminalTxnId, string ProviderId, string? MaskedLast4);
public sealed record LocalOrderCreateKotHttpRequest(Guid? OrderId, string? TableLabel, string Channel, IReadOnlyList<LocalOrderLineSimpleInput> Lines, int DiscountBps = 0, string? B2bGstin = null, string? B2bLegalName = null);
public sealed record LocalOrderLineSimpleInput(string ItemName, long UnitPriceMinor, int Quantity, string KitchenStation, int TaxRateBps = 500, string HsnSacCode = "996331");
public sealed record UpsertPrinterHttpRequest(Guid? PrinterId, string FriendlyName, string ConnectionType, string IpAddress, int Port, int PaperWidthMm, string PrinterProfile, bool IsEnabled);
public sealed record UpsertPrinterRouteHttpRequest(string RouteType, string StationOrCounterKey, Guid PrimaryPrinterId, Guid? FallbackPrinterId, int Copies, bool AutoCut);
public sealed record KhataRepayHttpRequest(Guid? ShiftId, string TenderMode, long AmountPaidMinor);
public sealed record KhataUnmaskPhoneHttpRequest(Guid CustomerId, string ReasonCode);
public sealed record SubmitPhysicalCountHttpRequest(string? Notes, IReadOnlyList<StockCountLineInput> Lines);
public sealed record LeaseTerminalBlockHttpRequest(Guid? TerminalId, string TerminalCode, int? BlockSize);

public static class LocalPosPhase1Endpoints
{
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

        public OutletPgRegistry(string connectionString, string dataDir)
        {
            ConnectionString = connectionString;
            var hmacKey = LoadOrCreateSecret(Path.Combine(dataDir, "outlet-secret.bin"), 32);
            var pepper = SHA256.HashData(Encoding.UTF8.GetBytes($"pepper:{Convert.ToHexString(hmacKey)}"));
            var piiKey = SHA256.HashData(Encoding.UTF8.GetBytes($"pii:{Convert.ToHexString(hmacKey)}"));

            Ledger = new InvoiceLedgerService(connectionString);
            Pos = new PosOrderLifecycleService(connectionString, Ledger);
            Payments = new PaymentWebhookService(connectionString);
            TerminalRegistry = PaymentTerminalRegistry.CreateDefaultWithTransport(
                Environment.GetEnvironmentVariable("PINNACLE_UPI_VPA") ?? "pinnacle@okaxis",
                Environment.GetEnvironmentVariable("PINNACLE_MERCHANT_NAME") ?? "PINNACLE Restaurant");
            PettyCash = new PettyCashService(connectionString);
            Khata = new KhataLedgerService(connectionString);
            Crm = new CustomerCrmAndLoyaltyService(connectionString, pepper, piiKey);
            Inventory = new InventoryBomService(connectionString);
            StockCount = new StockCountService(connectionString);
            Printers = new PrinterStationService(connectionString);
            Operators = new StaffOperatorService(connectionString, hmacKey);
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
            var lic = licSync.GetStatusSnapshot();
            var pg = ctx.RequestServices.GetService<OutletPgRegistry>();
            if (pg is null)
            {
                return Results.Ok(new
                {
                    pgConfigured = false,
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

                return Results.Ok(new
                {
                    pgConfigured = true,
                    license = lic,
                    activeShift = activeShiftId.HasValue ? new { shiftId = activeShiftId.Value, openingFloatMinor = openingFloat, openedAtUtc = openedAt } : null,
                    todayBusinessDate = bdate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    todayKotCount = kotSeq,
                    kotResetHourLocal = kotResetHour,
                    outletTimezone = tz
                });
            }
            catch (Exception ex)
            {
                return Results.Ok(new { pgConfigured = false, pgError = ex.Message, license = lic });
            }
        });

        app.MapPost("/api/local-pos/auth/switch-operator", async ([FromBody] OperatorSwitchHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.StaffPinNfcSwitch, requireStaffSubject: false, out var pg, out var lic, out _, out var err))
                return err!;

            try
            {
                var termId = req.TerminalId ?? lic.OutletId;
                OperatorSwitchResult switched;
                if (!string.IsNullOrWhiteSpace(req.NfcBadgeUid))
                {
                    switched = await pg!.Operators.SwitchOperatorByNfcBadgeAsync(lic.TenantId, lic.OutletId, termId, req.NfcBadgeUid, DateTimeOffset.UtcNow, ct);
                }
                else if (req.UserId.HasValue)
                {
                    switched = await pg!.Operators.VerifyOperatorPinForUserAsync(lic.TenantId, lic.OutletId, req.UserId.Value, termId, req.Pin ?? string.Empty, DateTimeOffset.UtcNow, ct);
                }
                else
                {
                    switched = await pg!.Operators.SwitchOperatorByPinAsync(lic.TenantId, lic.OutletId, termId, req.Pin ?? string.Empty, DateTimeOffset.UtcNow, ct);
                }

                return Results.Ok(switched);
            }
            catch (UnauthorizedAccessException ex)
            {
                return Results.Json(new { code = "OPERATOR_AUTH_FAILED", message = ex.Message }, statusCode: 401);
            }
        });

        app.MapGet("/api/local-pos/staff/operators", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.StaffPinNfcSwitch, requireStaffSubject: true, out var pg, out var lic, out var actor, out var err))
                return err!;
            if (actor!.Role is not (StaffRole.Owner or StaffRole.Manager))
                return Results.Json(new { code = "MANAGER_OR_OWNER_REQUIRED" }, statusCode: 403);

            var operators = await pg!.Operators.ListOperatorsAsync(lic.OutletId, ct);
            return Results.Ok(operators);
        });

        app.MapPost("/api/local-pos/staff/operators", async ([FromBody] EnrollOperatorHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.StaffPinNfcSwitch, requireStaffSubject: true, out var pg, out var lic, out var actor, out var err))
                return err!;
            if (actor!.Role is not (StaffRole.Owner or StaffRole.Manager))
                return Results.Json(new { code = "MANAGER_OR_OWNER_REQUIRED" }, statusCode: 403);
            if (!Enum.TryParse<StaffRole>(req.Role, true, out var targetRole))
                return Results.BadRequest(new { code = "INVALID_STAFF_ROLE" });

            var saved = await pg!.Operators.EnrollOrUpdateOperatorAsync(
                lic.TenantId, lic.OutletId, actor.UserId, actor.TerminalId ?? lic.OutletId,
                req.UserId, req.FullName, targetRole, req.Pin, req.NfcBadgeUid, req.MaxDiscountBps, req.MaxRefundMinor, ct);
            return Results.Ok(saved);
        });

        app.MapGet("/api/local-pos/shifts/current", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, requireStaffSubject: true, out var pg, out var lic, out _, out var err))
                return err!;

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
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, requireStaffSubject: true, out var pg, out var lic, out var actor, out var err))
                return err!;
            var shiftId = await pg!.Pos.OpenShiftAsync(lic.OutletId, req.TerminalId ?? actor!.TerminalId ?? lic.OutletId, actor!.UserId, req.OpeningFloatMinor, ct);
            return Results.Ok(new { shiftId, outletId = lic.OutletId, openingFloatMinor = req.OpeningFloatMinor, status = "OPEN" });
        });

        app.MapPost("/api/local-pos/shifts/{shiftId:guid}/blind-close", async (Guid shiftId, [FromBody] BlindCloseShiftHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, requireStaffSubject: true, out var pg, out var lic, out var actor, out var err))
                return err!;
            var dec = RbacPolicyEngine.Evaluate(actor!, lic.OutletId, Permissions.ShiftOpenClose, DateTimeOffset.UtcNow);
            if (!dec.Allowed) return Results.Json(new { code = dec.DenialCode, message = dec.Message }, statusCode: 403);

            var closed = await pg!.Pos.BlindCloseShiftAsync(shiftId, req.CountedCashMinor, ct);
            return Results.Ok(closed);
        });

        app.MapGet("/api/local-pos/petty-cash", async ([FromQuery] Guid? shiftId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PettyCashVouchers, requireStaffSubject: true, out var pg, out var lic, out _, out var err))
                return err!;
            var items = await pg!.PettyCash.ListVouchersAsync(lic.OutletId, shiftId, ct);
            return Results.Ok(items);
        });

        app.MapPost("/api/local-pos/petty-cash", async ([FromBody] IssuePettyCashHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PettyCashVouchers, requireStaffSubject: true, out var pg, out var lic, out var actor, out var err))
                return err!;

            var effectiveShiftId = req.ShiftId ?? await ResolveOpenShiftIdAsync(pg!.ConnectionString, lic.OutletId, ct);
            if (!effectiveShiftId.HasValue)
                return Results.BadRequest(new { code = "NO_OPEN_SHIFT", message = "Open a register shift before issuing a petty cash payout." });

            var subject = actor!;
            Guid? approverId = actor!.Role is StaffRole.Owner or StaffRole.Manager ? actor.UserId : null;
            if (!string.IsNullOrWhiteSpace(req.ManagerOverridePin))
            {
                try
                {
                    var mgr = await pg!.Operators.SwitchOperatorByPinAsync(lic.TenantId, lic.OutletId, actor.TerminalId ?? lic.OutletId, req.ManagerOverridePin, DateTimeOffset.UtcNow, ct);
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
                var voucher = await pg!.PettyCash.IssueVoucherAsync(new IssuePettyCashVoucherRequest(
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
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, requireStaffSubject: true, out var pg, out var lic, out _, out var err))
                return err!;
            var list = await pg!.Pos.ListKitchenTicketsForOutletAsync(lic.OutletId, ct: ct);
            return Results.Ok(list);
        });

        app.MapPost("/api/local-pos/orders/create-kot-and-invoice", async ([FromBody] LocalOrderCreateKotHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, requireStaffSubject: true, out var pg, out var lic, out var actor, out var err))
                return err!;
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

            return Results.Ok(new { orderId, orderNumber = ordNum, shiftId, kot, invoice = inv });
        });

        app.MapPost("/api/local-pos/payments/simulate-webhook", async ([FromBody] SimulateWebhookHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PaymentsDynamicQrEdc, requireStaffSubject: true, out var pg, out var lic, out _, out var err))
                return err!;

            var secret = RandomNumberGenerator.GetBytes(32);
            var now = DateTimeOffset.UtcNow;
            var body = Encoding.UTF8.GetBytes($"{{\"event\":\"payment.captured\",\"txn\":\"{req.TerminalTxnId:D}\"}}");
            var sig = Pinnacle.Security.Webhooks.WebhookSignatureValidator.ComputeHmacSha256SignatureHeader(secret, now.ToUnixTimeSeconds(), body);
            var gwRef = $"{req.ProviderId}-{Guid.NewGuid():N}"[..18].ToUpperInvariant();
            var res = await pg!.Payments.ProcessHmacWebhookAsync(
                req.ProviderId, lic.OutletId, $"evt_{Guid.NewGuid():N}", secret, sig, body,
                req.TerminalTxnId, gwRef, req.MaskedLast4, now, ct);
            return Results.Ok(res);
        });

        app.MapPut("/api/local-pos/kot/policy", async ([FromBody] KotPolicyHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, requireStaffSubject: true, out var pg, out var lic, out var actor, out var err))
                return err!;
            if (actor!.Role is not (StaffRole.Owner or StaffRole.Manager))
                return Results.Json(new { code = "MANAGER_OR_OWNER_REQUIRED" }, statusCode: 403);

            await pg!.Pos.UpdateOutletKotResetPolicyAsync(lic.OutletId, req.KotResetHourLocal, req.OutletTimezone ?? "Asia/Kolkata", ct);
            return Results.Ok(new { updated = true, req.KotResetHourLocal, outletTimezone = req.OutletTimezone ?? "Asia/Kolkata" });
        });

        app.MapPost("/api/local-pos/payments/terminal-intent", async ([FromBody] InitiatePaymentIntentHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PaymentsDynamicQrEdc, requireStaffSubject: true, out var pg, out var lic, out _, out var err))
                return err!;

            var intent = await pg!.Payments.InitiateTerminalIntentWithQrAsync(
                UuidV7.NewGuid(),
                lic.OutletId,
                req.InvoiceId,
                req.ProviderId,
                req.AmountMinor,
                string.IsNullOrWhiteSpace(req.CurrencyCode) ? "INR" : req.CurrencyCode,
                pg.TerminalRegistry,
                req.ShiftId,
                req.AwaitWebhook,
                ct: ct);
            return Results.Ok(intent);
        });

        app.MapGet("/api/local-pos/payments/terminal-intent/{terminalTxnId:guid}", async (Guid terminalTxnId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PaymentsDynamicQrEdc, requireStaffSubject: true, out var pg, out var lic, out _, out var err))
                return err!;
            var intent = await pg!.Payments.GetTerminalIntentStatusAsync(lic.OutletId, terminalTxnId, ct);
            return intent is null ? Results.NotFound() : Results.Ok(intent);
        });

        app.MapPost("/api/local-pos/payments/offline-utr", async ([FromBody] OfflineUtrFallbackHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PaymentsDynamicQrEdc, requireStaffSubject: true, out var pg, out var lic, out var actor, out var err))
                return err!;

            var effectiveShift = req.ShiftId ?? await ResolveOpenShiftIdAsync(pg!.ConnectionString, lic.OutletId, ct);
            if (!effectiveShift.HasValue)
                return Results.BadRequest(new { code = "NO_OPEN_SHIFT" });

            try
            {
                var res = await pg!.Payments.RecordOfflineUtrFallbackAsync(new OfflineUtrFallbackRequest(
                    UuidV7.NewGuid(),
                    lic.TenantId,
                    lic.OutletId,
                    req.TerminalTxnId,
                    effectiveShift.Value,
                    actor!,
                    actor!.TerminalId ?? lic.OutletId,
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
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, requireStaffSubject: true, out var pg, out var lic, out _, out var err))
                return err!;
            var (printers, routes) = await pg!.Printers.ListPrintersAndRoutesAsync(lic.OutletId, ct);
            return Results.Ok(new { printers, routes });
        });

        app.MapPut("/api/local-pos/printers", async ([FromBody] UpsertPrinterHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, requireStaffSubject: true, out var pg, out var lic, out var actor, out var err))
                return err!;
            if (actor!.Role is not (StaffRole.Owner or StaffRole.Manager))
                return Results.Json(new { code = "MANAGER_OR_OWNER_REQUIRED" }, statusCode: 403);

            var saved = await pg!.Printers.UpsertPrinterAsync(
                lic.TenantId, lic.OutletId, actor.UserId, actor.TerminalId ?? lic.OutletId,
                new PrinterDeviceInput(req.PrinterId, req.FriendlyName, req.ConnectionType, req.IpAddress, req.Port, req.PaperWidthMm, req.PrinterProfile, req.IsEnabled), ct);
            return Results.Ok(saved);
        });

        app.MapPut("/api/local-pos/printers/routes", async ([FromBody] UpsertPrinterRouteHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, requireStaffSubject: true, out var pg, out var lic, out var actor, out var err))
                return err!;
            if (actor!.Role is not (StaffRole.Owner or StaffRole.Manager))
                return Results.Json(new { code = "MANAGER_OR_OWNER_REQUIRED" }, statusCode: 403);

            var saved = await pg!.Printers.UpsertStationRouteAsync(
                lic.TenantId, lic.OutletId, actor.UserId, actor.TerminalId ?? lic.OutletId,
                new StationPrinterRouteInput(req.RouteType, req.StationOrCounterKey, req.PrimaryPrinterId, req.FallbackPrinterId, req.Copies, req.AutoCut), ct);
            return Results.Ok(saved);
        });

        app.MapPost("/api/local-pos/printers/{printerId:guid}/test-print", async (Guid printerId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, requireStaffSubject: true, out var pg, out var lic, out _, out var err))
                return err!;
            var outcome = await pg!.Printers.RunTestPrintAsync(lic.OutletId, printerId, lic.OutletName, simulateOnly: false, ct);
            return Results.Ok(outcome);
        });

        app.MapGet("/api/local-pos/reconciliation/summary", async ([FromQuery] Guid? shiftId, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.PosCore, requireStaffSubject: true, out var pg, out var lic, out _, out var err))
                return err!;

            var chains = await pg!.Ledger.VerifyAllSeriesHashChainsAsync(lic.OutletId, ct);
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
            // License invariant: Emergency CSV export remains allowed cleanly even when grace expired / revoked
            var pg = ctx.RequestServices.GetService<OutletPgRegistry>();
            if (pg is null) return Results.Json(new { code = "OUTLET_PG_NOT_CONFIGURED" }, statusCode: 503);

            var lic = licSync.GetStatusSnapshot();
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
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.Khata, requireStaffSubject: true, out var pg, out var lic, out _, out var err))
                return err!;
            var summary = await pg!.Khata.GetAgingSummaryAsync(lic.OutletId, DateTimeOffset.UtcNow, ct);
            var accounts = await pg.Khata.GetMaskedKhataAgingAccountsAsync(lic.OutletId, DateTimeOffset.UtcNow, ct);
            return Results.Ok(new { summary, accounts });
        });

        app.MapPost("/api/local-pos/khata/{accountId:guid}/repay", async (Guid accountId, [FromBody] KhataRepayHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.Khata, requireStaffSubject: true, out var pg, out var lic, out var actor, out var err))
                return err!;

            var shiftId = req.ShiftId ?? await ResolveOpenShiftIdAsync(pg!.ConnectionString, lic.OutletId, ct);
            if (!shiftId.HasValue) return Results.BadRequest(new { code = "NO_OPEN_SHIFT" });

            var receipt = await pg!.Khata.RecordRepaymentAsync(
                UuidV7.NewGuid(), lic.OutletId, accountId, shiftId.Value,
                req.TenderMode, req.AmountPaidMinor, actor!, ct: ct);
            return Results.Ok(receipt);
        });

        app.MapPost("/api/local-pos/khata/unmask-phone", async ([FromBody] KhataUnmaskPhoneHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.Khata, requireStaffSubject: true, out var pg, out var lic, out var actor, out var err))
                return err!;
            try
            {
                var revealed = await pg!.Crm.RevealCustomerPiiAsync(lic.TenantId, lic.OutletId, req.CustomerId, actor!, req.ReasonCode, ct);
                return Results.Ok(revealed);
            }
            catch (UnauthorizedAccessException ex)
            {
                return Results.Json(new { code = "PII_REVEAL_FORBIDDEN", message = ex.Message }, statusCode: 403);
            }
        });

        app.MapGet("/api/local-pos/inventory/stock-items", async (HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.InventoryBom, requireStaffSubject: true, out var pg, out var lic, out _, out var err))
                return err!;
            var items = await pg!.StockCount.ListStockSnapshotAsync(lic.OutletId, ct);
            return Results.Ok(items);
        });

        app.MapPost("/api/local-pos/inventory/physical-counts", async ([FromBody] SubmitPhysicalCountHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.InventoryBom, requireStaffSubject: true, out var pg, out var lic, out var actor, out var err))
                return err!;

            var summary = await pg!.StockCount.SubmitPhysicalStockCountAsync(new SubmitStockCountRequest(
                UuidV7.NewGuid(), lic.TenantId, lic.OutletId, actor!, actor!.TerminalId ?? lic.OutletId,
                req.Notes, DateTimeOffset.UtcNow, req.Lines), ct);
            return Results.Ok(summary);
        });

        app.MapGet("/api/local-pos/inventory/avt-variance", async ([FromQuery] DateTimeOffset? fromUtc, [FromQuery] DateTimeOffset? toUtc, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.InventoryBom, requireStaffSubject: true, out var pg, out var lic, out _, out var err))
                return err!;
            var end = toUtc ?? DateTimeOffset.UtcNow;
            var start = fromUtc ?? end.AddDays(-7);
            var lines = await pg!.Inventory.ComputeAvTVarianceReportAsync(lic.OutletId, start, end, ct);
            return Results.Ok(new { fromUtc = start, toUtc = end, lines });
        });

        app.MapPost("/api/local-pos/terminal-blocks/lease", async ([FromBody] LeaseTerminalBlockHttpRequest req, HttpContext ctx, LocalLicenseAndSyncEngine licSync, CancellationToken ct) =>
        {
            if (!TryPrepare(ctx, licSync, ownerMenuPin, PlatformModuleFlags.LanMultiTerminalFailover, requireStaffSubject: true, out var pg, out var lic, out var actor, out var err))
                return err!;

            var blk = await pg!.TerminalBlocks.LeaseOrResumeOfflineBlockAsync(
                lic.OutletId,
                req.TerminalId ?? actor!.TerminalId ?? Guid.NewGuid(),
                req.TerminalCode,
                actor!.UserId,
                req.BlockSize ?? 50,
                ct: ct);
            return Results.Ok(blk);
        });
    }

    internal static bool TryPrepare(
        HttpContext ctx,
        LocalLicenseAndSyncEngine licSync,
        string? ownerMenuPin,
        string requiredModule,
        bool requireStaffSubject,
        out OutletPgRegistry? pg,
        out LocalLicensePersistedState lic,
        out AuthorizationSubject? actor,
        out IResult? denyResult)
    {
        lic = licSync.GetStatusSnapshot();
        actor = null;
        denyResult = null;

        var gate = licSync.EvaluateAccess(requiredModule);
        if (!gate.Allowed)
        {
            pg = null;
            denyResult = Results.Json(new { code = gate.Code, message = gate.Message, licenseStatus = lic.LicenseStatus }, statusCode: gate.HttpStatus);
            return false;
        }

        pg = ctx.RequestServices.GetService<OutletPgRegistry>();
        if (pg is null)
        {
            denyResult = Results.Json(new { code = "OUTLET_PG_NOT_CONFIGURED", message = "Local store PostgreSQL connection (PINNACLE_OUTLET_PG_CONN) is not active." }, statusCode: 503);
            return false;
        }

        if (!requireStaffSubject) return true;

        var opToken = ctx.Request.Headers["x-pinnacle-operator-token"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(opToken))
        {
            actor = pg.Operators.TryValidateOperatorToken(opToken, lic.TenantId, lic.OutletId);
            if (actor is null)
            {
                denyResult = Results.Json(new { code = "INVALID_OPERATOR_TOKEN", message = "Operator PIN session expired or invalid." }, statusCode: 401);
                return false;
            }
            return true;
        }

        var pin = ctx.Request.Headers["X-Owner-Pin"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(ownerMenuPin) && string.Equals(pin?.Trim(), ownerMenuPin.Trim(), StringComparison.Ordinal))
        {
            actor = new AuthorizationSubject(
                RbacPolicyEngine.StaffAudience,
                lic.TenantId,
                lic.TenantId,
                StaffRole.Owner,
                new HashSet<Guid> { lic.OutletId },
                new HashSet<string>(),
                TerminalId: lic.OutletId);
            return true;
        }

        var aud = ctx.Request.Headers["X-Staff-Aud"].FirstOrDefault() ?? string.Empty;
        var roleRaw = ctx.Request.Headers["X-Staff-Role"].FirstOrDefault() ?? string.Empty;
        if (Enum.TryParse<StaffRole>(roleRaw, true, out var role))
        {
            var dec = RbacPolicyEngine.Evaluate(
                new AuthorizationSubject(aud, lic.OutletId, lic.TenantId, role, new HashSet<Guid> { lic.OutletId }, new HashSet<string>(), TerminalId: lic.OutletId),
                lic.OutletId,
                Permissions.OrderCreateUpdate,
                DateTimeOffset.UtcNow);
            if (dec.Allowed)
            {
                actor = new AuthorizationSubject(aud, lic.OutletId, lic.TenantId, role, new HashSet<Guid> { lic.OutletId }, new HashSet<string>(), TerminalId: lic.OutletId);
                return true;
            }
            denyResult = Results.Json(new { code = dec.DenialCode, message = dec.Message }, statusCode: 403);
            return false;
        }

        denyResult = Results.Json(new { code = "OPERATOR_AUTH_REQUIRED", message = "Sign in with Operator 4-digit PIN, NFC badge, or Owner PIN." }, statusCode: 401);
        return false;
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
