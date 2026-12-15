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
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pinnacle.ControlPlane.Auth;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class TenantIsolationTests : IAsyncLifetime
{
    private WebApplicationFactory<Program>? _factory;
    private HttpClient? _client;
    private string _adminConn = string.Empty;
    private string _appConn = string.Empty;

    public async Task InitializeAsync()
    {
        _adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN") ?? string.Empty;
        _appConn = Environment.GetEnvironmentVariable("PINNACLE_PG_APP_CONN") ?? string.Empty;

        if (string.IsNullOrWhiteSpace(_adminConn) || string.IsNullOrWhiteSpace(_appConn))
        {
            throw new InvalidOperationException(
                "PostgreSQL 16 test environment variables PINNACLE_PG_ADMIN_CONN and PINNACLE_PG_APP_CONN are not set. Follow docs/POSTGRES_SETUP.md to configure your database and password before running Step 0.2 TenantIsolationTests.");
        }

        _factory = new WebApplicationFactory<Program>();
        _client = _factory.CreateClient();

        // Verify database connectivity upfront
        await using var conn = new NpgsqlConnection(_appConn);
        await conn.OpenAsync();
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }
    }

    [Fact]
    public async Task Step0_2_Enforces_Rls_Tenant_Isolation_And_Admin_Separation()
    {
        Assert.NotNull(_client);
        Assert.NotNull(_factory);

        // 1. Negative test: signup without explicit location/compliance fails 400
        var invalidSignup = await _client.PostAsJsonAsync("/api/v1/onboarding/signup", new
        {
            legalName = "No Compliance Bistro",
            brandName = "NoComp",
            countryCode = "",
            stateOrRegion = "",
            jurisdictionPackId = "",
            complianceAccepted = false
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalidSignup.StatusCode);

        // 2. Provision Tenant A (India GST/DPDP) and Tenant B (US Sales Tax)
        var respA = await _client.PostAsJsonAsync("/api/v1/onboarding/signup", new
        {
            legalName = "Apex Spice Foods Pvt Ltd",
            brandName = "Apex Spice",
            countryCode = "IN",
            stateOrRegion = "Karnataka",
            jurisdictionPackId = "IN-GST-DPDP",
            complianceAccepted = true,
            primaryOutletCode = "BLR-01",
            primaryOutletName = "Indiranagar Flagship",
            taxRegistrationRef = "29ABCDE1234F1Z5",
            foodSafetyLicenseRef = "11223344556677"
        });
        Assert.Equal(HttpStatusCode.Created, respA.StatusCode);
        var docA = await respA.Content.ReadFromJsonAsync<JsonElement>();
        var tenantA = docA.GetProperty("tenantId").GetGuid();
        var outletA = docA.GetProperty("primaryOutletId").GetGuid();
        var tokenA = docA.GetProperty("accessToken").GetString()!;

        var respB = await _client.PostAsJsonAsync("/api/v1/onboarding/signup", new
        {
            legalName = "Summit Grill LLC",
            brandName = "Summit Grill",
            countryCode = "US",
            stateOrRegion = "California",
            jurisdictionPackId = "US-SALES-TAX",
            complianceAccepted = true,
            primaryOutletCode = "SFO-01",
            primaryOutletName = "Market Street"
        });
        Assert.Equal(HttpStatusCode.Created, respB.StatusCode);
        var docB = await respB.Content.ReadFromJsonAsync<JsonElement>();
        var tenantB = docB.GetProperty("tenantId").GetGuid();
        var outletB = docB.GetProperty("primaryOutletId").GetGuid();
        var tokenB = docB.GetProperty("accessToken").GetString()!;

        // 3. HTTP API Isolation: Tenant A cannot read Tenant B's outlet or modify Tenant B's payment config
        using var reqAtoB = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tenants/me/outlets/{outletB}");
        reqAtoB.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
        var resAtoB = await _client.SendAsync(reqAtoB);
        Assert.Equal(HttpStatusCode.NotFound, resAtoB.StatusCode);

        using var reqPayCross = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/tenants/me/outlets/{outletB}/payment-providers")
        {
            Content = JsonContent.Create(new { providerId = "STRIPE_TERMINAL", paymentMode = "P2PE_EDC_CARD", merchantRefMasked = "acct_****999" })
        };
        reqPayCross.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
        var resPayCross = await _client.SendAsync(reqPayCross);
        Assert.Equal(HttpStatusCode.NotFound, resPayCross.StatusCode);

        // 4. Positive HTTP API: Tenant A configures region-valid Pine Labs, rejects US-only Stripe
        using var reqInvalidRegionPay = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/tenants/me/outlets/{outletA}/payment-providers")
        {
            Content = JsonContent.Create(new { providerId = "STRIPE_TERMINAL", paymentMode = "P2PE_EDC_CARD", merchantRefMasked = "acct_****111" })
        };
        reqInvalidRegionPay.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
        var resInvalidRegionPay = await _client.SendAsync(reqInvalidRegionPay);
        Assert.Equal(HttpStatusCode.BadRequest, resInvalidRegionPay.StatusCode);

        using var reqValidPay = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/tenants/me/outlets/{outletA}/payment-providers")
        {
            Content = JsonContent.Create(new { providerId = "PINE_LABS", paymentMode = "P2PE_EDC_CARD", merchantRefMasked = "PLU****4321" })
        };
        reqValidPay.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
        var resValidPay = await _client.SendAsync(reqValidPay);
        Assert.Equal(HttpStatusCode.OK, resValidPay.StatusCode);

        // 5. Direct SQL RLS Proof under non-BYPASSRLS runtime connection
        await using (var appConn = new NpgsqlConnection(_appConn))
        {
            await appConn.OpenAsync();

            // 5a. Unset app.current_tenant_id must return 0 rows
            await using (var unsetCmd = new NpgsqlCommand("SELECT COUNT(*) FROM public.outlets;", appConn))
            {
                var count = (long)(await unsetCmd.ExecuteScalarAsync())!;
                Assert.Equal(0L, count);
            }

            // 5b. Set to Tenant A: querying Tenant B returns 0 rows
            await using var tx = await appConn.BeginTransactionAsync();
            await using (var setCmd = new NpgsqlCommand("SELECT set_config('app.current_tenant_id', @tid, true);", appConn, tx))
            {
                setCmd.Parameters.AddWithValue("tid", tenantA.ToString("D"));
                await setCmd.ExecuteNonQueryAsync();
            }

            await using (var queryB = new NpgsqlCommand("SELECT COUNT(*) FROM public.outlets WHERE tenant_id = @tb;", appConn, tx))
            {
                queryB.Parameters.AddWithValue("tb", tenantB);
                var countB = (long)(await queryB.ExecuteScalarAsync())!;
                Assert.Equal(0L, countB);
            }

            // 5c. Attempting cross-tenant INSERT into Tenant B fails PostgreSQL RLS WITH CHECK (42501)
            await using (var crossInsert = new NpgsqlCommand(
                "INSERT INTO public.outlets (outlet_id, tenant_id, outlet_code, display_name, country_code, state_or_region, jurisdiction_pack_id) VALUES (@oid, @tb, 'HACK', 'Hack', 'US', 'CA', 'US-SALES-TAX');",
                appConn,
                tx))
            {
                crossInsert.Parameters.AddWithValue("oid", Guid.NewGuid());
                crossInsert.Parameters.AddWithValue("tb", tenantB);
                var pgEx = await Assert.ThrowsAsync<PostgresException>(() => crossInsert.ExecuteNonQueryAsync());
                Assert.Equal("42501", pgEx.SqlState);
            }

            await tx.RollbackAsync();

            // 5d. Querying control_admin.platform_admins via pinnacle_app_runtime fails (42501 permission denied)
            await using (var adminSql = new NpgsqlCommand("SELECT COUNT(*) FROM control_admin.platform_admins;", appConn))
            {
                var pgEx = await Assert.ThrowsAsync<PostgresException>(() => adminSql.ExecuteNonQueryAsync());
                Assert.Equal("42501", pgEx.SqlState);
            }
        }

        // 6. Role/Audience Isolation: Tenant Owner cannot call PlatformAdmin endpoints; PlatformAdmin cannot call Tenant endpoints; zero restaurant data routes
        using var tenantToAdmin = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/payment-providers")
        {
            Content = JsonContent.Create(new
            {
                providerId = "TEST_PAY",
                displayName = "Test Pay",
                supportedJurisdictions = new[] { "IN-GST-DPDP" },
                supportedModes = new[] { "DYNAMIC_UPI_QR" },
                apiDocsUrl = "https://example.test/docs",
                driverType = "Pinnacle.Hal.Payments.TestDriver",
                requiresOnlineRelay = false,
                complianceNotes = "Test"
            })
        };
        tenantToAdmin.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
        var resTenantToAdmin = await _client.SendAsync(tenantToAdmin);
        Assert.Equal(HttpStatusCode.Forbidden, resTenantToAdmin.StatusCode);

        var jwtSvc = _factory.Services.GetRequiredService<ControlPlaneJwtService>();
        var adminToken = jwtSvc.IssuePlatformAdminToken(Guid.NewGuid(), "sec-auditor");

        using var adminToTenant = new HttpRequestMessage(HttpMethod.Get, "/api/v1/tenants/me/outlets");
        adminToTenant.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        var resAdminToTenant = await _client.SendAsync(adminToTenant);
        Assert.Equal(HttpStatusCode.Forbidden, resAdminToTenant.StatusCode);

        // 7. Zero restaurant data routes on Cloud Control Plane
        foreach (var forbiddenRoute in new[] { "/api/v1/bills", "/api/v1/customers", "/api/v1/attendance", "/api/v1/khata", "/api/v1/menus" })
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, forbiddenRoute);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenB);
            var resp = await _client.SendAsync(req);
            Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
        }

        // Cleanup test tenants via admin connection
        await using var cleanupConn = new NpgsqlConnection(_adminConn);
        await cleanupConn.OpenAsync();
        await using var delCmd = new NpgsqlCommand("DELETE FROM public.tenants WHERE tenant_id = ANY(@ids);", cleanupConn);
        delCmd.Parameters.AddWithValue("ids", new[] { tenantA, tenantB });
        await delCmd.ExecuteNonQueryAsync();
    }
}
