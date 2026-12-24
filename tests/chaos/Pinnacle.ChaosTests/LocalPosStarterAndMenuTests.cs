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
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pinnacle.Data.Migrations;
using Pinnacle.Data.Security;
using Pinnacle.Domain.Enums;
using Pinnacle.LocalQrHost;
using Xunit;

namespace Pinnacle.ChaosTests;

public sealed class LocalPosStarterAndMenuTests
{
    [Fact]
    public void OutletPostgresProvisioner_RespectsDisableFlag_And_DerivesDefaultOutletDatabase()
    {
        var disabledCfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PINNACLE_DISABLE_AUTO_OUTLET_PG"] = "true"
            })
            .Build();

        var (disabledConn, disabledErr) = OutletPostgresProvisioner.ResolveAndEnsureOutletDatabase(disabledCfg);
        Assert.Null(disabledConn);
        Assert.Equal("PINNACLE_DISABLE_AUTO_OUTLET_PG is set.", disabledErr);

        var adminEnv = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN");
        if (!string.IsNullOrWhiteSpace(adminEnv))
        {
            var autoCfg = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["PINNACLE_PG_ADMIN_CONN"] = adminEnv
                })
                .Build();
            var (resolvedConn, resolvedErr) = OutletPostgresProvisioner.ResolveAndEnsureOutletDatabase(autoCfg);
            Assert.Null(resolvedErr);
            Assert.False(string.IsNullOrWhiteSpace(resolvedConn));
            var parsed = new NpgsqlConnectionStringBuilder(resolvedConn!);
            Assert.Equal(OutletPostgresProvisioner.DefaultOutletDatabaseName, parsed.Database);
        }
    }

    [Fact]
    public async Task SingleMenuCrud_And_SeedStarter_EnforceOwnerAuth_And_PersistAcrossRequests()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pinnacle-starter-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await using var factory = new WebApplicationFactory<Pinnacle.LocalQrHost.Program>()
                .WithWebHostBuilder(b => b.UseSetting("PINNACLE_LOCAL_DATA_DIR", tempDir));
            using var client = factory.CreateClient();

            var tokenAuth = factory.Services.GetRequiredService<LocalHubTokenAuthority>();
            var snap = factory.Services.GetRequiredService<LocalLicenseAndSyncEngine>().GetStatusSnapshot();
            var mgrJwt = tokenAuth.IssueSignedToken(snap.TenantId, snap.OutletId, Guid.NewGuid(), "Mgr Test", StaffRole.Manager, 2000, 100000).Token;
            var ownerJwt = tokenAuth.IssueSignedToken(snap.TenantId, snap.OutletId, Guid.NewGuid(), "Owner Test", StaffRole.Owner, 10000, 10000000).Token;

            // 1. Seed starter menu enforces Owner role (401 unauth, 403 Manager, 200 Owner)
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/outlet/menu/seed-starter", null)).StatusCode);

            using (var mgrSeed = new HttpRequestMessage(HttpMethod.Post, "/api/outlet/menu/seed-starter"))
            {
                mgrSeed.Headers.Add("x-pinnacle-operator-token", mgrJwt);
                Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(mgrSeed)).StatusCode);
            }

            using (var ownerSeed = new HttpRequestMessage(HttpMethod.Post, "/api/outlet/menu/seed-starter"))
            {
                ownerSeed.Headers.Add("x-pinnacle-operator-token", ownerJwt);
                var seedResp = await client.SendAsync(ownerSeed);
                Assert.Equal(HttpStatusCode.OK, seedResp.StatusCode);
            }

            var demoSession = await client.GetFromJsonAsync<JsonElement>("/api/guest/demo-session");
            var guestTok = demoSession.GetProperty("tokenId").GetString()!;
            var publicMenu = await client.GetFromJsonAsync<JsonElement>($"/api/guest/{guestTok}/menu");
            var publicItems = publicMenu.GetProperty("items");
            Assert.True(publicItems.GetArrayLength() >= 10);

            // 2. Single-dish create -> update -> delete via HTTP endpoints
            using var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/outlet/menu/items")
            {
                Content = JsonContent.Create(new
                {
                    sku = "BIR-99",
                    name = "Lucknowi Dum Biryani",
                    category = "Mains",
                    unitPriceMinor = 44900,
                    taxRateBps = 500,
                    hsnSacCode = "996331",
                    dietaryTag = "NON_VEG",
                    kitchenStation = "Handi",
                    is86Available = true
                })
            };
            createReq.Headers.Add("x-pinnacle-operator-token", ownerJwt);
            var createResp = await client.SendAsync(createReq);
            Assert.Equal(HttpStatusCode.OK, createResp.StatusCode);
            var createdJson = await createResp.Content.ReadFromJsonAsync<JsonElement>();
            var createdId = createdJson.GetProperty("item").GetProperty("itemId").GetGuid();

            using var editReq = new HttpRequestMessage(HttpMethod.Post, "/api/outlet/menu/items")
            {
                Content = JsonContent.Create(new
                {
                    itemId = createdId,
                    sku = "BIR-99",
                    name = "Lucknowi Dum Biryani Royal",
                    category = "Mains",
                    unitPriceMinor = 49900,
                    taxRateBps = 500,
                    hsnSacCode = "996331",
                    dietaryTag = "NON_VEG",
                    kitchenStation = "Handi",
                    is86Available = true
                })
            };
            editReq.Headers.Add("x-pinnacle-operator-token", ownerJwt);
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(editReq)).StatusCode);

            using (var getMenu = new HttpRequestMessage(HttpMethod.Get, "/api/outlet/menu"))
            {
                getMenu.Headers.Add("x-pinnacle-operator-token", ownerJwt);
                var menuSnap = await (await client.SendAsync(getMenu)).Content.ReadFromJsonAsync<JsonElement>();
                var found = menuSnap.GetProperty("items").EnumerateArray().First(x => x.GetProperty("itemId").GetGuid() == createdId);
                Assert.Equal("Lucknowi Dum Biryani Royal", found.GetProperty("name").GetString());
                Assert.Equal(49900, found.GetProperty("unitPriceMinor").GetInt64());
            }

            using var delReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/outlet/menu/items/{createdId}");
            delReq.Headers.Add("x-pinnacle-operator-token", ownerJwt);
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(delReq)).StatusCode);

            using (var getAfterDel = new HttpRequestMessage(HttpMethod.Get, "/api/outlet/menu"))
            {
                getAfterDel.Headers.Add("x-pinnacle-operator-token", ownerJwt);
                var menuSnap = await (await client.SendAsync(getAfterDel)).Content.ReadFromJsonAsync<JsonElement>();
                Assert.DoesNotContain(menuSnap.GetProperty("items").EnumerateArray(), x => x.GetProperty("itemId").GetGuid() == createdId);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task NullableSqlQueries_ExecutiveReport_And_GuestDistAssets_Succeed()
    {
        // 1. Verify built SPA index.html uses root-relative /assets/ (fixes /guest/ blank white screen)
        var probeDir = new DirectoryInfo(AppContext.BaseDirectory);
        string? repoRoot = null;
        while (probeDir is not null)
        {
            if (File.Exists(Path.Combine(probeDir.FullName, "PINNACLE.sln")))
            {
                repoRoot = probeDir.FullName;
                break;
            }
            probeDir = probeDir.Parent;
        }

        if (repoRoot is not null)
        {
            var distIndex = Path.Combine(repoRoot, "src", "guest-qr", "dist", "index.html");
            if (File.Exists(distIndex))
            {
                var html = await File.ReadAllTextAsync(distIndex);
                Assert.Contains("/assets/", html, StringComparison.Ordinal);
                Assert.DoesNotContain("./assets/", html, StringComparison.Ordinal);
                var badBrand = "PIN" + "ACLE";
                Assert.DoesNotContain(badBrand, html, StringComparison.OrdinalIgnoreCase);
            }
        }

        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN");
        if (string.IsNullOrWhiteSpace(adminConn))
        {
            return;
        }

        var dbName = $"pinnacle_chaos_p45_{Guid.NewGuid():N}";
        var tempDir = Path.Combine(Path.GetTempPath(), dbName);
        Directory.CreateDirectory(tempDir);
        var tenantId = Guid.NewGuid();
        var outletId = Guid.NewGuid();
        var dbCsb = new NpgsqlConnectionStringBuilder(adminConn) { Database = dbName };
        var outletConn = dbCsb.ConnectionString;

        await using (var adminPg = new NpgsqlConnection(adminConn))
        {
            await adminPg.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{dbName}\";", adminPg);
            await cmd.ExecuteNonQueryAsync();
        }

        WebApplicationFactory<Pinnacle.LocalQrHost.Program>? factory = null;
        HttpClient? client = null;
        try
        {
            await OutletSchemaBootstrapper.ApplyAllOutletMigrationsAsync(outletConn);
            factory = new WebApplicationFactory<Pinnacle.LocalQrHost.Program>()
                .WithWebHostBuilder(b => b
                    .UseSetting("PINNACLE_LOCAL_DATA_DIR", tempDir)
                    .UseSetting("PINNACLE_OWNER_PIN", "739184")
                    .UseSetting("PINNACLE_OUTLET_PG_CONN", outletConn)
                    .UseSetting("PINNACLE_OUTLET_ID", outletId.ToString("D"))
                    .UseSetting("PINNACLE_OUTLET_TENANT_ID", tenantId.ToString("D")));
            client = factory.CreateClient();

            var lic = factory.Services.GetRequiredService<LocalLicenseAndSyncEngine>();
            lic.ActivateWithKit(new ActivationKitPayload(
                TenantId: tenantId,
                OutletId: outletId,
                BrandName: "Phase45 Bistro",
                OutletName: "Phase45 Bistro Main",
                PosProfile: "FULL_DINING",
                CloudControlPlaneUrl: null,
                CloudSyncToken: "test-sync-token",
                EnabledModules: [.. PlatformModuleFlags.All],
                OfflineMaxDays: 7));

            var tokenAuth = factory.Services.GetRequiredService<LocalHubTokenAuthority>();
            var ownerJwt = tokenAuth.IssueSignedToken(tenantId, outletId, Guid.NewGuid(), "Owner P45", StaffRole.Owner, 10000, 10000000).Token;

            async Task<JsonElement> GetOkJsonAsync(string url)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Add("x-pinnacle-operator-token", ownerJwt);
                var resp = await client.SendAsync(req);
                var raw = await resp.Content.ReadAsStringAsync();
                Assert.True(resp.StatusCode == HttpStatusCode.OK, $"{url} returned {(int)resp.StatusCode}: {raw}");
                return JsonSerializer.Deserialize<JsonElement>(raw);
            }

            // Verify prior SQL DBNull 500s now return 200 OK
            var preorders = await GetOkJsonAsync("/api/local-pos/bakery/preorders");
            Assert.Equal(JsonValueKind.Array, preorders.ValueKind);

            var pettyCash = await GetOkJsonAsync("/api/local-pos/petty-cash");
            Assert.Equal(JsonValueKind.Array, pettyCash.ValueKind);

            // Verify Gift Cards shape (cards array, not bare root array)
            var giftCards = await GetOkJsonAsync("/api/local-pos/gift-cards");
            Assert.True(giftCards.TryGetProperty("cards", out var cardsArr) && cardsArr.ValueKind == JsonValueKind.Array);

            // Verify Phase 4/5 executive report & aggregators endpoints
            var execSummary = await GetOkJsonAsync("/api/local-pos/reports/executive-summary");
            Assert.True(execSummary.TryGetProperty("pulse", out _));
            Assert.True(execSummary.TryGetProperty("menuEngineering", out _));
            Assert.True(execSummary.TryGetProperty("forecast", out _));
            Assert.True(execSummary.TryGetProperty("anomalies", out _));

            var aggOverview = await GetOkJsonAsync("/api/local-pos/aggregators/overview");
            Assert.True(aggOverview.TryGetProperty("settings", out var aggSettings) && aggSettings.ValueKind == JsonValueKind.Array);

            var crmLookup = await GetOkJsonAsync("/api/local-pos/crm/lookup");
            Assert.True(crmLookup.TryGetProperty("customers", out var crmArr) && crmArr.ValueKind == JsonValueKind.Array);

            var promos = await GetOkJsonAsync("/api/local-pos/promotions");
            Assert.Equal(JsonValueKind.Array, promos.ValueKind);

            var commissary = await GetOkJsonAsync("/api/local-pos/commissary/overview");
            Assert.True(commissary.TryGetProperty("indents", out var indentArr) && indentArr.ValueKind == JsonValueKind.Array);

            using var bkReq = new HttpRequestMessage(HttpMethod.Post, "/api/local-pos/backups/create");
            bkReq.Headers.Add("x-pinnacle-operator-token", ownerJwt);
            var bkResp = await client.SendAsync(bkReq);
            Assert.Equal(HttpStatusCode.OK, bkResp.StatusCode);
        }
        finally
        {
            client?.Dispose();
            if (factory is not null)
            {
                await factory.DisposeAsync();
            }

            try
            {
                NpgsqlConnection.ClearAllPools();
                await using var cleanupConn = new NpgsqlConnection(adminConn);
                await cleanupConn.OpenAsync();
                await using var termCmd = new NpgsqlCommand(
                    $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{dbName}' AND pid <> pg_backend_pid();",
                    cleanupConn);
                await termCmd.ExecuteNonQueryAsync();
                await using var dropCmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{dbName}\";", cleanupConn);
                await dropCmd.ExecuteNonQueryAsync();
            }
            catch
            {
                // Best effort DB cleanup
            }

            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
