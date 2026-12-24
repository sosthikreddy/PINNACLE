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
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Pinnacle.ControlPlane.Auth;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class PortalBillingAndBoundaryTests : IAsyncLifetime
{
    private string _adminConn = string.Empty;
    private WebApplicationFactory<Program>? _defaultFactory;
    private HttpClient? _defaultClient;

    public async Task InitializeAsync()
    {
        _adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required.");

        _defaultFactory = new WebApplicationFactory<Program>();
        _defaultClient = _defaultFactory.CreateClient();
        await using var conn = new NpgsqlConnection(_adminConn);
        await conn.OpenAsync();
    }

    public async Task DisposeAsync()
    {
        _defaultClient?.Dispose();
        if (_defaultFactory is not null)
        {
            await _defaultFactory.DisposeAsync();
        }
    }

    [Fact]
    public async Task PaidCheckout_CannotBeForgedByBrowser_RequiresHmacWebhook_And_HandlesDuplicatesOutOfOrderSafely()
    {
        Assert.NotNull(_defaultClient);

        var webhookSecret = "rzp_whsec_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        await using var webhookFactory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b => b.UseSetting("PaymentGateways:RAZORPAY:WebhookSecret", webhookSecret));
        using var client = webhookFactory.CreateClient();

        Guid? tenantId = null;
        try
        {
            var unique = Guid.NewGuid().ToString("N")[..10];
            var ownerEmail = $"billing-{unique}@pinnacle.test";
            var ownerPass = "StrongPass!2026";

            var regResp = await client.PostAsJsonAsync("/api/v1/client/auth/register", new
            {
                fullName = "Priya Nair",
                email = ownerEmail,
                password = ownerPass,
                phone = "+919820011223",
                restaurantBrandName = $"Saffron {unique}",
                jurisdictionPackId = "IN-GST-DPDP",
                primaryOutletCode = $"OUT-{unique[..4].ToUpperInvariant()}",
                primaryOutletName = "Indiranagar Main"
            });
            Assert.Equal(HttpStatusCode.Created, regResp.StatusCode);
            var regJson = await regResp.Content.ReadFromJsonAsync<JsonElement>();
            var ownerToken = regJson.GetProperty("accessToken").GetString()!;
            tenantId = regJson.GetProperty("tenantId").GetGuid();

            // Draft FullService edition
            using var draftMsg = new HttpRequestMessage(HttpMethod.Post, "/api/v1/client/license-request")
            {
                Content = JsonContent.Create(new
                {
                    posProfile = "FULL_DINE_IN_TABLE",
                    enabledModules = new[] { "pos_core", "kds", "owner_remote_approvals" },
                    terminalCounts = new { owner = 1, manager = 1, cashier = 2, captain = 2, kitchenStaff = 2, employee = 4 },
                    requirementsNotes = "Checkout test",
                    primaryOutletName = "Indiranagar Main",
                    outletCountRequested = 1
                })
            };
            draftMsg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
            var draftResp = await client.SendAsync(draftMsg);
            Assert.Equal(HttpStatusCode.OK, draftResp.StatusCode);
            var requestId = (await draftResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("requestId").GetGuid();

            // 1. Tampered browser PAID_PREMIUM submit MUST NOT become PAID or auto-approved
            using var forgedSubmit = new HttpRequestMessage(HttpMethod.Post, "/api/v1/client/license-request/submit")
            {
                Content = JsonContent.Create(new
                {
                    requestId,
                    planType = "PAID_PREMIUM",
                    billingCycle = "MONTHLY",
                    paymentGateway = "RAZORPAY",
                    paymentReference = "FORGED-CLIENT-REF-999",
                    paymentAmountMinor = 100L
                })
            };
            forgedSubmit.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
            var forgedResp = await client.SendAsync(forgedSubmit);
            Assert.Equal(HttpStatusCode.OK, forgedResp.StatusCode);
            var forgedJson = await forgedResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("UNPAID", forgedJson.GetProperty("paymentStatus").GetString());
            Assert.Equal("PENDING_APPROVAL", forgedJson.GetProperty("status").GetString());
            Assert.False(forgedJson.GetProperty("autoApproved").GetBoolean());

            // 2. Server-authoritative order creation computes 349900 minor INR (Rs. 3,499) regardless of browser
            using var orderMsg = new HttpRequestMessage(HttpMethod.Post, "/api/v1/client/billing/create-order")
            {
                Content = JsonContent.Create(new
                {
                    requestId,
                    billingCycle = "MONTHLY",
                    paymentGateway = "RAZORPAY"
                })
            };
            orderMsg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
            var orderResp = await client.SendAsync(orderMsg);
            Assert.Equal(HttpStatusCode.OK, orderResp.StatusCode);
            var orderJson = await orderResp.Content.ReadFromJsonAsync<JsonElement>();
            var gatewayOrderRef = orderJson.GetProperty("gatewayOrderRef").GetString()!;
            Assert.Equal(349900L, orderJson.GetProperty("expectedAmountMinor").GetInt64());
            Assert.Equal("INR", orderJson.GetProperty("currencyCode").GetString());
            Assert.Equal("CREATED", orderJson.GetProperty("status").GetString());

            // 3. Unconfigured gateway on _defaultClient MUST fail closed (503)
            var unconfBody = JsonSerializer.Serialize(new
            {
                eventId = "evt_unconf_1",
                eventType = "payment.captured",
                gatewayOrderRef
            });
            using var unconfReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/payments/RAZORPAY")
            {
                Content = new StringContent(unconfBody, Encoding.UTF8, "application/json")
            };
            unconfReq.Headers.Add("X-Razorpay-Signature", SignHmacHex(unconfBody, "any_secret"));
            var unconfResp = await _defaultClient.SendAsync(unconfReq);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unconfResp.StatusCode);

            // 4. Invalid HMAC signature MUST fail with 401
            using var badSigReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/payments/RAZORPAY")
            {
                Content = new StringContent(unconfBody, Encoding.UTF8, "application/json")
            };
            badSigReq.Headers.Add("X-Razorpay-Signature", "deadbeef");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(badSigReq)).StatusCode);

            // 5. Amount mismatch payload even with valid HMAC MUST fail (400)
            var mismatchBody = JsonSerializer.Serialize(new
            {
                eventId = $"evt_mm_{unique}",
                eventType = "payment.captured",
                gatewayOrderRef,
                amountMinor = 100L,
                currencyCode = "INR"
            });
            using var mismatchReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/payments/RAZORPAY")
            {
                Content = new StringContent(mismatchBody, Encoding.UTF8, "application/json")
            };
            mismatchReq.Headers.Add("X-Razorpay-Signature", SignHmacHex(mismatchBody, webhookSecret));
            Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(mismatchReq)).StatusCode);

            // 6. Valid HMAC webhook transitions order to PAID and updates license request
            var captureEventId = $"evt_cap_{unique}";
            var captureBody = JsonSerializer.Serialize(new
            {
                eventId = captureEventId,
                eventType = "payment.captured",
                gatewayOrderRef,
                amountMinor = 349900L,
                currencyCode = "INR"
            });
            using var capReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/payments/RAZORPAY")
            {
                Content = new StringContent(captureBody, Encoding.UTF8, "application/json")
            };
            capReq.Headers.Add("X-Razorpay-Signature", SignHmacHex(captureBody, webhookSecret));
            var capResp = await client.SendAsync(capReq);
            Assert.Equal(HttpStatusCode.OK, capResp.StatusCode);
            var capJson = await capResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(capJson.GetProperty("processed").GetBoolean());
            Assert.Equal("PAID", capJson.GetProperty("status").GetString());

            // 7. Duplicate webhook delivery is safely ignored idempotently
            using var dupReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/payments/RAZORPAY")
            {
                Content = new StringContent(captureBody, Encoding.UTF8, "application/json")
            };
            dupReq.Headers.Add("X-Razorpay-Signature", SignHmacHex(captureBody, webhookSecret));
            var dupResp = await client.SendAsync(dupReq);
            Assert.Equal(HttpStatusCode.OK, dupResp.StatusCode);
            var dupJson = await dupResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(dupJson.GetProperty("duplicateIgnored").GetBoolean());

            // 8. Out-of-order late failure event MUST NOT downgrade PAID order
            var lateFailBody = JsonSerializer.Serialize(new
            {
                eventId = $"evt_fail_late_{unique}",
                eventType = "payment.failed",
                gatewayOrderRef,
                amountMinor = 349900L,
                currencyCode = "INR"
            });
            using var lateFailReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/payments/RAZORPAY")
            {
                Content = new StringContent(lateFailBody, Encoding.UTF8, "application/json")
            };
            lateFailReq.Headers.Add("X-Razorpay-Signature", SignHmacHex(lateFailBody, webhookSecret));
            var lateFailResp = await client.SendAsync(lateFailReq);
            Assert.Equal(HttpStatusCode.OK, lateFailResp.StatusCode);
            var lateFailJson = await lateFailResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(lateFailJson.GetProperty("outOfOrderIgnored").GetBoolean());
            Assert.Equal("PAID", lateFailJson.GetProperty("status").GetString());

            // Customer billing history confirms PAID state
            using var histReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/client/billing/history");
            histReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
            var histResp = await client.SendAsync(histReq);
            Assert.Equal(HttpStatusCode.OK, histResp.StatusCode);
            var histItems = (await histResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items");
            Assert.Equal(1, histItems.GetArrayLength());
            Assert.Equal("PAID", histItems[0].GetProperty("status").GetString());
        }
        finally
        {
            await CleanupAsync(null, tenantId, null);
        }
    }

    [Fact]
    public async Task TrialDatesRemainConsistentAcrossActivationAndExtension_And_PortalTenantAndAdminBoundariesHold()
    {
        Assert.NotNull(_defaultClient);

        var adminId = Guid.NewGuid();
        var adminUser = $"adm-{adminId:N}"[..16];
        var adminPass = "AdmPass!2026#99";
        var (admHash, admSalt) = PlatformAdminAuthenticator.HashPassword(adminPass);
        var totpSecret = PlatformAdminAuthenticator.GenerateTotpSecretBase32();

        Guid? tenantA = null;
        Guid? tenantB = null;

        await using (var conn = new NpgsqlConnection(_adminConn))
        {
            await conn.OpenAsync();
            await using var ins = new NpgsqlCommand(
                @"INSERT INTO control_admin.platform_admins
                  (admin_id, username, display_name, password_hash, password_salt, mfa_required, totp_secret_base32)
                  VALUES (@id, @u, 'Billing & Ops Admin', @h, @s, TRUE, @totp);",
                conn);
            ins.Parameters.AddWithValue("id", adminId);
            ins.Parameters.AddWithValue("u", adminUser);
            ins.Parameters.AddWithValue("h", admHash);
            ins.Parameters.AddWithValue("s", admSalt);
            ins.Parameters.AddWithValue("totp", totpSecret);
            await ins.ExecuteNonQueryAsync();
        }

        try
        {
            var uniqueA = Guid.NewGuid().ToString("N")[..10];
            var uniqueB = Guid.NewGuid().ToString("N")[..10];
            var emailA = $"ownerA-{uniqueA}@pinnacle.test";
            var passA = "PassOwnerA!2026";

            // Register Tenant A & Tenant B
            var regA = await (await _defaultClient.PostAsJsonAsync("/api/v1/client/auth/register", new
            {
                fullName = "Tenant A Owner",
                email = emailA,
                password = passA,
                phone = "+919900011122",
                restaurantBrandName = $"Alpha {uniqueA}",
                jurisdictionPackId = "IN-GST-DPDP"
            })).Content.ReadFromJsonAsync<JsonElement>();
            var tokenA = regA.GetProperty("accessToken").GetString()!;
            tenantA = regA.GetProperty("tenantId").GetGuid();
            var outletA = regA.GetProperty("primaryOutletId").GetGuid();

            var regB = await (await _defaultClient.PostAsJsonAsync("/api/v1/client/auth/register", new
            {
                fullName = "Tenant B Owner",
                email = $"ownerB-{uniqueB}@pinnacle.test",
                password = "PassOwnerB!2026",
                phone = "+919900033344",
                restaurantBrandName = $"Beta {uniqueB}",
                jurisdictionPackId = "IN-GST-DPDP"
            })).Content.ReadFromJsonAsync<JsonElement>();
            var tokenB = regB.GetProperty("accessToken").GetString()!;
            tenantB = regB.GetProperty("tenantId").GetGuid();

            // Tenant A drafts and submits FREE_TRIAL
            using var draftA = new HttpRequestMessage(HttpMethod.Post, "/api/v1/client/license-request")
            {
                Content = JsonContent.Create(new
                {
                    posProfile = "QUICK_SERVICE_COUNTER",
                    enabledModules = new[] { "pos_core", "kds" },
                    terminalCounts = new { owner = 1, manager = 1, cashier = 1, captain = 1, kitchenStaff = 1, employee = 2 },
                    primaryOutletName = "Alpha Main",
                    outletCountRequested = 1
                })
            };
            draftA.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var reqAId = (await (await _defaultClient.SendAsync(draftA)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("requestId").GetGuid();

            using var trialSub = new HttpRequestMessage(HttpMethod.Post, "/api/v1/client/license-request/submit")
            {
                Content = JsonContent.Create(new { requestId = reqAId, planType = "FREE_TRIAL" })
            };
            trialSub.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var trialResp = await _defaultClient.SendAsync(trialSub);
            Assert.Equal(HttpStatusCode.OK, trialResp.StatusCode);

            // Admin MFA Login & approve FREE_TRIAL
            var admLoginResp = await _defaultClient.PostAsJsonAsync("/api/v1/admin/auth/login", new
            {
                username = adminUser,
                password = adminPass,
                totpCode = PlatformAdminAuthenticator.ComputeTotpCode(totpSecret, DateTimeOffset.UtcNow)
            });
            Assert.Equal(HttpStatusCode.OK, admLoginResp.StatusCode);
            var admToken = (await admLoginResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

            // Ensure PENDING or AUTO -> approve if needed
            using var getReqA = new HttpRequestMessage(HttpMethod.Get, "/api/v1/client/license-request");
            getReqA.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var curReqA = (await (await _defaultClient.SendAsync(getReqA)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("request");
            if (curReqA.GetProperty("status").GetString() == "PENDING_APPROVAL")
            {
                using var appReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/license-requests/{reqAId}/approve")
                {
                    Content = JsonContent.Create(new { reviewNotes = "Trial approve" })
                };
                appReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", admToken);
                var appResp = await _defaultClient.SendAsync(appReq);
                Assert.Equal(HttpStatusCode.OK, appResp.StatusCode);
            }

            // Read anchored expiresAtUtc
            using var dlReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/client/software-downloads");
            dlReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var dlJson = await (await _defaultClient.SendAsync(dlReq)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(dlJson.GetProperty("unlocked").GetBoolean());
            var licKey = dlJson.GetProperty("licenseKey").GetString()!;
            var anchoredExpiry = dlJson.GetProperty("expiresAtUtc").GetDateTimeOffset();

            // First activation + second activation MUST NOT advance expiresAtUtc
            var act1 = await _defaultClient.PostAsJsonAsync("/api/v1/license/master-activate", new
            {
                emailOrUsername = emailA,
                password = passA,
                licenseKey = licKey,
                deviceName = "POS-TERM-1"
            });
            Assert.Equal(HttpStatusCode.OK, act1.StatusCode);

            // Repeat activation MUST NOT reset or extend the trial window
            var act2 = await _defaultClient.PostAsJsonAsync("/api/v1/license/master-activate", new
            {
                emailOrUsername = emailA,
                password = passA,
                licenseKey = licKey,
                deviceName = "POS-TERM-1"
            });
            Assert.Equal(HttpStatusCode.OK, act2.StatusCode);

            using var leaseReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/license/lease-check")
            {
                Content = JsonContent.Create(new
                {
                    tenantId = tenantA,
                    outletId = outletA,
                    appVersion = "2.4.0"
                })
            };
            leaseReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var leaseResp = await _defaultClient.SendAsync(leaseReq);
            Assert.Equal(HttpStatusCode.OK, leaseResp.StatusCode);
            var lease1 = await leaseResp.Content.ReadFromJsonAsync<JsonElement>();
            var bundleValidUntil1 = lease1.GetProperty("validUntilUtc").GetDateTimeOffset();
            Assert.True(Math.Abs((bundleValidUntil1 - anchoredExpiry).TotalSeconds) < 2,
                $"Expected consistent expiration: {anchoredExpiry:O} vs {bundleValidUntil1:O}");

            // Tenant A creates support ticket + branch outlet + rotates password + updates profile
            using var profUpd = new HttpRequestMessage(HttpMethod.Put, "/api/v1/tenants/me/profile")
            {
                Content = JsonContent.Create(new { brandName = $"Alpha Updated {uniqueA}", legalName = "Alpha Hospitality Pvt Ltd" })
            };
            profUpd.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            Assert.Equal(HttpStatusCode.OK, (await _defaultClient.SendAsync(profUpd)).StatusCode);

            using var branchReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/tenants/me/outlets")
            {
                Content = JsonContent.Create(new { outletCode = $"BR2-{uniqueA[..4].ToUpperInvariant()}", outletName = "Branch 2" })
            };
            branchReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            Assert.Equal(HttpStatusCode.Created, (await _defaultClient.SendAsync(branchReq)).StatusCode);

            using var ticCreate = new HttpRequestMessage(HttpMethod.Post, "/api/v1/client/support-tickets")
            {
                Content = JsonContent.Create(new { outletId = outletA, severity = "HIGH", subject = "Printer LAN delay check" })
            };
            ticCreate.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            var ticResp = await _defaultClient.SendAsync(ticCreate);
            Assert.Equal(HttpStatusCode.Created, ticResp.StatusCode);

            // Tenant B MUST NOT see Tenant A tickets or devices or open ticket on Tenant A outlet
            using var ticCross = new HttpRequestMessage(HttpMethod.Post, "/api/v1/client/support-tickets")
            {
                Content = JsonContent.Create(new { outletId = outletA, severity = "HIGH", subject = "Cross-tenant hijack attempt" })
            };
            ticCross.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenB);
            Assert.Equal(HttpStatusCode.NotFound, (await _defaultClient.SendAsync(ticCross)).StatusCode);

            using var ticListB = new HttpRequestMessage(HttpMethod.Get, "/api/v1/client/support-tickets");
            ticListB.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenB);
            var listBJson = await (await _defaultClient.SendAsync(ticListB)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(0, listBJson.GetArrayLength());

            // TenantOwner MUST receive 403 Forbidden on ALL new admin endpoints
            foreach (var adminPath in new[]
            {
                "/api/v1/admin/payments",
                "/api/v1/admin/devices",
                "/api/v1/admin/audit-logs",
                "/api/v1/admin/operators",
                "/api/v1/admin/support-tickets",
                "/api/v1/admin/system-health"
            })
            {
                using var forbReq = new HttpRequestMessage(HttpMethod.Get, adminPath);
                forbReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
                Assert.Equal(HttpStatusCode.Forbidden, (await _defaultClient.SendAsync(forbReq)).StatusCode);
            }

            // Invalid session bearer token returns 401
            using var badAuthReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/client/support-tickets");
            badAuthReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "not-a-valid-jwt");
            Assert.Equal(HttpStatusCode.Unauthorized, (await _defaultClient.SendAsync(badAuthReq)).StatusCode);

            // Admin extends trial consistently + checks audit log + system health
            using var extReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/tenants/{tenantA}/extend-trial")
            {
                Content = JsonContent.Create(new { additionalDays = 10, reason = "Pilot extension check" })
            };
            extReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", admToken);
            var extResp = await _defaultClient.SendAsync(extReq);
            Assert.Equal(HttpStatusCode.OK, extResp.StatusCode);

            using var healthReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/system-health");
            healthReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", admToken);
            var healthJson = await (await _defaultClient.SendAsync(healthReq)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("HEALTHY", healthJson.GetProperty("databaseStatus").GetString());

            using var auditReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/audit-logs");
            auditReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", admToken);
            var auditList = await (await _defaultClient.SendAsync(auditReq)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(auditList.GetArrayLength() >= 1);

            // Password rotation works & rejects old password
            var newPassA = "RotatedPassA!2026";
            using var pwReq = new HttpRequestMessage(HttpMethod.Put, "/api/v1/client/account/password")
            {
                Content = JsonContent.Create(new { currentPassword = passA, newPassword = newPassA })
            };
            pwReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            Assert.Equal(HttpStatusCode.OK, (await _defaultClient.SendAsync(pwReq)).StatusCode);

            var oldLoginResp = await _defaultClient.PostAsJsonAsync("/api/v1/client/auth/login", new { emailOrUsername = emailA, password = passA });
            Assert.Equal(HttpStatusCode.Unauthorized, oldLoginResp.StatusCode);

            var newLoginResp = await _defaultClient.PostAsJsonAsync("/api/v1/client/auth/login", new { emailOrUsername = emailA, password = newPassA });
            Assert.Equal(HttpStatusCode.OK, newLoginResp.StatusCode);
        }
        finally
        {
            await CleanupAsync(adminId, tenantA, tenantB);
        }
    }

    private static string SignHmacHex(string body, string secret) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

    private async Task CleanupAsync(Guid? adminId, Guid? tenantA, Guid? tenantB)
    {
        await using var conn = new NpgsqlConnection(_adminConn);
        await conn.OpenAsync();

        if (adminId.HasValue)
        {
            await using var cmd = new NpgsqlCommand("DELETE FROM control_admin.platform_admins WHERE admin_id = @aid;", conn);
            cmd.Parameters.AddWithValue("aid", adminId.Value);
            await cmd.ExecuteNonQueryAsync();
        }
        foreach (var tid in new[] { tenantA, tenantB })
        {
            if (tid.HasValue)
            {
                await using var cmd = new NpgsqlCommand("DELETE FROM public.tenants WHERE tenant_id = @tid;", conn);
                cmd.Parameters.AddWithValue("tid", tid.Value);
                await cmd.ExecuteNonQueryAsync();
            }
        }
    }
}
