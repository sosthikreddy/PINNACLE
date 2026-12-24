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
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pinnacle.ControlPlane.Auth;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class AdminBootstrapHttpSecurityTests : IAsyncLifetime
{
    private const string HighEntropyBootstrapSecret = "pinnacle_bootstrap_secret_9a8f7e6d5c4b3a2f1e0d9c8b7a";
    private const string StrongAdminPass = "Adm!nSup3r#2026Strong";

    private string _adminConn = string.Empty;
    private string _appConnTemplate = string.Empty;
    private readonly List<string> _createdDbs = [];

    public Task InitializeAsync()
    {
        _adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN is required for Section 5.3 tests.");
        _appConnTemplate = Environment.GetEnvironmentVariable("PINNACLE_PG_APP_CONN") ?? _adminConn;
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        foreach (var dbName in _createdDbs)
        {
            try
            {
                await using var conn = new NpgsqlConnection(_adminConn);
                await conn.OpenAsync();
                await using var term = new NpgsqlCommand(
                    $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{dbName}' AND pid <> pg_backend_pid();",
                    conn);
                await term.ExecuteNonQueryAsync();
                await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{dbName}\";", conn);
                await drop.ExecuteNonQueryAsync();
            }
            catch
            {
                // Best-effort cleanup
            }
        }
    }

    private async Task<(string AdminDbConn, string AppDbConn)> CreateFreshDbAsync()
    {
        var dbName = $"pinnacle_sec53_{Guid.NewGuid():N}"[..32];
        _createdDbs.Add(dbName);
        await using var conn = new NpgsqlConnection(_adminConn);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{dbName}\";", conn);
        await cmd.ExecuteNonQueryAsync();

        var adm = new NpgsqlConnectionStringBuilder(_adminConn) { Database = dbName }.ConnectionString;
        var app = new NpgsqlConnectionStringBuilder(_appConnTemplate) { Database = dbName }.ConnectionString;
        return (adm, app);
    }

    private sealed class SimulatedTcpPeerFilter(string? peerIpHeaderName) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                if (!string.IsNullOrWhiteSpace(peerIpHeaderName))
                {
                    app.Use(async (ctx, nxt) =>
                    {
                        if (ctx.Request.Headers.TryGetValue(peerIpHeaderName, out var ipRaw) &&
                            IPAddress.TryParse(ipRaw.FirstOrDefault(), out var ip))
                        {
                            ctx.Connection.RemoteIpAddress = ip;
                        }
                        await nxt();
                    });
                }
                next(app);
            };
        }
    }

    private WebApplicationFactory<global::Program> BuildControlPlaneFactory(
        string adminDbConn,
        string appDbConn,
        string environmentName,
        string? bootstrapSecret,
        string? allowedIps,
        string? trustedProxies = null,
        string? peerIpSimulationHeader = null,
        bool localDisableAdminTotp = false)
    {
        return new WebApplicationFactory<global::Program>()
            .WithWebHostBuilder(b =>
            {
                b.UseEnvironment(environmentName);
                b.UseSetting("PINNACLE_PG_ADMIN_CONN", adminDbConn);
                b.UseSetting("PINNACLE_PG_APP_CONN", appDbConn);
                b.UseSetting("PINNACLE_ADMIN_BOOTSTRAP_SECRET", bootstrapSecret ?? string.Empty);
                b.UseSetting("PINNACLE_ADMIN_ALLOWED_IPS", allowedIps ?? string.Empty);
                b.UseSetting("PINNACLE_TRUSTED_PROXIES", trustedProxies ?? string.Empty);
                b.UseSetting("PINNACLE_LOCAL_DISABLE_ADMIN_TOTP", localDisableAdminTotp ? "true" : "false");
                if (!string.IsNullOrWhiteSpace(peerIpSimulationHeader))
                {
                    b.ConfigureServices(services =>
                        services.AddSingleton<IStartupFilter>(new SimulatedTcpPeerFilter(peerIpSimulationHeader)));
                }
            });
    }

    [Fact]
    public async Task Section5_3_ProductionEmptyAllowlist_FailsClosed_And_BlocksSpoofedForwardingHeaders()
    {
        var (admConn, appConn) = await CreateFreshDbAsync();

        // 1. Production with EMPTY allowlist fails closed even for loopback peer IP (127.0.0.1) & spoofed X-Real-IP
        await using (var emptyProdFactory = BuildControlPlaneFactory(
            admConn, appConn, "Production",
            bootstrapSecret: HighEntropyBootstrapSecret,
            allowedIps: null,
            trustedProxies: null,
            peerIpSimulationHeader: "X-Sim-Peer-Ip"))
        {
            using var client = emptyProdFactory.CreateClient();

            using var loopBootstrap = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/auth/bootstrap")
            {
                Content = JsonContent.Create(new { username = "opsadmin", displayName = "Ops", password = StrongAdminPass, bootstrapSecret = HighEntropyBootstrapSecret })
            };
            loopBootstrap.Headers.Add("X-Sim-Peer-Ip", "127.0.0.1");
            loopBootstrap.Headers.Add("X-Real-IP", "127.0.0.1");
            var bootResp = await client.SendAsync(loopBootstrap);
            Assert.Equal(HttpStatusCode.Forbidden, bootResp.StatusCode);
            Assert.Contains("ADMIN_IP_NOT_ALLOWLISTED", await bootResp.Content.ReadAsStringAsync());

            using var loopLogin = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/auth/login")
            {
                Content = JsonContent.Create(new { username = "opsadmin", password = StrongAdminPass, totpCode = "123456" })
            };
            loopLogin.Headers.Add("X-Sim-Peer-Ip", "127.0.0.1");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(loopLogin)).StatusCode);

            using var tenantsReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/tenants");
            tenantsReq.Headers.Add("X-Sim-Peer-Ip", "127.0.0.1");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(tenantsReq)).StatusCode);
        }

        // 2. Spoofed X-Real-IP / X-Forwarded-For from non-trusted peer rejected in Production even with CIDR allowlist
        await using (var cidredProdFactory = BuildControlPlaneFactory(
            admConn, appConn, "Production",
            bootstrapSecret: HighEntropyBootstrapSecret,
            allowedIps: "127.0.0.1,10.10.0.0/16",
            trustedProxies: "172.18.0.10",
            peerIpSimulationHeader: "X-Sim-Peer-Ip"))
        {
            using var client = cidredProdFactory.CreateClient();

            using var spoofedRealIpReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/auth/bootstrap-status");
            spoofedRealIpReq.Headers.Add("X-Sim-Peer-Ip", "203.0.113.55");
            spoofedRealIpReq.Headers.Add("X-Real-IP", "127.0.0.1");
            spoofedRealIpReq.Headers.Add("X-Forwarded-For", "10.10.0.5");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(spoofedRealIpReq)).StatusCode);

            // Trusted proxy 172.18.0.10 forwarding disallowed IP 198.51.100.9 -> 403 Forbidden
            using var proxyBlockedReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/auth/bootstrap-status");
            proxyBlockedReq.Headers.Add("X-Sim-Peer-Ip", "172.18.0.10");
            proxyBlockedReq.Headers.Add("X-Real-IP", "198.51.100.9");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(proxyBlockedReq)).StatusCode);

            // Trusted proxy 172.18.0.10 forwarding allowlisted CIDR IP 10.10.42.7 -> 200 OK
            using var proxyAllowedReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/auth/bootstrap-status");
            proxyAllowedReq.Headers.Add("X-Sim-Peer-Ip", "172.18.0.10");
            proxyAllowedReq.Headers.Add("X-Real-IP", "10.10.42.7");
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(proxyAllowedReq)).StatusCode);
        }
    }

    [Fact]
    public async Task Section5_3_Bootstrap_RequiresHighEntropySecret_IsAtomicSingleUse_And_EnforcesPasswordAndMfa()
    {
        var (admConn, appConn) = await CreateFreshDbAsync();

        // 1. Missing bootstrap secret on server configuration fails closed (403 BOOTSTRAP_SECRET_NOT_CONFIGURED)
        await using (var noSecretFactory = BuildControlPlaneFactory(
            admConn, appConn, "Production",
            bootstrapSecret: null,
            allowedIps: "127.0.0.1",
            peerIpSimulationHeader: "X-Sim-Peer-Ip"))
        {
            using var client = noSecretFactory.CreateClient();
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/auth/bootstrap")
            {
                Content = JsonContent.Create(new { username = "opsadmin", displayName = "Ops", password = StrongAdminPass, bootstrapSecret = HighEntropyBootstrapSecret })
            };
            req.Headers.Add("X-Sim-Peer-Ip", "127.0.0.1");
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
            Assert.Contains("BOOTSTRAP_SECRET_NOT_CONFIGURED", await resp.Content.ReadAsStringAsync());
        }

        // 2. Configured high-entropy bootstrap secret: reject empty secret (401), wrong secret (401), weak password (400),
        //    succeed atomically ONCE under 6-way concurrency, and refuse reuse or post-init bootstrap (403)!
        await using var prodFactory = BuildControlPlaneFactory(
            admConn, appConn, "Production",
            bootstrapSecret: HighEntropyBootstrapSecret,
            allowedIps: "127.0.0.1",
            peerIpSimulationHeader: "X-Sim-Peer-Ip");
        using var prodClient = prodFactory.CreateClient();

        // 2a. Request omitting bootstrap secret -> 401
        using (var missingReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/auth/bootstrap")
        {
            Content = JsonContent.Create(new { username = "opsadmin", displayName = "Ops", password = StrongAdminPass })
        })
        {
            missingReq.Headers.Add("X-Sim-Peer-Ip", "127.0.0.1");
            Assert.Equal(HttpStatusCode.Unauthorized, (await prodClient.SendAsync(missingReq)).StatusCode);
        }

        // 2b. Invalid bootstrap secret -> 401
        using (var badSecretReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/auth/bootstrap")
        {
            Content = JsonContent.Create(new { username = "opsadmin", displayName = "Ops", password = StrongAdminPass, bootstrapSecret = "wrong_secret_99999999999999999999" })
        })
        {
            badSecretReq.Headers.Add("X-Sim-Peer-Ip", "127.0.0.1");
            var badResp = await prodClient.SendAsync(badSecretReq);
            Assert.Equal(HttpStatusCode.Unauthorized, badResp.StatusCode);
            Assert.Contains("INVALID_BOOTSTRAP_SECRET", await badResp.Content.ReadAsStringAsync());
        }

        // 2c. Weak password rejected (400 WEAK_ADMIN_PASSWORD)
        using (var weakPassReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/auth/bootstrap")
        {
            Content = JsonContent.Create(new { username = "opsadmin", displayName = "Ops", password = "password123", bootstrapSecret = HighEntropyBootstrapSecret })
        })
        {
            weakPassReq.Headers.Add("X-Sim-Peer-Ip", "127.0.0.1");
            var weakResp = await prodClient.SendAsync(weakPassReq);
            Assert.Equal(HttpStatusCode.BadRequest, weakResp.StatusCode);
            Assert.Contains("WEAK_ADMIN_PASSWORD", await weakResp.Content.ReadAsStringAsync());
        }

        // 3. Six simultaneous bootstrap attempts -> strictly ONE succeeds (201), five fail (403)
        var raceTasks = Enumerable.Range(0, 6).Select(async idx =>
        {
            using var r = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/auth/bootstrap")
            {
                Content = JsonContent.Create(new
                {
                    username = $"opsadmin_{idx}",
                    displayName = "First Super Admin",
                    password = StrongAdminPass,
                    bootstrapSecret = HighEntropyBootstrapSecret
                })
            };
            r.Headers.Add("X-Sim-Peer-Ip", "127.0.0.1");
            var resp = await prodClient.SendAsync(r);
            return (resp.StatusCode, Body: await resp.Content.ReadAsStringAsync());
        }).ToArray();

        var raceResults = await Task.WhenAll(raceTasks);
        var winners = raceResults.Where(x => x.StatusCode == HttpStatusCode.Created).ToList();
        var losers = raceResults.Where(x => x.StatusCode == HttpStatusCode.Forbidden).ToList();
        Assert.Single(winners);
        Assert.Equal(5, losers.Count);

        var createdDoc = JsonDocument.Parse(winners[0].Body).RootElement;
        Assert.False(createdDoc.TryGetProperty("currentTotpCode", out _));
        var adminUser = createdDoc.GetProperty("username").GetString()!;
        var totpSecret = createdDoc.GetProperty("totpSecretBase32").GetString()!;

        // 4. Subsequent bootstrap attempt or secret reuse -> 403 ADMIN_ALREADY_INITIALIZED
        using (var postInitReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/auth/bootstrap")
        {
            Content = JsonContent.Create(new { username = "second_admin", displayName = "Two", password = StrongAdminPass, bootstrapSecret = HighEntropyBootstrapSecret })
        })
        {
            postInitReq.Headers.Add("X-Sim-Peer-Ip", "127.0.0.1");
            var postInitResp = await prodClient.SendAsync(postInitReq);
            Assert.Equal(HttpStatusCode.Forbidden, postInitResp.StatusCode);
            Assert.Contains("ADMIN_ALREADY_INITIALIZED", await postInitResp.Content.ReadAsStringAsync());
        }

        // 5. DB unique index ux_platform_admins_single_bootstrap enforces at most one bootstrap admin physically
        await using (var vConn = new NpgsqlConnection(admConn))
        {
            await vConn.OpenAsync();
            await using var cntCmd = new NpgsqlCommand("SELECT COUNT(*)::int FROM control_admin.platform_admins;", vConn);
            Assert.Equal(1, Convert.ToInt32(await cntCmd.ExecuteScalarAsync()));

            await using var dupIns = new NpgsqlCommand(
                "INSERT INTO control_admin.platform_admins (admin_id, username, display_name, password_hash, password_salt, totp_secret_base32, is_bootstrap_admin) VALUES (@id, 'rogue', 'Rogue', 'h', 's', 'SECRET', TRUE);",
                vConn);
            dupIns.Parameters.AddWithValue("id", Guid.NewGuid());
            var pgEx = await Assert.ThrowsAsync<PostgresException>(() => dupIns.ExecuteNonQueryAsync());
            Assert.Equal("23505", pgEx.SqlState);
        }

        // 6. Valid provisioned admin signs in cleanly with PBKDF2-SHA512 + real TOTP code, while client owner login is rejected
        var liveTotp = PlatformAdminAuthenticator.ComputeTotpCode(totpSecret, DateTimeOffset.UtcNow);
        using (var loginReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/auth/login")
        {
            Content = JsonContent.Create(new { username = adminUser, password = StrongAdminPass, totpCode = liveTotp })
        })
        {
            loginReq.Headers.Add("X-Sim-Peer-Ip", "127.0.0.1");
            var loginResp = await prodClient.SendAsync(loginReq);
            Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
            var loginJson = await loginResp.Content.ReadFromJsonAsync<JsonElement>();
            var admToken = loginJson.GetProperty("accessToken").GetString()!;

            using var okAdminReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/tenants");
            okAdminReq.Headers.Add("X-Sim-Peer-Ip", "127.0.0.1");
            okAdminReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", admToken);
            Assert.Equal(HttpStatusCode.OK, (await prodClient.SendAsync(okAdminReq)).StatusCode);
        }

        // Public owner registration + login rejected at Admin Portal login
        var regOwnerResp = await prodClient.PostAsJsonAsync("/api/v1/client/auth/register", new
        {
            fullName = "Owner Attempt",
            email = "owner53@example.com",
            password = StrongAdminPass,
            phone = "+919900001122",
            restaurantBrandName = "Owner Cafe",
            countryCode = "IN",
            stateOrRegion = "Maharashtra",
            jurisdictionPackId = "IN-GST-DPDP"
        });
        Assert.Equal(HttpStatusCode.Created, regOwnerResp.StatusCode);
        var ownerToken = (await regOwnerResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        using (var ownerAtAdminLogin = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/auth/login")
        {
            Content = JsonContent.Create(new { username = "owner53@example.com", password = StrongAdminPass, totpCode = "123456" })
        })
        {
            ownerAtAdminLogin.Headers.Add("X-Sim-Peer-Ip", "127.0.0.1");
            Assert.Equal(HttpStatusCode.Unauthorized, (await prodClient.SendAsync(ownerAtAdminLogin)).StatusCode);
        }

        using (var ownerTokenOnAdmin = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/tenants"))
        {
            ownerTokenOnAdmin.Headers.Add("X-Sim-Peer-Ip", "127.0.0.1");
            ownerTokenOnAdmin.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await prodClient.SendAsync(ownerTokenOnAdmin)).StatusCode);
        }
    }

    [Fact]
    public async Task LocalTotpDisableFlag_AppliesStrictlyToLoopback_AndStillEnforcesMfaOnRemoteClients()
    {
        var (admConn, appConn) = await CreateFreshDbAsync();

        await using var factory = BuildControlPlaneFactory(
            admConn,
            appConn,
            "Production",
            bootstrapSecret: HighEntropyBootstrapSecret,
            allowedIps: "127.0.0.1,10.10.0.0/16",
            trustedProxies: "172.18.0.10",
            peerIpSimulationHeader: "X-Sim-Peer-Ip",
            localDisableAdminTotp: true);

        using var client = factory.CreateClient();

        // Loopback caller gets mfaRequired = false
        using (var statusLoop = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/auth/bootstrap-status"))
        {
            statusLoop.Headers.Add("X-Sim-Peer-Ip", "127.0.0.1");
            var stJson = await (await client.SendAsync(statusLoop)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(stJson.GetProperty("mfaRequired").GetBoolean());
        }

        // Allowlisted remote caller behind trusted proxy STILL sees mfaRequired = true
        using (var statusRemote = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/auth/bootstrap-status"))
        {
            statusRemote.Headers.Add("X-Sim-Peer-Ip", "172.18.0.10");
            statusRemote.Headers.Add("X-Real-IP", "10.10.42.7");
            var stJson = await (await client.SendAsync(statusRemote)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(stJson.GetProperty("mfaRequired").GetBoolean());
        }

        string totpSecret;
        using (var bsReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/auth/bootstrap")
        {
            Content = JsonContent.Create(new { username = "local_ops", displayName = "Local Ops", password = StrongAdminPass, bootstrapSecret = HighEntropyBootstrapSecret })
        })
        {
            bsReq.Headers.Add("X-Sim-Peer-Ip", "127.0.0.1");
            var bsResp = await client.SendAsync(bsReq);
            Assert.Equal(HttpStatusCode.Created, bsResp.StatusCode);
            var bsJson = await bsResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(bsJson.GetProperty("mfaRequired").GetBoolean());
            totpSecret = bsJson.GetProperty("totpSecretBase32").GetString()!;
        }

        // Loopback login succeeds with password only (no TOTP needed)
        using (var loopLogin = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/auth/login")
        {
            Content = JsonContent.Create(new { username = "local_ops", password = StrongAdminPass })
        })
        {
            loopLogin.Headers.Add("X-Sim-Peer-Ip", "127.0.0.1");
            var loginResp = await client.SendAsync(loopLogin);
            Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        }

        // Remote allowlisted client STILL cannot log in without TOTP even when flag is true
        using (var remoteNoTotp = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/auth/login")
        {
            Content = JsonContent.Create(new { username = "local_ops", password = StrongAdminPass })
        })
        {
            remoteNoTotp.Headers.Add("X-Sim-Peer-Ip", "172.18.0.10");
            remoteNoTotp.Headers.Add("X-Real-IP", "10.10.42.7");
            var denyResp = await client.SendAsync(remoteNoTotp);
            Assert.Equal(HttpStatusCode.Unauthorized, denyResp.StatusCode);
            Assert.Contains("MFA_TOTP_REQUIRED_OR_INVALID", await denyResp.Content.ReadAsStringAsync());
        }

        // Remote allowlisted client succeeds when providing valid TOTP
        var liveTotp = PlatformAdminAuthenticator.ComputeTotpCode(totpSecret, DateTimeOffset.UtcNow);
        using (var remoteWithTotp = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/auth/login")
        {
            Content = JsonContent.Create(new { username = "local_ops", password = StrongAdminPass, totpCode = liveTotp })
        })
        {
            remoteWithTotp.Headers.Add("X-Sim-Peer-Ip", "172.18.0.10");
            remoteWithTotp.Headers.Add("X-Real-IP", "10.10.42.7");
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(remoteWithTotp)).StatusCode);
        }
    }
}
