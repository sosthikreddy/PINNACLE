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
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Pinnacle.Data.Ledger;
using Pinnacle.Data.Payments;
using Pinnacle.Data.Pos;
using Pinnacle.Data.Security;
using Pinnacle.Domain.Enums;
using Pinnacle.Hosting;
using Pinnacle.OutletService.Lan;
using Pinnacle.OutletService.Security;
using Pinnacle.Security.Certificates;

namespace Pinnacle.OutletService;

public sealed record OutletHubIdentity(Guid TenantId, Guid OutletId);

/// <summary>
/// Builds a single-outlet bound HTTPS + mandatory mTLS Local Hub host with instant CRL revocation enforcement.
/// </summary>
public static class OutletHubHostBuilder
{
    public static WebApplication Build(
        string[] args,
        OutletHubIdentity identity,
        OutletCertificateAuthority ca,
        DeviceTrustRegistry registry,
        X509Certificate2 serverCert,
        int listenPort = 0,
        bool configureWindowsService = false,
        string? pgConnectionString = null,
        int? lanDiscoveryPort = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        if (configureWindowsService && OperatingSystem.IsWindows())
        {
            builder.Host.UseWindowsService(opts => opts.ServiceName = "PINNACLE Local Outlet Hub");
        }

        builder.WebHost.UseUrls();
        var bindAny = string.Equals(Environment.GetEnvironmentVariable("PINNACLE_HUB_BIND_ANY"), "true", StringComparison.OrdinalIgnoreCase);
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = 2 * 1024 * 1024;
            kestrel.Listen(bindAny ? IPAddress.Any : IPAddress.Loopback, listenPort, listenOpts =>
            {
                listenOpts.Protocols = HttpProtocols.Http1AndHttp2;
                listenOpts.UseHttps(https =>
                {
                    https.ServerCertificate = serverCert;
                    https.SslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12;
                    https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
                    https.ClientCertificateValidation = (clientCert, _, _) =>
                        ca.TryValidateClientCertificate(clientCert, out var claims, out _) &&
                        claims is not null &&
                        claims.TenantId == identity.TenantId &&
                        claims.OutletId == identity.OutletId &&
                        registry.IsCertificateActive(claims.ThumbprintSha256);
                });
            });
        });

        builder.Services.AddSingleton(identity);
        builder.Services.AddSingleton(ca);
        builder.Services.AddSingleton(registry);
        builder.Services.AddSingleton<RbacAndIdempotencyInterceptor>();
        var effectivePg = !string.IsNullOrWhiteSpace(pgConnectionString)
            ? pgConnectionString
            : Environment.GetEnvironmentVariable("PINNACLE_OUTLET_PG_CONN");
        if (!string.IsNullOrWhiteSpace(effectivePg))
        {
            builder.Services.AddSingleton(new InvoiceLedgerService(effectivePg));
            builder.Services.AddSingleton(sp => new PosOrderLifecycleService(effectivePg, sp.GetRequiredService<InvoiceLedgerService>()));
            builder.Services.AddSingleton(new TerminalBlockLeaseService(effectivePg));
            builder.Services.AddSingleton(new PaymentWebhookService(effectivePg));
            builder.Services.AddSingleton(new StaffOperatorService(effectivePg));
        }

        var effDiscPort = lanDiscoveryPort
            ?? (int.TryParse(Environment.GetEnvironmentVariable("PINNACLE_LAN_DISCOVERY_PORT"), out var dp) ? dp : (int?)null);
        if (effDiscPort is > 0)
        {
            var localPosPort = int.TryParse(Environment.GetEnvironmentVariable("PINNACLE_LOCAL_POS_HTTP_PORT"), out var lp) ? lp : 5085;
            builder.Services.AddHostedService(_ => new PinnacleLanDiscoveryService(
                identity,
                listenPort > 0 ? listenPort : 5443,
                localPosPort,
                ca.CaSha256Thumbprint,
                effDiscPort.Value));
        }

        builder.Services.AddGrpc(options =>
        {
            options.Interceptors.Add<RbacAndIdempotencyInterceptor>();
        });

        var app = builder.Build();
        app.UseGlobalExceptionBoundary();

        // Defense-in-depth per-request certificate + CRL + outlet identity verification
        app.Use(async (ctx, next) =>
        {
            var cert = await ctx.Connection.GetClientCertificateAsync(ctx.RequestAborted);
            if (!ca.TryValidateClientCertificate(cert, out var claims, out var err) || claims is null)
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await ctx.Response.WriteAsJsonAsync(new { error = err ?? "UNAUTHORIZED_DEVICE" }, ctx.RequestAborted);
                return;
            }

            if (claims.TenantId != identity.TenantId || claims.OutletId != identity.OutletId)
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ctx.Response.WriteAsJsonAsync(new { error = "OUTLET_IDENTITY_MISMATCH" }, ctx.RequestAborted);
                return;
            }

            if (!registry.IsCertificateActive(claims.ThumbprintSha256))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ctx.Response.WriteAsJsonAsync(new { error = "DEVICE_REVOKED" }, ctx.RequestAborted);
                return;
            }

            ctx.Items["DeviceClaims"] = claims;
            await next();
        });

        app.MapGet("/hub/v1/device/me", (HttpContext ctx) =>
        {
            var claims = (DeviceCertificateClaims)ctx.Items["DeviceClaims"]!;
            return Results.Ok(new
            {
                deviceId = claims.DeviceId,
                tenantId = claims.TenantId,
                outletId = claims.OutletId,
                role = claims.Role.ToString(),
                caThumbprint = ca.CaSha256Thumbprint
            });
        });

        app.MapGet("/hub/v1/owner/devices", (HttpContext ctx, DeviceTrustRegistry reg) =>
        {
            var claims = (DeviceCertificateClaims)ctx.Items["DeviceClaims"]!;
            if (claims.Role != StaffRole.Owner)
            {
                return Results.Json(new { error = "OWNER_ROLE_REQUIRED" }, statusCode: StatusCodes.Status403Forbidden);
            }

            return Results.Ok(reg.ListDevices());
        });

        app.MapPost("/hub/v1/device/renew", (HttpContext ctx, OutletCertificateAuthority authority, DeviceTrustRegistry reg) =>
        {
            var claims = (DeviceCertificateClaims)ctx.Items["DeviceClaims"]!;
            if (!reg.IsCertificateActive(claims.ThumbprintSha256))
            {
                return Results.Json(new { error = "DEVICE_REVOKED_OR_INACTIVE" }, statusCode: StatusCodes.Status403Forbidden);
            }

            using var renewed = authority.IssueDeviceClientCertificate(claims.DeviceId, claims.Role);
            var newThumb = renewed.GetCertHashString(HashAlgorithmName.SHA256);
            var newExp = new DateTimeOffset(renewed.NotAfter.ToUniversalTime(), TimeSpan.Zero);
            if (!reg.TryRenewDeviceCertificate(claims.DeviceId, newThumb, newExp))
            {
                return Results.Json(new { error = "DEVICE_RENEWAL_DENIED" }, statusCode: StatusCodes.Status403Forbidden);
            }

            var exportPin = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var pfxB64 = Convert.ToBase64String(renewed.Export(X509ContentType.Pfx, exportPin));
            return Results.Ok(new { deviceId = claims.DeviceId, thumbprintSha256 = newThumb, expiresAtUtc = newExp, pfxBase64 = pfxB64, pfxPin = exportPin });
        });

        app.MapPost("/hub/v1/owner/devices/{deviceId:guid}/revoke", (Guid deviceId, HttpContext ctx, DeviceTrustRegistry reg) =>
        {
            var claims = (DeviceCertificateClaims)ctx.Items["DeviceClaims"]!;
            if (claims.Role != StaffRole.Owner)
            {
                return Results.Json(new { error = "OWNER_ROLE_REQUIRED" }, statusCode: StatusCodes.Status403Forbidden);
            }

            return reg.RevokeDevice(deviceId)
                ? Results.Ok(new { deviceId, status = "REVOKED" })
                : Results.NotFound(new { error = "DEVICE_NOT_FOUND" });
        });

        app.MapGet("/hub/v1/pos/shift-status", (HttpContext ctx) =>
        {
            var claims = (DeviceCertificateClaims)ctx.Items["DeviceClaims"]!;
            if (claims.Role is not (StaffRole.Owner or StaffRole.Manager or StaffRole.Cashier or StaffRole.Captain))
            {
                return Results.Json(new { error = "POS_ROLE_REQUIRED" }, statusCode: StatusCodes.Status403Forbidden);
            }

            return Results.Ok(new { outletId = claims.OutletId, role = claims.Role.ToString(), status = "READY" });
        });

        app.MapGet("/hub/v1/kds/tickets", async (HttpContext ctx) =>
        {
            var claims = (DeviceCertificateClaims)ctx.Items["DeviceClaims"]!;
            if (claims.Role is not (StaffRole.Owner or StaffRole.Manager or StaffRole.KitchenStaff))
            {
                return Results.Json(new { error = "KDS_ROLE_REQUIRED" }, statusCode: StatusCodes.Status403Forbidden);
            }

            var posSvc = ctx.RequestServices.GetService<PosOrderLifecycleService>();
            if (posSvc is null)
            {
                return Results.Ok(new { outletId = claims.OutletId, tickets = Array.Empty<object>() });
            }

            var tickets = await posSvc.ListKitchenTicketsForOutletAsync(claims.OutletId, ct: ctx.RequestAborted);
            return Results.Ok(new { outletId = claims.OutletId, tickets });
        });

        app.MapPost("/hub/v1/terminal-blocks/lease", async (TerminalBlockLeaseRequestBody req, HttpContext ctx) =>
        {
            var claims = (DeviceCertificateClaims)ctx.Items["DeviceClaims"]!;
            if (claims.Role is not (StaffRole.Owner or StaffRole.Manager or StaffRole.Cashier))
            {
                return Results.Json(new { error = "POS_CASHIER_OR_MANAGER_REQUIRED" }, statusCode: StatusCodes.Status403Forbidden);
            }

            var leaseSvc = ctx.RequestServices.GetService<TerminalBlockLeaseService>();
            if (leaseSvc is null)
            {
                return Results.Json(new { error = "OUTLET_DB_NOT_CONFIGURED" }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var block = await leaseSvc.LeaseOrResumeOfflineBlockAsync(
                claims.OutletId,
                claims.DeviceId,
                req.TerminalCode,
                req.ActorUserId ?? claims.DeviceId,
                req.BlockSize ?? 50,
                ct: ctx.RequestAborted);
            return Results.Ok(block);
        });

        app.MapGrpcService<CatalogGrpcServiceImpl>();
        app.MapGrpcService<OrderGrpcServiceImpl>();

        return app;
    }
}

public sealed record TerminalBlockLeaseRequestBody(string TerminalCode, Guid? ActorUserId = null, int? BlockSize = 50);
