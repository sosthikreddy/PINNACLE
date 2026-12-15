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
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pinnacle.ControlPlane.Auth;
using Pinnacle.Domain.Enums;
using Pinnacle.Security.Licensing;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class AdminPortalIsolationTests : IAsyncLifetime
{
    private WebApplicationFactory<Program>? _factory;
    private HttpClient? _client;
    private string _adminConn = string.Empty;

    public async Task InitializeAsync()
    {
        _adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required for AdminPortalIsolationTests.");

        _factory = new WebApplicationFactory<Program>();
        _client = _factory.CreateClient();
        await using var conn = new NpgsqlConnection(_adminConn);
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
    public async Task Step0_6_Admin_Mfa_Login_Issues_Ed25519_Bundle_And_Blocked_From_Restaurant_Data()
    {
        Assert.NotNull(_client);
        Assert.NotNull(_factory);

        // 1. Seed isolated platform_admin account with PBKDF2-SHA512 + TOTP secret
        var adminId = Guid.NewGuid();
        var username = $"admin-{adminId:N}"[..16];
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var (hash, salt) = PlatformAdminAuthenticator.HashPassword(password);
        var totpSecret = PlatformAdminAuthenticator.GenerateTotpSecretBase32();

        await using (var conn = new NpgsqlConnection(_adminConn))
        {
            await conn.OpenAsync();
            await using var ins = new NpgsqlCommand(
                @"INSERT INTO control_admin.platform_admins
                  (admin_id, username, display_name, password_hash, password_salt, mfa_required, totp_secret_base32)
                  VALUES (@id, @u, 'Portal Admin', @h, @s, TRUE, @totp);",
                conn);
            ins.Parameters.AddWithValue("id", adminId);
            ins.Parameters.AddWithValue("u", username);
            ins.Parameters.AddWithValue("h", hash);
            ins.Parameters.AddWithValue("s", salt);
            ins.Parameters.AddWithValue("totp", totpSecret);
            await ins.ExecuteNonQueryAsync();
        }

        Guid? tenantId = null;
        try
        {
            // 2. Wrong TOTP fails 401
            var badTotpResp = await _client.PostAsJsonAsync("/api/v1/admin/auth/login", new
            {
                username,
                password,
                totpCode = "000000"
            });
            Assert.Equal(HttpStatusCode.Unauthorized, badTotpResp.StatusCode);

            // 3. Valid MFA login succeeds
            var liveTotp = PlatformAdminAuthenticator.ComputeTotpCode(totpSecret, DateTimeOffset.UtcNow);
            var loginResp = await _client.PostAsJsonAsync("/api/v1/admin/auth/login", new
            {
                username,
                password,
                totpCode = liveTotp
            });
            Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
            var loginJson = await loginResp.Content.ReadFromJsonAsync<JsonElement>();
            var adminToken = loginJson.GetProperty("accessToken").GetString()!;

            // 4. Provision tenant with explicit jurisdiction & compliance selection
            var signupResp = await _client.PostAsJsonAsync("/api/v1/onboarding/signup", new
            {
                legalName = "Crown Bistro Pvt Ltd",
                brandName = "Crown Bistro",
                countryCode = "IN",
                stateOrRegion = "Maharashtra",
                jurisdictionPackId = "IN-GST-DPDP",
                complianceAccepted = true,
                primaryOutletCode = "BOM-01",
                primaryOutletName = "Bandra Flagship"
            });
            Assert.Equal(HttpStatusCode.Created, signupResp.StatusCode);
            var signupDoc = await signupResp.Content.ReadFromJsonAsync<JsonElement>();
            tenantId = signupDoc.GetProperty("tenantId").GetGuid();
            var outletId = signupDoc.GetProperty("primaryOutletId").GetGuid();
            var ownerToken = signupDoc.GetProperty("accessToken").GetString()!;

            // 5. Tenant Owner sends anonymized license heartbeat (Zero PII)
            using (var hbReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/heartbeats")
            {
                Content = JsonContent.Create(new { outletId, appVersion = "0.6.0-win", dataBoundaryMode = "MODE_A" })
            })
            {
                hbReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
                var hbResp = await _client.SendAsync(hbReq);
                Assert.Equal(HttpStatusCode.Accepted, hbResp.StatusCode);
            }

            // 6. Admin issues Ed25519 entitlement bundle -> signature verifies cleanly offline
            using var issueReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/entitlements/issue")
            {
                Content = JsonContent.Create(new
                {
                    tenantId = tenantId.Value,
                    outletId,
                    enabledModules = new[] { PlatformModuleFlags.PosCore, PlatformModuleFlags.Kds, PlatformModuleFlags.Khata },
                    roleDeviceLimits = new Dictionary<StaffRole, int>
                    {
                        [StaffRole.Owner] = 2,
                        [StaffRole.Manager] = 2,
                        [StaffRole.Cashier] = 4
                    },
                    validDays = 365,
                    graceDays = 7
                })
            };
            issueReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
            var issueResp = await _client.SendAsync(issueReq);
            Assert.Equal(HttpStatusCode.OK, issueResp.StatusCode);

            var issueJson = await issueResp.Content.ReadFromJsonAsync<JsonElement>();
            var pubKey = Convert.FromBase64String(issueJson.GetProperty("publicKeyBase64").GetString()!);
            var bundle = issueJson.GetProperty("signedBundle").Deserialize<SignedEntitlementBundle>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            Assert.True(Ed25519LicenseAuthority.VerifySignature(bundle, pubKey));

            // 7. Admin publishes signed release metadata
            using var relReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/releases")
            {
                Content = JsonContent.Create(new
                {
                    channel = "stable",
                    platform = "windows-x64-msix",
                    version = "0.6.0",
                    sha256Hex = new string('a', 64)
                })
            };
            relReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
            var relResp = await _client.SendAsync(relReq);
            Assert.Equal(HttpStatusCode.OK, relResp.StatusCode);

            // 8. Negative Gate: Platform Admin receives 403/404 on EVERY restaurant data / tenant route
            foreach (var route in new[]
            {
                "/api/v1/tenants/me/outlets",
                "/api/v1/bills",
                "/api/v1/menus",
                "/api/v1/customers",
                "/api/v1/attendance",
                "/api/v1/khata",
                "/api/v1/admin/restaurant-data"
            })
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, route);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
                var resp = await _client.SendAsync(req);
                Assert.True(resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"Expected 403/404 on {route}, got {(int)resp.StatusCode}");
            }

            // 9. Negative Gate: Tenant Owner receives 403 on Platform Admin routes
            foreach (var adminRoute in new[] { "/api/v1/admin/tenants", "/api/v1/admin/heartbeats", "/api/v1/admin/releases" })
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, adminRoute);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
                var resp = await _client.SendAsync(req);
                Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
            }
        }
        finally
        {
            await using var cleanupConn = new NpgsqlConnection(_adminConn);
            await cleanupConn.OpenAsync();
            await using (var delAdmin = new NpgsqlCommand("DELETE FROM control_admin.platform_admins WHERE admin_id = @aid;", cleanupConn))
            {
                delAdmin.Parameters.AddWithValue("aid", adminId);
                await delAdmin.ExecuteNonQueryAsync();
            }
            await using (var delRel = new NpgsqlCommand("DELETE FROM control_admin.release_artifacts WHERE version = '0.6.0' AND platform = 'windows-x64-msix';", cleanupConn))
            {
                await delRel.ExecuteNonQueryAsync();
            }
            if (tenantId.HasValue)
            {
                await using var delTenant = new NpgsqlCommand("DELETE FROM public.tenants WHERE tenant_id = @tid;", cleanupConn);
                delTenant.Parameters.AddWithValue("tid", tenantId.Value);
                await delTenant.ExecuteNonQueryAsync();
            }
        }
    }
}
