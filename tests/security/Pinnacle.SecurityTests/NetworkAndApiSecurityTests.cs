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
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Pinnacle.EdgeRelay;
using Pinnacle.LocalQrHost;
using Pinnacle.Security.Network;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class NetworkAndApiSecurityTests
{
    private sealed class SimPeerFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, nxt) =>
            {
                if (ctx.Request.Headers.TryGetValue("X-Test-Peer-Ip", out var raw) &&
                    IPAddress.TryParse(raw.FirstOrDefault(), out var ip))
                {
                    ctx.Connection.RemoteIpAddress = ip;
                }
                else
                {
                    ctx.Connection.RemoteIpAddress ??= IPAddress.Loopback;
                }
                await nxt();
            });
            next(app);
        };
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Pinnacle.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate PINNACLE repo root from test directory.");
    }

    [Fact]
    public void NetworkBoundaryPolicy_Enforces_Cidr_Lan_TrustedProxy_And_NonWildcardCors()
    {
        // RFC1918 private LAN & loopback offline detection
        Assert.True(NetworkBoundaryPolicy.IsPrivateOrLoopbackLanIp(IPAddress.Parse("127.0.0.1")));
        Assert.True(NetworkBoundaryPolicy.IsPrivateOrLoopbackLanIp(IPAddress.Parse("192.168.1.45")));
        Assert.True(NetworkBoundaryPolicy.IsPrivateOrLoopbackLanIp(IPAddress.Parse("10.0.22.9")));
        Assert.True(NetworkBoundaryPolicy.IsPrivateOrLoopbackLanIp(IPAddress.Parse("172.18.0.5")));
        Assert.False(NetworkBoundaryPolicy.IsPrivateOrLoopbackLanIp(IPAddress.Parse("203.0.113.5")));

        // Strict non-wildcard CORS in Production (rejects *, http:// in Production, and unlisted origins)
        Assert.False(NetworkBoundaryPolicy.IsCorsOriginAllowed("https://evil.example", "*", isProduction: true));
        Assert.False(NetworkBoundaryPolicy.IsCorsOriginAllowed("https://evil.example", "https://app.pinnacle.example", isProduction: true));
        Assert.False(NetworkBoundaryPolicy.IsCorsOriginAllowed("http://app.pinnacle.example", "http://app.pinnacle.example", isProduction: true));
        Assert.True(NetworkBoundaryPolicy.IsCorsOriginAllowed("https://app.pinnacle.example", "https://app.pinnacle.example,https://ops.pinnacle.example", isProduction: true));
    }

    [Fact]
    public async Task LocalQrHost_Production_Enforces_Cors_RateLimit_SizeLimit_SecurityHeaders_And_InternalBoundary()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pinnacle-net-qr-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await using var factory = new WebApplicationFactory<Pinnacle.LocalQrHost.Program>()
                .WithWebHostBuilder(b => b
                    .UseEnvironment("Production")
                    .UseSetting("PINNACLE_MENU_DATA_DIR", tempDir)
                    .UseSetting("PINNACLE_OWNER_PIN", "654321")
                    .UseSetting("PINNACLE_CORS_ALLOWED_ORIGINS", "https://app.pinnacle.local")
                    .UseSetting("PINNACLE_TRUSTED_PROXIES", "172.18.0.10")
                    .UseSetting("PINNACLE_RATE_LIMIT_AUTH_PER_MIN", "3")
                    .ConfigureServices(s => s.AddSingleton<IStartupFilter>(new SimPeerFilter())));
            using var client = factory.CreateClient();

            // 1. Security Headers verified cleanly on responses
            var healthResp = await client.GetAsync("/health");
            Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);
            Assert.Equal("nosniff", healthResp.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("DENY", healthResp.Headers.GetValues("X-Frame-Options").Single());
            Assert.Equal("none", healthResp.Headers.GetValues("X-Permitted-Cross-Domain-Policies").Single());

            // 2. Explicit CORS allows listed HTTPS origin and rejects unlisted origins without ACAO
            using (var okCors = new HttpRequestMessage(HttpMethod.Options, "/health"))
            {
                okCors.Headers.Add("Origin", "https://app.pinnacle.local");
                okCors.Headers.Add("Access-Control-Request-Method", "GET");
                var resp = await client.SendAsync(okCors);
                Assert.True(resp.Headers.TryGetValues("Access-Control-Allow-Origin", out var acao));
                Assert.Equal("https://app.pinnacle.local", acao!.Single());
            }

            using (var badCors = new HttpRequestMessage(HttpMethod.Options, "/health"))
            {
                badCors.Headers.Add("Origin", "https://attacker.example");
                badCors.Headers.Add("Access-Control-Request-Method", "GET");
                var resp = await client.SendAsync(badCors);
                Assert.False(resp.Headers.Contains("Access-Control-Allow-Origin"));
            }

            // 3. Oversized request body (> 4 MB) rejected with 413 PayloadTooLarge
            using (var hugeReq = new HttpRequestMessage(HttpMethod.Post, "/api/local-pos/auth/owner-pin-login")
            {
                Content = new ByteArrayContent(new byte[4 * 1024 * 1024 + 1024])
            })
            {
                hugeReq.Headers.Add("X-Test-Peer-Ip", "192.168.1.50");
                Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await client.SendAsync(hugeReq)).StatusCode);
            }

            // 4. Direct unproxied public internet IP accessing internal POS routes rejected 403 DIRECT_INTERNAL_API_FORBIDDEN,
            //    while offline store LAN IP (192.168.1.50) and trusted reverse proxy (172.18.0.10) remain operational!
            using (var publicDirectReq = new HttpRequestMessage(HttpMethod.Get, "/api/local-pos/status"))
            {
                publicDirectReq.Headers.Add("X-Test-Peer-Ip", "198.51.100.25");
                var r = await client.SendAsync(publicDirectReq);
                Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
                Assert.Contains("DIRECT_INTERNAL_API_FORBIDDEN", await r.Content.ReadAsStringAsync());
            }

            // Store offline LAN access reaches auth check cleanly (401 -> requires valid JWT, NOT blocked by network boundary)
            using (var lanReq = new HttpRequestMessage(HttpMethod.Get, "/api/local-pos/status"))
            {
                lanReq.Headers.Add("X-Test-Peer-Ip", "192.168.1.50");
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(lanReq)).StatusCode);
            }

            // Trusted Nginx proxy forwarding reaches auth check cleanly
            using (var proxyReq = new HttpRequestMessage(HttpMethod.Get, "/api/local-pos/status"))
            {
                proxyReq.Headers.Add("X-Test-Peer-Ip", "172.18.0.10");
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(proxyReq)).StatusCode);
            }

            // Guest QR still accessible cleanly from public / Wi-Fi traffic
            var demoQr = await client.GetAsync("/api/guest/demo-session");
            Assert.Equal(HttpStatusCode.OK, demoQr.StatusCode);

            // 5. Auth rate limiting returns 429 TooManyRequests beyond configured threshold (3/min on distinct LAN IP)
            for (var i = 0; i < 3; i++)
            {
                using var r = new HttpRequestMessage(HttpMethod.Post, "/api/local-pos/auth/owner-pin-login")
                {
                    Content = JsonContent.Create(new { pin = "000000" })
                };
                r.Headers.Add("X-Test-Peer-Ip", "192.168.1.88");
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(r)).StatusCode);
            }

            using (var rateLimitedReq = new HttpRequestMessage(HttpMethod.Post, "/api/local-pos/auth/owner-pin-login")
            {
                Content = JsonContent.Create(new { pin = "000000" })
            })
            {
                rateLimitedReq.Headers.Add("X-Test-Peer-Ip", "192.168.1.88");
                var rlResp = await client.SendAsync(rateLimitedReq);
                Assert.Equal(HttpStatusCode.TooManyRequests, rlResp.StatusCode);
                Assert.True(rlResp.Headers.Contains("Retry-After"));
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ControlPlane_And_EdgeRelay_Enforce_Cors_RateLimit_SizeLimit_And_SecurityHeaders()
    {
        var adminConn = Environment.GetEnvironmentVariable("PINNACLE_PG_ADMIN_CONN")
            ?? throw new InvalidOperationException("PINNACLE_PG_ADMIN_CONN required.");
        var appConn = Environment.GetEnvironmentVariable("PINNACLE_PG_APP_CONN") ?? adminConn;

        await using (var cpFactory = new WebApplicationFactory<global::Program>()
            .WithWebHostBuilder(b => b
                .UseEnvironment("Production")
                .UseSetting("PINNACLE_PG_ADMIN_CONN", adminConn)
                .UseSetting("PINNACLE_PG_APP_CONN", appConn)
                .UseSetting("PINNACLE_CORS_ALLOWED_ORIGINS", "https://ops.pinnacle.local")
                .UseSetting("PINNACLE_ADMIN_ALLOWED_IPS", "127.0.0.1")
                .UseSetting("PINNACLE_RATE_LIMIT_AUTH_PER_MIN", "2")
                .ConfigureServices(s => s.AddSingleton<IStartupFilter>(new SimPeerFilter()))))
        {
            using var client = cpFactory.CreateClient();

            // Admin routes completely hidden on public client zone (404)
            using (var publicZoneAdmin = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/tenants"))
            {
                publicZoneAdmin.Headers.Add("X-Pinnacle-Zone", "public-client");
                Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(publicZoneAdmin)).StatusCode);
            }

            // CORS explicit allow vs deny
            using (var okCors = new HttpRequestMessage(HttpMethod.Options, "/health"))
            {
                okCors.Headers.Add("Origin", "https://ops.pinnacle.local");
                okCors.Headers.Add("Access-Control-Request-Method", "GET");
                var resp = await client.SendAsync(okCors);
                Assert.Equal("https://ops.pinnacle.local", resp.Headers.GetValues("Access-Control-Allow-Origin").Single());
            }

            using (var badCors = new HttpRequestMessage(HttpMethod.Options, "/health"))
            {
                badCors.Headers.Add("Origin", "https://rogue.example");
                badCors.Headers.Add("Access-Control-Request-Method", "GET");
                var resp = await client.SendAsync(badCors);
                Assert.False(resp.Headers.Contains("Access-Control-Allow-Origin"));
            }

            // Request body > 4 MB rejected 413
            using (var hugeReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/client/auth/login")
            {
                Content = new ByteArrayContent(new byte[4 * 1024 * 1024 + 512])
            })
            {
                Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await client.SendAsync(hugeReq)).StatusCode);
            }

            // Auth rate limit returns 429 on 3rd attempt
            for (var i = 0; i < 2; i++)
            {
                using var loginTry = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/auth/login")
                {
                    Content = JsonContent.Create(new { username = "nonexistent", password = "wrong", totpCode = "000000" })
                };
                loginTry.Headers.Add("X-Test-Peer-Ip", "127.0.0.1");
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(loginTry)).StatusCode);
            }

            using (var throttled = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/auth/login")
            {
                Content = JsonContent.Create(new { username = "nonexistent", password = "wrong", totpCode = "000000" })
            })
            {
                throttled.Headers.Add("X-Test-Peer-Ip", "127.0.0.1");
                Assert.Equal(HttpStatusCode.TooManyRequests, (await client.SendAsync(throttled)).StatusCode);
            }
        }

        // EdgeRelay enforces 1 MB payload cap & security headers
        await using (var relayFactory = new WebApplicationFactory<Pinnacle.EdgeRelay.Program>()
            .WithWebHostBuilder(b => b
                .UseEnvironment("Production")
                .ConfigureServices(s => s.AddSingleton<IStartupFilter>(new SimPeerFilter()))))
        {
            using var relayClient = relayFactory.CreateClient();
            using var hugeRelay = new HttpRequestMessage(HttpMethod.Post, "/api/relay/forward")
            {
                Content = new ByteArrayContent(new byte[1024 * 1024 + 256])
            };
            var resp = await relayClient.SendAsync(hugeRelay);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, resp.StatusCode);
            Assert.Equal("nosniff", resp.Headers.GetValues("X-Content-Type-Options").Single());
        }
    }

    [Fact]
    public void DockerCompose_And_NginxConfig_Enforce_InternalPortIsolation_Tls_And_GatewayHardening()
    {
        var root = LocateRepoRoot();
        var compose = File.ReadAllText(Path.Combine(root, "deploy", "docker", "docker-compose.yml"));
        var nginx = File.ReadAllText(Path.Combine(root, "deploy", "docker", "nginx", "default.conf"));

        // Internal backends must NOT be published on 0.0.0.0
        Assert.DoesNotContain("0.0.0.0:5080:8080", compose);
        Assert.DoesNotContain("0.0.0.0:5090:8080", compose);
        Assert.DoesNotContain("0.0.0.0:5500:5500", compose);
        Assert.Contains("127.0.0.1:5080:8080", compose);
        Assert.Contains("127.0.0.1:5090:8080", compose);
        Assert.Contains("PINNACLE_TRUSTED_PROXIES", compose);

        // Nginx gateway enforces TLS 1.2/1.3, rate limits, security headers, CSP, and admin zone separation
        Assert.Contains("server_tokens off;", nginx);
        Assert.Contains("limit_req_zone", nginx);
        Assert.Contains("limit_req_status 429;", nginx);
        Assert.Contains("ssl_protocols TLSv1.2 TLSv1.3;", nginx);
        Assert.Contains("Strict-Transport-Security", nginx);
        Assert.Contains("Content-Security-Policy", nginx);
        Assert.Contains("location ^~ /api/v1/admin", nginx);
        Assert.Contains("location /api/local-pos/", nginx);
    }
}
