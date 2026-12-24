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

            // 10. SaaS Admin creates Owner Cloud Account -> Owner syncs live orders -> Remote Dashboard -> Admin Revoke Kill-Switch -> Restore!
            var ownerUser = $"owner_{adminId:N}"[..16];
            using var createOwnerReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/tenants/{tenantId.Value}/owner-account")
            {
                Content = JsonContent.Create(new { username = ownerUser, password = "OwnerPass!2026", displayName = "Crown Owner" })
            };
            createOwnerReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(createOwnerReq)).StatusCode);

            var ownerLoginResp = await _client.PostAsJsonAsync("/api/v1/owner/auth/login", new { username = ownerUser, password = "OwnerPass!2026" });
            Assert.Equal(HttpStatusCode.OK, ownerLoginResp.StatusCode);
            var ownerLoginJson = await ownerLoginResp.Content.ReadFromJsonAsync<JsonElement>();
            var cloudOwnerToken = ownerLoginJson.GetProperty("accessToken").GetString()!;

            // Sync compact outbox batch to Shared Cloud PG16 DB
            using var syncReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/owner/cloud/sync")
            {
                Content = JsonContent.Create(new
                {
                    outletId,
                    outletName = "Bandra Flagship",
                    posProfile = "FULL_DINE_IN_TABLE",
                    appVersion = "1.0.1-test",
                    menuItemCount = 12,
                    activeTablesCount = 3,
                    pendingOutboxCount = 1,
                    todayOrdersCount = 1,
                    todayGrossSalesMinor = 42000L,
                    todayTaxMinor = 2000L,
                    recentOrders = new[]
                    {
                        new { localOrderRef = "ORD-CLOUD-1", channel = "DINE_IN", orderTotalMinor = 42000L, taxMinor = 2000L, itemCount = 2, status = "SETTLED", occurredAtUtc = DateTimeOffset.UtcNow }
                    }
                })
            };
            syncReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cloudOwnerToken);
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(syncReq)).StatusCode);

            // Owner reads remote multi-outlet cloud dashboard cleanly
            using var dashReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/owner/cloud/dashboard");
            dashReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cloudOwnerToken);
            var dashResp = await _client.SendAsync(dashReq);
            Assert.Equal(HttpStatusCode.OK, dashResp.StatusCode);
            var dashJson = await dashResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(42000L, dashJson.GetProperty("totals").GetProperty("totalGrossSalesMinorToday").GetInt64());

            // Admin Revokes Access -> Lease Check reports REVOKED and Cloud Sync rejects 403!
            using var revReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/tenants/{tenantId.Value}/revoke")
            {
                Content = JsonContent.Create(new { reason = "Overdue invoice" })
            };
            revReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(revReq)).StatusCode);

            using var leaseReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/license/lease-check")
            {
                Content = JsonContent.Create(new { outletId, appVersion = "1.0.1-test" })
            };
            leaseReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cloudOwnerToken);
            var leaseJson = await (await _client.SendAsync(leaseReq)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("REVOKED", leaseJson.GetProperty("status").GetString());

            using var blockedSync = new HttpRequestMessage(HttpMethod.Post, "/api/v1/owner/cloud/sync")
            {
                Content = JsonContent.Create(new { outletId, outletName = "Bandra Flagship", menuItemCount = 12, todayOrdersCount = 2, todayGrossSalesMinor = 50000L, todayTaxMinor = 2500L })
            };
            blockedSync.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cloudOwnerToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(blockedSync)).StatusCode);

            // Admin Restores Access -> Lease Check returns ACTIVE!
            using var restoreReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/tenants/{tenantId.Value}/restore");
            restoreReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(restoreReq)).StatusCode);

            using var leaseReq2 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/license/lease-check")
            {
                Content = JsonContent.Create(new { outletId, appVersion = "1.0.1-test" })
            };
            leaseReq2.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cloudOwnerToken);
            var leaseJson2 = await (await _client.SendAsync(leaseReq2)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("ACTIVE", leaseJson2.GetProperty("status").GetString());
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

    [Fact]
    public async Task Step0_7_Client_Portal_Cannot_Reach_Admin_Routes_And_Enforces_7Stage_State_Machine()
    {
        Assert.NotNull(_client);
        var adminId = Guid.NewGuid();
        var adminUser = $"ops-{adminId:N}"[..16];
        var adminPass = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var (hash, salt) = PlatformAdminAuthenticator.HashPassword(adminPass);
        var totpSecret = PlatformAdminAuthenticator.GenerateTotpSecretBase32();

        await using (var conn = new NpgsqlConnection(_adminConn))
        {
            await conn.OpenAsync();
            await using var ins = new NpgsqlCommand(
                @"INSERT INTO control_admin.platform_admins
                  (admin_id, username, display_name, password_hash, password_salt, mfa_required, totp_secret_base32)
                  VALUES (@id, @u, 'Ops Admin', @h, @s, TRUE, @totp);",
                conn);
            ins.Parameters.AddWithValue("id", adminId);
            ins.Parameters.AddWithValue("u", adminUser);
            ins.Parameters.AddWithValue("h", hash);
            ins.Parameters.AddWithValue("s", salt);
            ins.Parameters.AddWithValue("totp", totpSecret);
            await ins.ExecuteNonQueryAsync();
        }

        Guid? tenantId = null;
        try
        {
            // 1. Public-client Nginx zone header blocks all Admin routes cleanly with 404
            using (var blockedZoneReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/auth/bootstrap-status"))
            {
                blockedZoneReq.Headers.Add("X-Pinnacle-Zone", "public-client");
                Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(blockedZoneReq)).StatusCode);
            }

            // 2. Stage 2: Client Register assigns RESTAURANT_OWNER + tenant
            var ownerEmail = $"owner-{Guid.NewGuid():N}@bistro.test";
            var ownerPass = "ClientPass!998";
            var regResp = await _client.PostAsJsonAsync("/api/v1/client/auth/register", new
            {
                fullName = "Rohan Kulkarni",
                email = ownerEmail,
                password = ownerPass,
                phone = "+919800001122",
                restaurantBrandName = "Saffron Leaf"
            });
            Assert.Equal(HttpStatusCode.Created, regResp.StatusCode);
            var regJson = await regResp.Content.ReadFromJsonAsync<JsonElement>();
            tenantId = regJson.GetProperty("tenantId").GetGuid();
            var ownerToken = regJson.GetProperty("accessToken").GetString()!;

            // 3. Owner credentials rejected on Admin Login AND Owner JWT rejected 403 on Admin Queue
            var ownerAtAdminLogin = await _client.PostAsJsonAsync("/api/v1/admin/auth/login", new
            {
                username = ownerEmail,
                password = ownerPass,
                totpCode = "000000"
            });
            Assert.Equal(HttpStatusCode.Unauthorized, ownerAtAdminLogin.StatusCode);

            using (var ownerAtAdminApi = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/license-requests"))
            {
                ownerAtAdminApi.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
                Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(ownerAtAdminApi)).StatusCode);
            }

            // 4. Stage 3 & 4: Requirements -> Paid Submit -> PENDING_APPROVAL (downloads locked!)
            using var draftReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/client/license-request")
            {
                Content = JsonContent.Create(new
                {
                    posProfile = "QUICK_SERVICE_COUNTER",
                    enabledModules = new[] { "pos_core", "kds", "menu_media", "ebill" },
                    primaryOutletName = "Saffron Express"
                })
            };
            draftReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
            var draftResp = await _client.SendAsync(draftReq);
            Assert.Equal(HttpStatusCode.OK, draftResp.StatusCode);
            var requestId = (await draftResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("requestId").GetGuid();

            using (var dlLocked = new HttpRequestMessage(HttpMethod.Get, "/api/v1/client/software-downloads"))
            {
                dlLocked.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
                var dlJson = await (await _client.SendAsync(dlLocked)).Content.ReadFromJsonAsync<JsonElement>();
                Assert.False(dlJson.GetProperty("unlocked").GetBoolean());
            }

            using var submitReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/client/license-request/submit")
            {
                Content = JsonContent.Create(new { requestId, planType = "PAID_PREMIUM", paymentGateway = "RAZORPAY" })
            };
            submitReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
            var submitJson = await (await _client.SendAsync(submitReq)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("PENDING_APPROVAL", submitJson.GetProperty("status").GetString());

            // 5. Stage 5: Admin MFA Login & Approve -> APPROVED_AWAITING_ACTIVATION + LicenseKey
            var liveTotp = PlatformAdminAuthenticator.ComputeTotpCode(totpSecret, DateTimeOffset.UtcNow);
            var admLoginResp = await _client.PostAsJsonAsync("/api/v1/admin/auth/login", new { username = adminUser, password = adminPass, totpCode = liveTotp });
            Assert.Equal(HttpStatusCode.OK, admLoginResp.StatusCode);
            var admToken = (await admLoginResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

            using var approveReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/license-requests/{requestId}/approve")
            {
                Content = JsonContent.Create(new { reviewNotes = "Verified test approval" })
            };
            approveReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", admToken);
            var approveJson = await (await _client.SendAsync(approveReq)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("APPROVED_AWAITING_ACTIVATION", approveJson.GetProperty("status").GetString());
            var licenseKey = approveJson.GetProperty("licenseKey").GetString()!;

            // 6. Stage 6: Signed Downloads unlocked & include 1-click native desktop installer (tampered link returns 403)
            using (var dlOk = new HttpRequestMessage(HttpMethod.Get, "/api/v1/client/software-downloads"))
            {
                dlOk.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
                var dlJson = await (await _client.SendAsync(dlOk)).Content.ReadFromJsonAsync<JsonElement>();
                Assert.True(dlJson.GetProperty("unlocked").GetBoolean());
                var artifacts = dlJson.GetProperty("artifacts").EnumerateArray().ToArray();
                Assert.Equal("desktop-native-installer", artifacts[0].GetProperty("artifactId").GetString());
                Assert.Equal("PINNACLE-Desktop-Setup.exe", artifacts[0].GetProperty("fileName").GetString());
                Assert.Contains(artifacts, a => a.GetProperty("artifactId").GetString() == "desktop-master-setup");

                var signedUrl = artifacts[0].GetProperty("signedDownloadUrl").GetString()!;
                Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync(signedUrl + "deadbeef")).StatusCode);
            }

            // 7. Stage 7: Master App Activation -> transitions APPROVED_AWAITING_ACTIVATION -> ACTIVE
            var activateResp = await _client.PostAsJsonAsync("/api/v1/license/master-activate", new
            {
                emailOrUsername = ownerEmail,
                password = ownerPass,
                licenseKey,
                deviceName = "POS-COUNTER-01"
            });
            Assert.Equal(HttpStatusCode.OK, activateResp.StatusCode);
            var actJson = await activateResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("ACTIVE", actJson.GetProperty("status").GetString());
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
            if (tenantId.HasValue)
            {
                await using var delTenant = new NpgsqlCommand("DELETE FROM public.tenants WHERE tenant_id = @tid;", cleanupConn);
                delTenant.Parameters.AddWithValue("tid", tenantId.Value);
                await delTenant.ExecuteNonQueryAsync();
            }
        }
    }
}
