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

using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Pinnacle.Hosting;
using Pinnacle.Security.Network;

namespace Pinnacle.EdgeRelay;

public sealed record RelayEnvelopePostRequest(Guid OutletId, string CiphertextBase64);

public static class EdgeRelayAppBuilder
{
    public static void MapEdgeRelayEndpoints(WebApplication app)
    {
        app.MapPost("/api/relay/forward", ([FromBody] RelayEnvelopePostRequest req, ZeroRetentionEdgeRelayService svc) =>
        {
            var bytes = Convert.FromBase64String(req.CiphertextBase64);
            var res = svc.SubmitEncryptedGuestEnvelope(req.OutletId, bytes);
            return Results.Json(res, statusCode: res.HttpStatus);
        });

        app.MapPost("/api/relay/ack/{envelopeId:guid}", (Guid envelopeId, ZeroRetentionEdgeRelayService svc) =>
        {
            var purged = svc.AcknowledgeAndPurgeEnvelope(envelopeId);
            return Results.Ok(new { envelopeId, purged, retainedCount = svc.GetRetainedPayloadCount() });
        });
    }
}

public class Program
{
    public static void Main(string[] args)
    {
        const long MaxRelayBodyBytes = 1 * 1024 * 1024;
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddSingleton<ZeroRetentionEdgeRelayService>();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = MaxRelayBodyBytes;
        });

        var corsRaw = builder.Configuration["PINNACLE_CORS_ALLOWED_ORIGINS"]
            ?? Environment.GetEnvironmentVariable("PINNACLE_CORS_ALLOWED_ORIGINS");
        builder.Services.AddCors(opts =>
        {
            opts.AddDefaultPolicy(policy =>
            {
                policy.SetIsOriginAllowed(origin =>
                        NetworkBoundaryPolicy.IsCorsOriginAllowed(origin, corsRaw, builder.Environment.IsProduction()))
                      .AllowAnyHeader()
                      .WithMethods("POST", "OPTIONS");
            });
        });

        var trustedProxiesRaw = builder.Configuration["PINNACLE_TRUSTED_PROXIES"]
            ?? Environment.GetEnvironmentVariable("PINNACLE_TRUSTED_PROXIES");
        var relayRatePerMin = NetworkBoundaryPolicy.ParseRateLimitPerMinute(
            builder.Configuration["PINNACLE_RATE_LIMIT_RELAY_PER_MIN"]
            ?? Environment.GetEnvironmentVariable("PINNACLE_RATE_LIMIT_RELAY_PER_MIN"),
            240);
        builder.Services.AddRateLimiter(opts =>
        {
            opts.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            opts.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpCtx =>
            {
                var ip = NetworkBoundaryPolicy.ResolveTrustedClientIp(
                    httpCtx.Connection.RemoteIpAddress,
                    httpCtx.Request.Headers["X-Real-IP"].FirstOrDefault(),
                    httpCtx.Request.Headers["X-Forwarded-For"].FirstOrDefault(),
                    trustedProxiesRaw)?.ToString() ?? "local-test";
                return RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = relayRatePerMin,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true
                });
            });
        });

        var app = builder.Build();
        app.UseGlobalExceptionBoundary();
        app.Use(async (ctx, next) =>
        {
            foreach (var kv in NetworkBoundaryPolicy.BuildSecurityHeaders(ctx.Request.IsHttps, isStrictAdminOrigin: false, ctx.Request.Path.StartsWithSegments("/api")))
            {
                ctx.Response.Headers[kv.Key] = kv.Value;
            }
            if (ctx.Request.ContentLength is > MaxRelayBodyBytes)
            {
                ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                await ctx.Response.WriteAsJsonAsync(new { error = "PAYLOAD_TOO_LARGE" }, ctx.RequestAborted);
                return;
            }
            await next();
        });
        app.UseCors();
        app.UseRateLimiter();
        EdgeRelayAppBuilder.MapEdgeRelayEndpoints(app);
        app.Run();
    }
}
