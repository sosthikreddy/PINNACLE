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
using Pinnacle.LocalQrHost;
using Pinnacle.Security.Licensing;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class OfflineRestartAndCloudSyncTests : IAsyncLifetime
{
    private WebApplicationFactory<Program>? _cpFactory;
    private HttpClient? _cpClient;
    private string _adminBaseConn = string.Empty;
    private string _testDbName = string.Empty;
    private string _tempDataDir = string.Empty;

    public async Task InitializeAsync()
    {
        _adminBaseConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN must be set.");
        var baseAppConn = Environment.GetEnvironmentVariable("PINNACLE_PG_APP_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_APP_CONN must be set.");

        _testDbName = $"pinnacle_sec_sync_{Guid.NewGuid():N}"[..28];
        _tempDataDir = Path.Combine(Path.GetTempPath(), $"pinnacle_outbox_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDataDir);

        await using (var adm = new NpgsqlConnection(_adminBaseConn))
        {
            await adm.OpenAsync();
            await using var cr = new NpgsqlCommand($"CREATE DATABASE \"{_testDbName}\" TEMPLATE template0 ENCODING 'UTF8';", adm);
            await cr.ExecuteNonQueryAsync();
        }

        var dbAdmin = new NpgsqlConnectionStringBuilder(_adminBaseConn) { Database = _testDbName }.ConnectionString;
        var dbApp = new NpgsqlConnectionStringBuilder(baseAppConn) { Database = _testDbName }.ConnectionString;

        string ec256Pem;
        using (var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            ec256Pem = ecdsa.ExportPkcs8PrivateKeyPem();
        }
        var kp = Ed25519LicenseAuthority.GenerateKeyPair();

        _cpFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("PINNACLE_PG_ADMIN_CONN", dbAdmin);
            b.UseSetting("PINNACLE_PG_APP_CONN", dbApp);
            b.UseSetting("PINNACLE_CONTROLPLANE_JWT_PEM", ec256Pem);
            b.UseSetting("PINNACLE_LICENSE_ED25519_PRIV_B64", Convert.ToBase64String(kp.PrivateKey32));
            b.UseSetting("PINNACLE_LICENSE_ED25519_PUB_B64", Convert.ToBase64String(kp.PublicKey32));
            b.UseSetting("PINNACLE_RATE_LIMIT_AUTH_PER_MIN", "200");
            b.UseSetting("PINNACLE_RATE_LIMIT_API_PER_MIN", "1000");
        });
        _cpClient = _cpFactory.CreateClient();
        await Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _cpClient?.Dispose();
        if (_cpFactory is not null)
        {
            await _cpFactory.DisposeAsync();
        }

        if (Directory.Exists(_tempDataDir))
        {
            try { Directory.Delete(_tempDataDir, recursive: true); } catch { }
        }

        if (!string.IsNullOrWhiteSpace(_testDbName))
        {
            try
            {
                await using var adm = new NpgsqlConnection(_adminBaseConn);
                await adm.OpenAsync();
                await using var kill = new NpgsqlCommand(
                    "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @db AND pid <> pg_backend_pid();",
                    adm);
                kill.Parameters.AddWithValue("db", _testDbName);
                await kill.ExecuteNonQueryAsync();
                await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_testDbName}\";", adm);
                await drop.ExecuteNonQueryAsync();
            }
            catch { }
        }
    }

    [Fact]
    public async Task OfflineOrders_SurviveProcessRestart_And_CloudSyncIsStrictlyIdempotent()
    {
        Assert.NotNull(_cpClient);
        Assert.NotNull(_cpFactory);

        // 1. Provision Tenant & Outlet on Cloud ControlPlane and get outlet-scoped sync token
        var signup = await _cpClient.PostAsJsonAsync("/api/v1/onboarding/signup", new
        {
            legalName = "Offline Dining Co",
            brandName = "Offline Bistro",
            countryCode = "IN",
            stateOrRegion = "Karnataka",
            jurisdictionPackId = "IN-GST-DPDP",
            complianceAccepted = true,
            primaryOutletCode = "OFF-01",
            primaryOutletName = "Offline Main"
        });
        Assert.Equal(HttpStatusCode.Created, signup.StatusCode);
        var sDoc = await signup.Content.ReadFromJsonAsync<JsonElement>();
        var tenantId = sDoc.GetProperty("tenantId").GetGuid();
        var outletId = sDoc.GetProperty("primaryOutletId").GetGuid();

        var jwt = _cpFactory.Services.GetRequiredService<ControlPlaneJwtService>();
        var outletSyncToken = jwt.IssueOutletScopedToken(tenantId, outletId, "IN-GST-DPDP", TimeSpan.FromDays(1));
        var ownerToken = sDoc.GetProperty("accessToken").GetString()!;

        // 2. Boot Local Store Engine Instance #1 while cloud endpoint is unreachable ("offline mode")
        var item1Id = Guid.Parse("11111111-1111-7111-8111-111111111101");
        var engine1Menu = new GuestQrHostEngine(new GuestHostConfig());
        var sync1 = new LocalLicenseAndSyncEngine(engine1Menu, _tempDataDir, new HttpClient(new FailingOfflineHandler()));
        sync1.ActivateWithKit(new ActivationKitPayload(
            TenantId: tenantId,
            OutletId: outletId,
            BrandName: "Offline Bistro",
            OutletName: "Offline Main",
            PosProfile: "FULL_DINE_IN_TABLE",
            CloudControlPlaneUrl: _cpClient.BaseAddress!.ToString().TrimEnd('/'),
            CloudSyncToken: outletSyncToken,
            EnabledModules: ["pos_core", "kds", "menu_media"],
            OfflineMaxDays: 7));

        var (ok1, _, _, rec1) = sync1.RecordLocalPosOrder(new LocalPosOrderRequest("Table-1", "DINE_IN", [new GuestCartLineInput(item1Id, 1, null)]));
        var (ok2, _, _, rec2) = sync1.RecordLocalPosOrder(new LocalPosOrderRequest("Table-2", "DINE_IN", [new GuestCartLineInput(item1Id, 2, null)]));
        Assert.True(ok1 && ok2);
        Assert.NotNull(rec1);
        Assert.NotNull(rec2);
        Assert.NotEqual(rec1!.LocalOrderRef, rec2!.LocalOrderRef);

        // Attempt sync while disconnected -> returns false and leaves BOTH orders intact in local outbox!
        var (reachableOffline, _) = await sync1.SyncLeaseAndOutboxNowAsync();
        Assert.False(reachableOffline);
        var offlineStats = JsonSerializer.SerializeToElement(sync1.GetCompactStorageStats());
        Assert.Equal(2, offlineStats.GetProperty("pendingUnsyncedCount").GetInt32());
        var expectedTotalMinor = rec1!.OrderTotalMinor + rec2!.OrderTotalMinor;

        // 3. Simulate FULL Host Process Restart: create brand-new LocalLicenseAndSyncEngine pointing to same dataDir + live ControlPlane HttpClient
        var engine2Menu = new GuestQrHostEngine(new GuestHostConfig());
        var sync2 = new LocalLicenseAndSyncEngine(engine2Menu, _tempDataDir, _cpClient);
        var restartStats = JsonSerializer.SerializeToElement(sync2.GetCompactStorageStats());
        Assert.Equal(2, restartStats.GetProperty("pendingUnsyncedCount").GetInt32());
        Assert.Equal(expectedTotalMinor, restartStats.GetProperty("todayGrossSalesMinor").GetInt64());

        // 4. Sync on cloud reconnect + invoke SyncLeaseAndOutboxNowAsync a SECOND time + replay explicit duplicate payload
        var (reachable1, _) = await sync2.SyncLeaseAndOutboxNowAsync();
        Assert.True(reachable1);
        Assert.Equal(0, JsonSerializer.SerializeToElement(sync2.GetCompactStorageStats()).GetProperty("pendingUnsyncedCount").GetInt32());

        var (reachable2, _) = await sync2.SyncLeaseAndOutboxNowAsync();
        Assert.True(reachable2);

        using (var dupSync = new HttpRequestMessage(HttpMethod.Post, "/api/v1/owner/cloud/sync")
        {
            Content = JsonContent.Create(new
            {
                outletId,
                outletName = "Offline Main",
                posProfile = "FULL_DINE_IN_TABLE",
                appVersion = "1.0.1-local-client",
                menuItemCount = 5,
                activeTablesCount = 2,
                pendingOutboxCount = 0,
                todayOrdersCount = 2,
                todayGrossSalesMinor = expectedTotalMinor,
                todayTaxMinor = rec1.TaxMinor + rec2.TaxMinor,
                recentOrders = new[]
                {
                    new { localOrderRef = rec1.LocalOrderRef, channel = rec1.Channel, orderTotalMinor = rec1.OrderTotalMinor, taxMinor = rec1.TaxMinor, itemCount = rec1.ItemCount, status = rec1.Status, occurredAtUtc = rec1.OccurredAtUtc },
                    new { localOrderRef = rec2.LocalOrderRef, channel = rec2.Channel, orderTotalMinor = rec2.OrderTotalMinor, taxMinor = rec2.TaxMinor, itemCount = rec2.ItemCount, status = rec2.Status, occurredAtUtc = rec2.OccurredAtUtc }
                }
            })
        })
        {
            dupSync.Headers.Authorization = new AuthenticationHeaderValue("Bearer", outletSyncToken);
            var dupResp = await _cpClient.SendAsync(dupSync);
            Assert.Equal(HttpStatusCode.OK, dupResp.StatusCode);
            var dupDoc = await dupResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(0, dupDoc.GetProperty("syncedOrdersCount").GetInt32());
        }

        // 5. Verify Owner Cloud Dashboard reflects exact totals and ZERO duplicate order ledger rows
        using var dashReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/owner/cloud/dashboard");
        dashReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
        var dashResp = await _cpClient.SendAsync(dashReq);
        Assert.Equal(HttpStatusCode.OK, dashResp.StatusCode);
        var dashJson = await dashResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, dashJson.GetProperty("totals").GetProperty("totalOrdersToday").GetInt32());
        Assert.Equal(expectedTotalMinor, dashJson.GetProperty("totals").GetProperty("totalGrossSalesMinorToday").GetInt64());
        Assert.Equal(2, dashJson.GetProperty("recentSyncedOrders").GetArrayLength());
    }

    private sealed class FailingOfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Simulated store internet outage");
    }
}
