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
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pinnacle.Data.Migrations;
using Pinnacle.Data.Security;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.LocalQrHost;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class StaffAuthHttpSecurityTests : IAsyncLifetime
{
    private const string TestOwnerPin = "739184";

    private string _adminConn = string.Empty;
    private string _dbName = string.Empty;
    private string _outletConn = string.Empty;
    private string _tempDir = string.Empty;
    private Guid _tenantId;
    private Guid _outletId;

    private WebApplicationFactory<Pinnacle.LocalQrHost.Program>? _factory;
    private HttpClient? _client;
    private LocalHubTokenAuthority? _tokenAuth;

    public async Task InitializeAsync()
    {
        _adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(_adminConn))
        {
            throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required for PG-backed StaffAuthHttpSecurityTests.");
        }

        _dbName = $"pinnacle_sec51_{Guid.NewGuid():N}";
        _tempDir = Path.Combine(Path.GetTempPath(), _dbName);
        Directory.CreateDirectory(_tempDir);
        _tenantId = Guid.NewGuid();
        _outletId = Guid.NewGuid();

        var adminCsb = new NpgsqlConnectionStringBuilder(_adminConn);
        var dbCsb = new NpgsqlConnectionStringBuilder(_adminConn) { Database = _dbName };
        _outletConn = dbCsb.ConnectionString;

        await using (var conn = new NpgsqlConnection(adminCsb.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{_dbName}\";", conn);
            await cmd.ExecuteNonQueryAsync();
        }

        await OutletSchemaBootstrapper.ApplyAllOutletMigrationsAsync(_outletConn);

        await using (var oConn = new NpgsqlConnection(_outletConn))
        {
            await oConn.OpenAsync();
            await using var seedCmd = new NpgsqlCommand(
                """
                INSERT INTO public.tenants (tenant_id, legal_name, brand_name, country_code, state_or_region, jurisdiction_pack_id, compliance_accepted_at_utc)
                VALUES (@tid, 'Security Bistro Pvt Ltd', 'Security Bistro', 'IN', 'KA', 'IN-GST-DPDP', NOW());
                INSERT INTO public.outlets (outlet_id, tenant_id, outlet_code, display_name, country_code, state_or_region, jurisdiction_pack_id)
                VALUES (@oid, @tid, 'SEC-01', 'Security Bistro Main', 'IN', 'KA', 'IN-GST-DPDP');
                """,
                oConn);
            seedCmd.Parameters.AddWithValue("tid", _tenantId);
            seedCmd.Parameters.AddWithValue("oid", _outletId);
            await seedCmd.ExecuteNonQueryAsync();
        }

        var prevDataDir = Environment.GetEnvironmentVariable("PINNACLE_MENU_DATA_DIR");
        var prevOwnerPin = Environment.GetEnvironmentVariable("PINNACLE_OWNER_PIN");
        var prevPgConn = Environment.GetEnvironmentVariable("PINNACLE_OUTLET_PG_CONN");
        var prevOutletId = Environment.GetEnvironmentVariable("PINNACLE_OUTLET_ID");
        var prevTenantId = Environment.GetEnvironmentVariable("PINNACLE_OUTLET_TENANT_ID");

        try
        {
            Environment.SetEnvironmentVariable("PINNACLE_MENU_DATA_DIR", _tempDir);
            Environment.SetEnvironmentVariable("PINNACLE_OWNER_PIN", TestOwnerPin);
            Environment.SetEnvironmentVariable("PINNACLE_OUTLET_PG_CONN", _outletConn);
            Environment.SetEnvironmentVariable("PINNACLE_OUTLET_ID", _outletId.ToString("D"));
            Environment.SetEnvironmentVariable("PINNACLE_OUTLET_TENANT_ID", _tenantId.ToString("D"));

            _factory = new WebApplicationFactory<Pinnacle.LocalQrHost.Program>();
            _client = _factory.CreateClient();
        }
        finally
        {
            Environment.SetEnvironmentVariable("PINNACLE_MENU_DATA_DIR", prevDataDir);
            Environment.SetEnvironmentVariable("PINNACLE_OWNER_PIN", prevOwnerPin);
            Environment.SetEnvironmentVariable("PINNACLE_OUTLET_PG_CONN", prevPgConn);
            Environment.SetEnvironmentVariable("PINNACLE_OUTLET_ID", prevOutletId);
            Environment.SetEnvironmentVariable("PINNACLE_OUTLET_TENANT_ID", prevTenantId);
        }

        var lic = _factory.Services.GetRequiredService<LocalLicenseAndSyncEngine>();
        lic.ActivateWithKit(new ActivationKitPayload(
            TenantId: _tenantId,
            OutletId: _outletId,
            BrandName: "Security Bistro",
            OutletName: "Security Bistro Main",
            PosProfile: "FULL_DINING",
            CloudControlPlaneUrl: null,
            CloudSyncToken: "test-sync-token",
            EnabledModules:
            [
                "pos_core", "kds", "menu_media", "qr_ordering", "ebill", "inventory_bom",
                "khata", "loyalty_crm", "staff_attendance", "aggregator_gateway",
                "payments_dynamic_qr_edc", "petty_cash_vouchers", "lan_multi_terminal_failover",
                "staff_pin_nfc_switch", "menu_pricing_depth", "vendors_po_grn",
                "kds_expo_throttling", "gst_accounting_exports"
            ],
            OfflineMaxDays: 7));

        _tokenAuth = _factory.Services.GetRequiredService<LocalHubTokenAuthority>();
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        if (!string.IsNullOrWhiteSpace(_adminConn) && !string.IsNullOrWhiteSpace(_dbName))
        {
            try
            {
                NpgsqlConnection.ClearAllPools();
                await using var conn = new NpgsqlConnection(_adminConn);
                await conn.OpenAsync();
                await using var termCmd = new NpgsqlCommand(
                    $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{_dbName}' AND pid <> pg_backend_pid();",
                    conn);
                await termCmd.ExecuteNonQueryAsync();
                await using var dropCmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_dbName}\";", conn);
                await dropCmd.ExecuteNonQueryAsync();
            }
            catch
            {
                // Best effort test DB cleanup
            }
        }

        if (!string.IsNullOrWhiteSpace(_tempDir) && Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch
            {
                // Best effort temp dir cleanup
            }
        }
    }

    private static HttpRequestMessage WithToken(HttpMethod method, string uri, string token, object? jsonBody = null)
    {
        var req = new HttpRequestMessage(method, uri);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (jsonBody is not null)
        {
            req.Content = JsonContent.Create(jsonBody);
        }
        return req;
    }

    private async Task<string> LoginOwnerAsync()
    {
        var resp = await _client!.PostAsJsonAsync("/api/local-pos/auth/owner-pin-login", new MenuPinVerifyRequest(TestOwnerPin));
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var res = await resp.Content.ReadFromJsonAsync<OperatorSwitchResult>();
        Assert.NotNull(res);
        Assert.Equal(StaffRole.Owner, res!.Role);
        Assert.False(string.IsNullOrWhiteSpace(res.OperatorToken));
        return res.OperatorToken;
    }

    private async Task<StaffOperatorSummary> EnrollOperatorAsync(
        string actorToken,
        string fullName,
        string roleName,
        string pin,
        int maxDiscountBps,
        long maxRefundMinor,
        Guid? existingUserId = null)
    {
        using var req = WithToken(HttpMethod.Post, "/api/local-pos/staff/operators", actorToken,
            new EnrollOperatorHttpRequest(existingUserId, fullName, roleName, pin, null, maxDiscountBps, maxRefundMinor));
        var resp = await _client!.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var summary = await resp.Content.ReadFromJsonAsync<StaffOperatorSummary>();
        Assert.NotNull(summary);
        return summary!;
    }

    private async Task<OperatorSwitchResult> SwitchByPinAsync(string pin)
    {
        var resp = await _client!.PostAsJsonAsync("/api/local-pos/auth/switch-operator",
            new OperatorSwitchHttpRequest(pin, null, null, _outletId));
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var switched = await resp.Content.ReadFromJsonAsync<OperatorSwitchResult>();
        Assert.NotNull(switched);
        return switched!;
    }

    [Fact]
    public async Task Section5_1_AllMandatoryStaffAuthSecurityScenarios_EnforcedOverHttp()
    {
        // (1) Unauthenticated requests rejected 401 across operational, financial, and catalog endpoints
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client!.GetAsync("/api/local-pos/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/local-pos/reconciliation/export.csv")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/outlet/menu")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsJsonAsync("/api/local-pos/shifts/open", new OpenShiftHttpRequest(50000, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsJsonAsync("/api/local-pos/orders/create-kot-and-invoice",
            new LocalOrderCreateKotHttpRequest(null, "T1", "DINE_IN", [new LocalOrderLineSimpleInput("Tea", 5000, 1, "Tea")]))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsync("/api/staff/orders/void", null)).StatusCode);

        // Even GET /api/local-pos/store-config (public layout discovery) redacts auditLogs when unauthenticated
        var anonCfgJson = await (await _client.GetAsync("/api/local-pos/store-config")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("STAFF_AUTH_BOOTSTRAPPED", anonCfgJson);
        Assert.Contains("\"auditLogs\":[]", anonCfgJson);

        // (2) Invalid or differently-signed tokens rejected 401
        using (var badTokReq = WithToken(HttpMethod.Get, "/api/local-pos/status", "not-a-valid.jwt.token"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(badTokReq)).StatusCode);
        }

        var foreignAuthority = new LocalHubTokenAuthority(RandomNumberGenerator.GetBytes(32));
        var forgedKeyJwt = foreignAuthority.IssueSignedToken(_tenantId, _outletId, Guid.NewGuid(), "Attacker", StaffRole.Owner, 10_000, -1).Token;
        using (var wrongSigReq = WithToken(HttpMethod.Get, "/api/local-pos/status", forgedKeyJwt))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(wrongSigReq)).StatusCode);
        }

        // (3) Expired token rejected 401
        var expiredJwt = _tokenAuth!.IssueSignedToken(
            _tenantId, _outletId, Guid.NewGuid(), "Expired Owner", StaffRole.Owner, 10_000, -1,
            lifetime: TimeSpan.FromMinutes(1),
            utcNow: DateTimeOffset.UtcNow.AddHours(-2)).Token;
        using (var expReq = WithToken(HttpMethod.Get, "/api/local-pos/status", expiredJwt))
        {
            var expResp = await _client.SendAsync(expReq);
            Assert.Equal(HttpStatusCode.Unauthorized, expResp.StatusCode);
            Assert.Contains("OPERATOR_TOKEN_EXPIRED", await expResp.Content.ReadAsStringAsync());
        }

        // (5) Forged Owner role header without cryptographic JWT rejected 401
        using (var forgedHeaderReq = new HttpRequestMessage(HttpMethod.Post, "/api/local-pos/shifts/open")
        {
            Content = JsonContent.Create(new OpenShiftHttpRequest(10000, null))
        })
        {
            forgedHeaderReq.Headers.Add("X-Staff-Role", nameof(StaffRole.Owner));
            forgedHeaderReq.Headers.Add("X-Token-Audience", RbacPolicyEngine.StaffAudience);
            forgedHeaderReq.Headers.Add("X-Staff-Aud", RbacPolicyEngine.StaffAudience);
            forgedHeaderReq.Headers.Add("X-Tenant-Id", _tenantId.ToString("D"));
            forgedHeaderReq.Headers.Add("X-Outlet-Id", _outletId.ToString("D"));
            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(forgedHeaderReq)).StatusCode);
        }

        // (6) Forged staff audience header -> 401; real Customer-audience JWT on staff endpoint -> 403
        using (var forgedAudReq = new HttpRequestMessage(HttpMethod.Post, "/api/staff/orders/void"))
        {
            forgedAudReq.Headers.Add("X-Staff-Aud", RbacPolicyEngine.StaffAudience);
            forgedAudReq.Headers.Add("X-Token-Audience", RbacPolicyEngine.StaffAudience);
            forgedAudReq.Headers.Add("X-Staff-Role", "Manager");
            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(forgedAudReq)).StatusCode);
        }

        var customerJwt = _tokenAuth.IssueSignedToken(
            _tenantId, _outletId, Guid.NewGuid(), "DineIn Guest", StaffRole.Owner, 10_000, -1,
            audience: RbacPolicyEngine.CustomerAudience).Token;
        using (var custReq = WithToken(HttpMethod.Get, "/api/local-pos/status", customerJwt))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(custReq)).StatusCode);
        }

        // Sign in as Owner & enroll all domain staff roles in PostgreSQL
        var ownerToken = await LoginOwnerAsync();
        var mgrSummary = await EnrollOperatorAsync(ownerToken, "Maya Manager", nameof(StaffRole.Manager), "2211", 2000, 50_000);
        var cashierSummary = await EnrollOperatorAsync(ownerToken, "Raj Cashier", nameof(StaffRole.Cashier), "3311", 500, 10_000);
        var waiterSummary = await EnrollOperatorAsync(ownerToken, "Wally Waiter", "Waiter", "4411", 0, 0);
        var kitchenSummary = await EnrollOperatorAsync(ownerToken, "Ken Chef", nameof(StaffRole.KitchenStaff), "5511", 0, 0);
        var invSummary = await EnrollOperatorAsync(ownerToken, "Ira Inventory", "Inventory_Staff", "6611", 0, 0);
        var empSummary = await EnrollOperatorAsync(ownerToken, "Eli Employee", nameof(StaffRole.Employee), "7711", 0, 0);

        Assert.Equal(StaffRole.Captain, waiterSummary.Role);
        Assert.Equal(StaffRole.InventoryStaff, invSummary.Role);

        var mgrSwitch = await SwitchByPinAsync("2211");
        var cashierSwitch = await SwitchByPinAsync("3311");
        var captainSwitch = await SwitchByPinAsync("4411");
        var kitchenSwitch = await SwitchByPinAsync("5511");
        var invSwitch = await SwitchByPinAsync("6611");
        var empSwitch = await SwitchByPinAsync("7711");

        // (5b) Even with forged X-Staff-Role: Owner alongside a real Cashier JWT, server strictly enforces DB role = Cashier
        using (var escHeaderReq = WithToken(HttpMethod.Post, "/api/outlet/menu/bulk-upload/commit", cashierSwitch.OperatorToken,
            new BulkMenuCsvRequest("sku,name,price_major\nD9,Test,100.00")))
        {
            escHeaderReq.Headers.Add("X-Staff-Role", nameof(StaffRole.Owner));
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(escHeaderReq)).StatusCode);
        }

        // (7) Cashier attempting Owner operations -> 403 Forbidden
        using (var cashierMenuReq = WithToken(HttpMethod.Post, "/api/outlet/menu/bulk-upload/commit", cashierSwitch.OperatorToken,
            new BulkMenuCsvRequest("sku,name,price_major\nD9,Test,100.00")))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(cashierMenuReq)).StatusCode);
        }

        using (var cashierEnrollReq = WithToken(HttpMethod.Post, "/api/local-pos/staff/operators", cashierSwitch.OperatorToken,
            new EnrollOperatorHttpRequest(null, "Rogue", nameof(StaffRole.Manager), "8811", null, 0, 0)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(cashierEnrollReq)).StatusCode);
        }

        // Manager opens a shift so shift-dependent tests run cleanly
        Guid shiftId;
        using (var openShiftReq = WithToken(HttpMethod.Post, "/api/local-pos/shifts/open", mgrSwitch.OperatorToken, new OpenShiftHttpRequest(100_000, _outletId)))
        {
            var openShiftResp = await _client.SendAsync(openShiftReq);
            Assert.Equal(HttpStatusCode.OK, openShiftResp.StatusCode);
            var doc = await openShiftResp.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            shiftId = doc.GetProperty("shiftId").GetGuid();
        }

        // (8) Waiter/Captain attempting financial administration -> 403 Forbidden
        using (var captainOpenShift = WithToken(HttpMethod.Post, "/api/local-pos/shifts/open", captainSwitch.OperatorToken, new OpenShiftHttpRequest(10000, _outletId)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(captainOpenShift)).StatusCode);
        }
        using (var captainCloseShift = WithToken(HttpMethod.Post, $"/api/local-pos/shifts/{shiftId}/blind-close", captainSwitch.OperatorToken, new BlindCloseShiftHttpRequest(100_000)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(captainCloseShift)).StatusCode);
        }
        using (var captainPettyCash = WithToken(HttpMethod.Post, "/api/local-pos/petty-cash", captainSwitch.OperatorToken,
            new IssuePettyCashHttpRequest(shiftId, "ICE", 5000, "Party ice", null, null)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(captainPettyCash)).StatusCode);
        }
        using (var captainRecon = WithToken(HttpMethod.Get, "/api/local-pos/reconciliation/export.csv", captainSwitch.OperatorToken))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(captainRecon)).StatusCode);
        }
        using (var captainPayment = WithToken(HttpMethod.Post, "/api/local-pos/payments/terminal-intent", captainSwitch.OperatorToken,
            new InitiatePaymentIntentHttpRequest(Guid.NewGuid(), shiftId, "razorpay", 5000, "INR", false)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(captainPayment)).StatusCode);
        }

        // (9) Employee / Staff accessing unauthorized outlet/tenant -> 403 CROSS_OUTLET_FORBIDDEN / CROSS_TENANT_FORBIDDEN
        var foreignOutletId = Guid.NewGuid();
        var foreignTenantId = Guid.NewGuid();
        var otherOutletJwt = _tokenAuth.IssueSignedToken(_tenantId, foreignOutletId, mgrSummary.UserId, "Maya", StaffRole.Manager, 2000, 50_000).Token;
        using (var otherOutletReq = WithToken(HttpMethod.Get, "/api/local-pos/status", otherOutletJwt))
        {
            var r = await _client.SendAsync(otherOutletReq);
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.Contains("CROSS_OUTLET_FORBIDDEN", await r.Content.ReadAsStringAsync());
        }

        using (var paramTamperReq = WithToken(HttpMethod.Get, $"/api/local-pos/status?outletId={foreignOutletId}", mgrSwitch.OperatorToken))
        {
            var r = await _client.SendAsync(paramTamperReq);
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.Contains("CROSS_OUTLET_FORBIDDEN", await r.Content.ReadAsStringAsync());
        }

        using (var headerTamperReq = WithToken(HttpMethod.Get, "/api/local-pos/status", mgrSwitch.OperatorToken))
        {
            headerTamperReq.Headers.Add("X-Tenant-Id", foreignTenantId.ToString("D"));
            var r = await _client.SendAsync(headerTamperReq);
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.Contains("CROSS_TENANT_FORBIDDEN", await r.Content.ReadAsStringAsync());
        }

        // (10) Employee/Manager attempting privilege escalation or self role modification -> 403 Forbidden
        using (var empPunchReq = WithToken(HttpMethod.Post, "/api/local-pos/attendance/punch-demo", empSwitch.OperatorToken,
            new DemoAttendancePunchHttpRequest(empSummary.UserId, "IN", "Self punch attempt")))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(empPunchReq)).StatusCode);
        }

        using (var mgrSelfModReq = WithToken(HttpMethod.Post, "/api/local-pos/staff/operators", mgrSwitch.OperatorToken,
            new EnrollOperatorHttpRequest(mgrSummary.UserId, "Maya Manager", nameof(StaffRole.Manager), "2211", null, 5000, 999_999)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(mgrSelfModReq)).StatusCode);
        }

        using (var mgrAssignOwnerReq = WithToken(HttpMethod.Post, "/api/local-pos/staff/operators", mgrSwitch.OperatorToken,
            new EnrollOperatorHttpRequest(cashierSummary.UserId, "Raj Cashier", nameof(StaffRole.Owner), "3311", null, 5000, 10_000)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(mgrAssignOwnerReq)).StatusCode);
        }

        // (11) Valid authorized operations succeed (200 OK) for each role within its RBAC scope
        using (var empStatus = WithToken(HttpMethod.Get, "/api/local-pos/status", empSwitch.OperatorToken))
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(empStatus)).StatusCode);
        }
        using (var kitchenKds = WithToken(HttpMethod.Get, "/api/local-pos/kds/expo", kitchenSwitch.OperatorToken))
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(kitchenKds)).StatusCode);
        }
        using (var invStock = WithToken(HttpMethod.Get, "/api/local-pos/inventory/stock-items", invSwitch.OperatorToken))
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(invStock)).StatusCode);
        }
        // Waiter/Captain can view KOT tickets and table floor status (200 OK), while invoice settlement remains restricted (403 Forbidden)
        using (var captainKotView = WithToken(HttpMethod.Get, "/api/local-pos/kot/tickets", captainSwitch.OperatorToken))
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(captainKotView)).StatusCode);
        }
        using (var captainFloorView = WithToken(HttpMethod.Get, "/api/local-pos/floor/tables", captainSwitch.OperatorToken))
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(captainFloorView)).StatusCode);
        }
        using (var captainSettleDenied = WithToken(HttpMethod.Post, "/api/local-pos/orders/create-kot-and-invoice", captainSwitch.OperatorToken,
            new LocalOrderCreateKotHttpRequest(null, "T04", "DINE_IN", [new LocalOrderLineSimpleInput("Dosa", 15000, 1, "South")])))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(captainSettleDenied)).StatusCode);
        }
        using (var cashierOrder = WithToken(HttpMethod.Post, "/api/local-pos/orders/create-kot-and-invoice", cashierSwitch.OperatorToken,
            new LocalOrderCreateKotHttpRequest(null, "C01", "TAKEAWAY", [new LocalOrderLineSimpleInput("Coffee", 8000, 1, "Beverage")])))
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(cashierOrder)).StatusCode);
        }
        using (var mgrPunch = WithToken(HttpMethod.Post, "/api/local-pos/attendance/punch-demo", mgrSwitch.OperatorToken,
            new DemoAttendancePunchHttpRequest(empSummary.UserId, "IN", "Shift start verified by manager")))
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(mgrPunch)).StatusCode);
        }
        using (var mgrRecon = WithToken(HttpMethod.Get, "/api/local-pos/reconciliation/export.csv", mgrSwitch.OperatorToken))
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(mgrRecon)).StatusCode);
        }
        using (var ownerConfig = WithToken(HttpMethod.Get, "/api/local-pos/store-config", ownerToken))
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(ownerConfig)).StatusCode);
        }

        // (4) Revoked token scenarios:
        // (4a) Logout revokes current JWT immediately across DB-backed validation
        using (var logoutReq = WithToken(HttpMethod.Post, "/api/local-pos/auth/logout", captainSwitch.OperatorToken))
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(logoutReq)).StatusCode);
        }
        using (var reusedCaptainReq = WithToken(HttpMethod.Get, "/api/local-pos/status", captainSwitch.OperatorToken))
        {
            var r = await _client.SendAsync(reusedCaptainReq);
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
            Assert.Contains("OPERATOR_TOKEN_REVOKED", await r.Content.ReadAsStringAsync());
        }

        // (4b) Demoting Cashier role updates token_version in DB so pre-demotion JWT is immediately invalidated (401),
        // and fresh login receives only the new lower role caps (403 on previous privileges if revoked/demoted)
        await EnrollOperatorAsync(ownerToken, "Maya Demoted", nameof(StaffRole.Captain), "2211", 0, 0, mgrSummary.UserId);
        using (var staleMgrReq = WithToken(HttpMethod.Get, "/api/local-pos/reconciliation/export.csv", mgrSwitch.OperatorToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(staleMgrReq)).StatusCode);
        }
        var postDemoteSwitch = await SwitchByPinAsync("2211");
        Assert.Equal(StaffRole.Captain, postDemoteSwitch.Role);
        using (var demotedMgrReq = WithToken(HttpMethod.Get, "/api/local-pos/reconciliation/export.csv", postDemoteSwitch.OperatorToken))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(demotedMgrReq)).StatusCode);
        }

        // (4c) Owner revokes + deactivates Cashier: existing JWT fails 401 and PIN switch fails 401
        using (var revokeReq = WithToken(HttpMethod.Post, $"/api/local-pos/staff/operators/{cashierSummary.UserId}/revoke?deactivate=true", ownerToken))
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(revokeReq)).StatusCode);
        }
        using (var revokedCashierReq = WithToken(HttpMethod.Get, "/api/local-pos/status", cashierSwitch.OperatorToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(revokedCashierReq)).StatusCode);
        }
        var deactivatedSwitchResp = await _client.PostAsJsonAsync("/api/local-pos/auth/switch-operator",
            new OperatorSwitchHttpRequest("3311", null, null, _outletId));
        Assert.Equal(HttpStatusCode.Unauthorized, deactivatedSwitchResp.StatusCode);

        // Close shift cleanly using Owner token to confirm end-to-end financial integrity with owner-pin-login
        using (var closeShiftReq = WithToken(HttpMethod.Post, $"/api/local-pos/shifts/{shiftId}/blind-close", ownerToken, new BlindCloseShiftHttpRequest(100_000)))
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(closeShiftReq)).StatusCode);
        }
    }
}
