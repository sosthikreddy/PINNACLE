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
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pinnacle.Data.Customers;
using Pinnacle.Data.Migrations;
using Pinnacle.Data.Payments;
using Pinnacle.Data.Pos;
using Pinnacle.Data.Security;
using Pinnacle.Domain.Enums;
using Pinnacle.Hal.Payments;
using Pinnacle.LocalQrHost;
using Pinnacle.Security.Webhooks;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class PaymentWebhookHttpSecurityTests : IAsyncLifetime
{
    private const string TestOwnerPin = "824193";

    private string _adminConn = string.Empty;
    private string _dbName = string.Empty;
    private string _outletConn = string.Empty;
    private string _tempDir = string.Empty;
    private Guid _tenantA;
    private Guid _outletA;
    private Guid _tenantB;
    private Guid _outletB;

    private WebApplicationFactory<Pinnacle.LocalQrHost.Program>? _prodFactory;
    private HttpClient? _client;

    public async Task InitializeAsync()
    {
        _adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(_adminConn))
        {
            throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required for Section 5.2 tests.");
        }

        _dbName = $"pinnacle_sec52_{Guid.NewGuid():N}";
        _tempDir = Path.Combine(Path.GetTempPath(), _dbName);
        Directory.CreateDirectory(_tempDir);
        _tenantA = Guid.NewGuid();
        _outletA = Guid.NewGuid();
        _tenantB = Guid.NewGuid();
        _outletB = Guid.NewGuid();

        _outletConn = new NpgsqlConnectionStringBuilder(_adminConn) { Database = _dbName }.ConnectionString;
        await using (var mConn = new NpgsqlConnection(_adminConn))
        {
            await mConn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{_dbName}\";", mConn);
            await cmd.ExecuteNonQueryAsync();
        }

        await OutletSchemaBootstrapper.ApplyAllOutletMigrationsAsync(_outletConn);

        await using (var oConn = new NpgsqlConnection(_outletConn))
        {
            await oConn.OpenAsync();
            await using var seed = new NpgsqlCommand(
                """
                INSERT INTO public.tenants (tenant_id, legal_name, brand_name, country_code, state_or_region, jurisdiction_pack_id, compliance_accepted_at_utc)
                VALUES (@ta, 'Pay Bistro A', 'Brand A', 'IN', 'KA', 'IN-GST-DPDP', NOW()),
                       (@tb, 'Pay Bistro B', 'Brand B', 'IN', 'MH', 'IN-GST-DPDP', NOW());
                INSERT INTO public.outlets (outlet_id, tenant_id, outlet_code, display_name, country_code, state_or_region, jurisdiction_pack_id)
                VALUES (@oa, @ta, 'PAY-A', 'Pay Bistro A', 'IN', 'KA', 'IN-GST-DPDP'),
                       (@ob, @tb, 'PAY-B', 'Pay Bistro B', 'IN', 'MH', 'IN-GST-DPDP');
                """,
                oConn);
            seed.Parameters.AddWithValue("ta", _tenantA);
            seed.Parameters.AddWithValue("tb", _tenantB);
            seed.Parameters.AddWithValue("oa", _outletA);
            seed.Parameters.AddWithValue("ob", _outletB);
            await seed.ExecuteNonQueryAsync();
        }

        _prodFactory = new WebApplicationFactory<Pinnacle.LocalQrHost.Program>()
            .WithWebHostBuilder(b => b
                .UseEnvironment("Production")
                .UseSetting("PINNACLE_MENU_DATA_DIR", _tempDir)
                .UseSetting("PINNACLE_OWNER_PIN", TestOwnerPin)
                .UseSetting("PINNACLE_OUTLET_PG_CONN", _outletConn)
                .UseSetting("PINNACLE_OUTLET_ID", _outletA.ToString("D"))
                .UseSetting("PINNACLE_OUTLET_TENANT_ID", _tenantA.ToString("D"))
                .ConfigureServices(s => s.AddSingleton<IStartupFilter>(new LoopbackPeerStartupFilter())));
        _client = _prodFactory.CreateClient();

        var lic = _prodFactory!.Services.GetRequiredService<LocalLicenseAndSyncEngine>();
        lic.ActivateWithKit(new ActivationKitPayload(
            TenantId: _tenantA,
            OutletId: _outletA,
            BrandName: "Brand A",
            OutletName: "Pay Bistro A",
            PosProfile: "FULL_DINING",
            CloudControlPlaneUrl: null,
            CloudSyncToken: "sync-tok",
            EnabledModules: ["pos_core", "payments_dynamic_qr_edc", "qr_ordering", "qr_pay_at_table"],
            OfflineMaxDays: 7));
    }

    private sealed class LoopbackPeerStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, nxt) =>
            {
                ctx.Connection.RemoteIpAddress ??= IPAddress.Loopback;
                await nxt();
            });
            next(app);
        };
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_prodFactory is not null)
        {
            await _prodFactory.DisposeAsync();
        }

        if (!string.IsNullOrWhiteSpace(_adminConn) && !string.IsNullOrWhiteSpace(_dbName))
        {
            try
            {
                NpgsqlConnection.ClearAllPools();
                await using var conn = new NpgsqlConnection(_adminConn);
                await conn.OpenAsync();
                await using var term = new NpgsqlCommand(
                    $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{_dbName}' AND pid <> pg_backend_pid();",
                    conn);
                await term.ExecuteNonQueryAsync();
                await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_dbName}\";", conn);
                await drop.ExecuteNonQueryAsync();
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

    private static HttpRequestMessage WithBearer(HttpMethod method, string url, string token, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            req.Content = JsonContent.Create(body);
        }
        return req;
    }

    private async Task<HttpResponseMessage> PostSignedHmacWebhookAsync(
        string providerId,
        byte[] secret,
        long timestampUnix,
        string payloadJson,
        string? signatureOverride = null)
    {
        var raw = Encoding.UTF8.GetBytes(payloadJson);
        var sig = signatureOverride ?? WebhookSignatureValidator.ComputeHmacSha256SignatureHeader(secret, timestampUnix, raw);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/local-pos/payments/webhooks/{providerId}")
        {
            Content = new ByteArrayContent(raw)
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        req.Headers.Add("X-Pinnacle-Signature", sig);
        return await _client!.SendAsync(req);
    }

    [Fact]
    public async Task Section5_2_ProductionPaymentSecurity_EnforcesAllWebhookAndSimulationInvariants()
    {
        // Sign in as Owner with PIN
        var loginResp = await _client!.PostAsJsonAsync("/api/local-pos/auth/owner-pin-login", new MenuPinVerifyRequest(TestOwnerPin));
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        var ownerSession = (await loginResp.Content.ReadFromJsonAsync<OperatorSwitchResult>())!;
        var ownerToken = ownerSession.OperatorToken;

        // Open shift and create two distinct real orders + closed invoices on Outlet A
        using (var openShift = WithBearer(HttpMethod.Post, "/api/local-pos/shifts/open", ownerToken, new OpenShiftHttpRequest(50_000, _outletA)))
        {
            Assert.Equal(HttpStatusCode.OK, (await _client!.SendAsync(openShift)).StatusCode);
        }

        Guid order1Id;
        Guid invoice1Id;
        long invoice1Total;
        using (var ord1Req = WithBearer(HttpMethod.Post, "/api/local-pos/orders/create-kot-and-invoice", ownerToken,
            new LocalOrderCreateKotHttpRequest(null, "T1", "DINE_IN", [new LocalOrderLineSimpleInput("Dosa", 20_000, 1, "Main")])))
        {
            var ord1Resp = await _client.SendAsync(ord1Req);
            Assert.Equal(HttpStatusCode.OK, ord1Resp.StatusCode);
            var doc = await ord1Resp.Content.ReadFromJsonAsync<JsonElement>();
            order1Id = doc.GetProperty("orderId").GetGuid();
            invoice1Id = doc.GetProperty("invoice").GetProperty("invoiceId").GetGuid();
            invoice1Total = doc.GetProperty("invoice").GetProperty("grandTotalMinor").GetInt64();
        }

        Guid invoice2Id;
        using (var ord2Req = WithBearer(HttpMethod.Post, "/api/local-pos/orders/create-kot-and-invoice", ownerToken,
            new LocalOrderCreateKotHttpRequest(null, "T2", "DINE_IN", [new LocalOrderLineSimpleInput("Coffee", 10_000, 1, "Bar")])))
        {
            var ord2Resp = await _client.SendAsync(ord2Req);
            Assert.Equal(HttpStatusCode.OK, ord2Resp.StatusCode);
            var doc = await ord2Resp.Content.ReadFromJsonAsync<JsonElement>();
            invoice2Id = doc.GetProperty("invoice").GetProperty("invoiceId").GetGuid();
        }

        // (1) Simulated payment endpoint MUST NOT be registered in Production (404 NotFound)
        using (var simReq = WithBearer(HttpMethod.Post, "/api/local-pos/payments/simulate-webhook", ownerToken,
            new SimulateWebhookHttpRequest(_outletA, Guid.NewGuid(), "MANUAL_DYNAMIC_UPI", null)))
        {
            var simResp = await _client.SendAsync(simReq);
            Assert.Equal(HttpStatusCode.NotFound, simResp.StatusCode);
        }

        // (2) In Production with no real P2PE gateway URL, simulated card transport fails closed cleanly (no fake P2PE approvals)
        using (var edcReq = WithBearer(HttpMethod.Post, "/api/local-pos/payments/terminal-intent", ownerToken,
            new InitiatePaymentIntentHttpRequest(invoice1Id, null, "RAZORPAY_POS", invoice1Total, "INR", false)))
        {
            var edcResp = await _client.SendAsync(edcReq);
            Assert.Equal(HttpStatusCode.BadRequest, edcResp.StatusCode);
            Assert.Contains("PAYMENT_GATEWAY_NOT_CONFIGURED", await edcResp.Content.ReadAsStringAsync());
        }

        // Create a real PENDING Dynamic UPI intent for invoice1 (even if caller sends awaitWebhook=false, backend forces PENDING!)
        TerminalIntentCreatedResult upiIntent;
        using (var intentReq = WithBearer(HttpMethod.Post, "/api/local-pos/payments/terminal-intent", ownerToken,
            new InitiatePaymentIntentHttpRequest(invoice1Id, null, "MANUAL_DYNAMIC_UPI", invoice1Total, "INR", false)))
        {
            var intentResp = await _client.SendAsync(intentReq);
            Assert.Equal(HttpStatusCode.OK, intentResp.StatusCode);
            upiIntent = (await intentResp.Content.ReadFromJsonAsync<TerminalIntentCreatedResult>())!;
            Assert.Equal("PENDING", upiIntent.Status);
            Assert.StartsWith("upi://pay?", upiIntent.DynamicQrPayload);
        }

        // Unconfigured webhook secret must fail closed (401)
        var configuredSecretStr = $"whsec_test_{Guid.NewGuid():N}_{Guid.NewGuid():N}";
        var configuredSecret = Encoding.UTF8.GetBytes(configuredSecretStr);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var validPayloadJson = JsonSerializer.Serialize(new
        {
            @event = "payment.captured",
            event_id = "evt_live_001",
            terminal_txn_id = upiIntent.TerminalTxnId,
            invoice_id = invoice1Id,
            tenant_id = _tenantA,
            outlet_id = _outletA,
            amount_minor = invoice1Total,
            currency = "INR",
            gateway_reference = "NPCI-UTR-90011223344"
        });
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await PostSignedHmacWebhookAsync("MANUAL_DYNAMIC_UPI", configuredSecret, now, validPayloadJson)).StatusCode);

        // Configure encrypted provider webhook secret & strict 60-second anti-replay window in DB as Owner
        using (var cfgReq = WithBearer(HttpMethod.Post, "/api/local-pos/payments/providers/MANUAL_DYNAMIC_UPI/webhook-config", ownerToken,
            new ConfigureProviderWebhookHttpRequest("pinnacle@okaxis", "HMAC_SHA256", configuredSecretStr, null, 60, true)))
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(cfgReq)).StatusCode);
        }

        // Non-capture events (payment.failed) MUST NEVER settle the invoice
        var failedJson = JsonSerializer.Serialize(new
        {
            @event = "payment.failed",
            event_id = "evt_fail_001",
            terminal_txn_id = upiIntent.TerminalTxnId,
            tenant_id = _tenantA,
            outlet_id = _outletA,
            amount_minor = invoice1Total,
            currency = "INR"
        });
        var failedResp = await PostSignedHmacWebhookAsync("MANUAL_DYNAMIC_UPI", configuredSecret, now, failedJson);
        Assert.Equal(HttpStatusCode.OK, failedResp.StatusCode);
        Assert.Contains("IGNORED_NON_CAPTURE", await failedResp.Content.ReadAsStringAsync());

        // (3) Invalid signature rejected (401)
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await PostSignedHmacWebhookAsync("MANUAL_DYNAMIC_UPI", configuredSecret, now, validPayloadJson, $"t={now},v1=deadbeef")).StatusCode);

        // (4) Wrong secret rejected (401)
        var wrongSecret = RandomNumberGenerator.GetBytes(32);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await PostSignedHmacWebhookAsync("MANUAL_DYNAMIC_UPI", wrongSecret, now, validPayloadJson)).StatusCode);

        // (5) Expired webhook timestamp rejected according to provider 60s policy (401)
        var expiredTs = DateTimeOffset.UtcNow.AddSeconds(-90).ToUnixTimeSeconds();
        var expiredResp = await PostSignedHmacWebhookAsync("MANUAL_DYNAMIC_UPI", configuredSecret, expiredTs, validPayloadJson);
        Assert.Equal(HttpStatusCode.Unauthorized, expiredResp.StatusCode);
        Assert.Contains("WEBHOOK_TIMESTAMP_EXPIRED", await expiredResp.Content.ReadAsStringAsync());

        // (6) Wrong/non-existent transaction rejected (404) & wrong invoice_id rejected (422)
        var unknownTxnJson = JsonSerializer.Serialize(new
        {
            @event = "payment.captured",
            event_id = "evt_bad_txn",
            terminal_txn_id = Guid.NewGuid(),
            tenant_id = _tenantA,
            outlet_id = _outletA,
            amount_minor = invoice1Total,
            currency = "INR"
        });
        Assert.Equal(HttpStatusCode.NotFound,
            (await PostSignedHmacWebhookAsync("MANUAL_DYNAMIC_UPI", configuredSecret, now, unknownTxnJson)).StatusCode);

        var wrongInvJson = JsonSerializer.Serialize(new
        {
            @event = "payment.captured",
            event_id = "evt_bad_inv",
            terminal_txn_id = upiIntent.TerminalTxnId,
            invoice_id = invoice2Id,
            tenant_id = _tenantA,
            outlet_id = _outletA,
            amount_minor = invoice1Total,
            currency = "INR"
        });
        Assert.Equal((HttpStatusCode)422,
            (await PostSignedHmacWebhookAsync("MANUAL_DYNAMIC_UPI", configuredSecret, now, wrongInvJson)).StatusCode);

        // (7) Wrong amount rejected (422)
        var wrongAmtJson = JsonSerializer.Serialize(new
        {
            @event = "payment.captured",
            event_id = "evt_bad_amt",
            terminal_txn_id = upiIntent.TerminalTxnId,
            invoice_id = invoice1Id,
            tenant_id = _tenantA,
            outlet_id = _outletA,
            amount_minor = invoice1Total - 100,
            currency = "INR"
        });
        var wrongAmtResp = await PostSignedHmacWebhookAsync("MANUAL_DYNAMIC_UPI", configuredSecret, now, wrongAmtJson);
        Assert.Equal((HttpStatusCode)422, wrongAmtResp.StatusCode);
        Assert.Contains("AMOUNT_MISMATCH_REJECTED", await wrongAmtResp.Content.ReadAsStringAsync());

        // (8) Wrong currency rejected (422)
        var wrongCurrJson = JsonSerializer.Serialize(new
        {
            @event = "payment.captured",
            event_id = "evt_bad_curr",
            terminal_txn_id = upiIntent.TerminalTxnId,
            invoice_id = invoice1Id,
            tenant_id = _tenantA,
            outlet_id = _outletA,
            amount_minor = invoice1Total,
            currency = "USD"
        });
        var wrongCurrResp = await PostSignedHmacWebhookAsync("MANUAL_DYNAMIC_UPI", configuredSecret, now, wrongCurrJson);
        Assert.Equal((HttpStatusCode)422, wrongCurrResp.StatusCode);
        Assert.Contains("CURRENCY_MISMATCH_REJECTED", await wrongCurrResp.Content.ReadAsStringAsync());

        // (9) Payment for another tenant rejected (403)
        var wrongTenantJson = JsonSerializer.Serialize(new
        {
            @event = "payment.captured",
            event_id = "evt_bad_tenant",
            terminal_txn_id = upiIntent.TerminalTxnId,
            invoice_id = invoice1Id,
            tenant_id = _tenantB,
            outlet_id = _outletA,
            amount_minor = invoice1Total,
            currency = "INR"
        });
        Assert.Equal(HttpStatusCode.Forbidden,
            (await PostSignedHmacWebhookAsync("MANUAL_DYNAMIC_UPI", configuredSecret, now, wrongTenantJson)).StatusCode);

        // (10) Payment for another outlet rejected (403) — both payload mismatch AND foreign outlet DB row
        var wrongOutletJson = JsonSerializer.Serialize(new
        {
            @event = "payment.captured",
            event_id = "evt_bad_outlet",
            terminal_txn_id = upiIntent.TerminalTxnId,
            invoice_id = invoice1Id,
            tenant_id = _tenantA,
            outlet_id = _outletB,
            amount_minor = invoice1Total,
            currency = "INR"
        });
        Assert.Equal(HttpStatusCode.Forbidden,
            (await PostSignedHmacWebhookAsync("MANUAL_DYNAMIC_UPI", configuredSecret, now, wrongOutletJson)).StatusCode);

        // (11) Guest pay-at-table MUST reject unverified tender claims (402 PaymentRequired)
        var guestEngine = _prodFactory!.Services.GetRequiredService<GuestQrHostEngine>();
        var qrSession = guestEngine.IssueTableQrSession(_tenantA, _outletA, Guid.NewGuid(), "T1");
        var unverifiedPayResp = await _client.PostAsJsonAsync($"/api/guest/{qrSession.TokenId}/pay-at-table",
            new PayAtTableHttpRequest(order1Id, null, null, [new SplitTenderAllocation("UPI_QR_SELF", invoice1Total, "FAKE-CLIENT-REF", null)]));
        Assert.Equal(HttpStatusCode.PaymentRequired, unverifiedPayResp.StatusCode);

        // (12) Genuine valid provider callback + concurrent duplicate deliveries settle EXACTLY ONCE idempotently!
        var concurrentTasks = Enumerable.Range(0, 6)
            .Select(_ => PostSignedHmacWebhookAsync("MANUAL_DYNAMIC_UPI", configuredSecret, now, validPayloadJson))
            .ToArray();
        var concurrentResps = await Task.WhenAll(concurrentTasks);
        var results = new List<WebhookProcessResult>();
        foreach (var r in concurrentResps)
        {
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            results.Add((await r.Content.ReadFromJsonAsync<WebhookProcessResult>())!);
        }

        Assert.Equal(1, results.Count(x => !x.DuplicateIdempotentReplay));
        Assert.Equal(5, results.Count(x => x.DuplicateIdempotentReplay));
        Assert.All(results, x => Assert.Equal("CAPTURED", x.Status));

        // Conflicting payload claiming the same event_id rejected (409)
        var conflictSameEventIdJson = JsonSerializer.Serialize(new
        {
            @event = "payment.captured",
            event_id = "evt_live_001",
            terminal_txn_id = upiIntent.TerminalTxnId,
            invoice_id = invoice1Id,
            tenant_id = _tenantA,
            outlet_id = _outletA,
            amount_minor = invoice1Total,
            currency = "INR",
            gateway_reference = "TAMPERED-REF"
        });
        Assert.Equal(HttpStatusCode.Conflict,
            (await PostSignedHmacWebhookAsync("MANUAL_DYNAMIC_UPI", configuredSecret, now, conflictSameEventIdJson)).StatusCode);

        // Different event_id attempting double-settlement on already captured transaction rejected (409)
        var secondEventSameTxnJson = JsonSerializer.Serialize(new
        {
            @event = "payment.captured",
            event_id = "evt_live_duplicate_settle_attempt",
            terminal_txn_id = upiIntent.TerminalTxnId,
            invoice_id = invoice1Id,
            tenant_id = _tenantA,
            outlet_id = _outletA,
            amount_minor = invoice1Total,
            currency = "INR",
            gateway_reference = "NPCI-UTR-2"
        });
        Assert.Equal(HttpStatusCode.Conflict,
            (await PostSignedHmacWebhookAsync("MANUAL_DYNAMIC_UPI", configuredSecret, now, secondEventSameTxnJson)).StatusCode);

        // Verify PostgreSQL persisted state: exact 1 payment row, order SETTLED, and full audit history preserved
        await using (var vConn = new NpgsqlConnection(_outletConn))
        {
            await vConn.OpenAsync();
            await using var cntCmd = new NpgsqlCommand("SELECT COUNT(*)::int FROM public.payments WHERE terminal_txn_id = @tid;", vConn);
            cntCmd.Parameters.AddWithValue("tid", upiIntent.TerminalTxnId);
            Assert.Equal(1, Convert.ToInt32(await cntCmd.ExecuteScalarAsync()));

            await using var ordCmd = new NpgsqlCommand("SELECT status FROM public.pos_orders WHERE order_id = @oid;", vConn);
            ordCmd.Parameters.AddWithValue("oid", order1Id);
            Assert.Equal("SETTLED", (string?)await ordCmd.ExecuteScalarAsync());
        }

        using (var histReq = WithBearer(HttpMethod.Get, $"/api/local-pos/payments/webhooks/history?terminalTxnId={upiIntent.TerminalTxnId}", ownerToken))
        {
            var histResp = await _client.SendAsync(histReq);
            Assert.Equal(HttpStatusCode.OK, histResp.StatusCode);
            var history = (await histResp.Content.ReadFromJsonAsync<List<PaymentWebhookAuditEntry>>())!;
            Assert.Contains(history, h => h.VerificationOutcome == "CAPTURED");
            Assert.Contains(history, h => h.VerificationOutcome == "IDEMPOTENT_REPLAY");
            Assert.Contains(history, h => h.VerificationOutcome == "REJECTED:AMOUNT_MISMATCH_REJECTED");
            Assert.Contains(history, h => h.VerificationOutcome == "REJECTED:CURRENCY_MISMATCH_REJECTED");
            Assert.Contains(history, h => h.VerificationOutcome == "REJECTED:CROSS_TENANT_WEBHOOK_REJECTED");
            Assert.Contains(history, h => h.VerificationOutcome == "REJECTED:PAYMENT_ALREADY_CAPTURED");
        }
    }
}
