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

using Microsoft.AspNetCore.Mvc;
using Pinnacle.Domain.Enums;

namespace Pinnacle.LocalQrHost;

public sealed record GuestFeedbackPostRequest(int StarRating, string? Comment);
public sealed record GuestCartPostRequest(IReadOnlyList<GuestCartLineInput> Lines);

public static class LocalQrHostAppBuilder
{
    public static void MapGuestQrEndpoints(WebApplication app)
    {
        app.MapGet("/api/guest/{tokenId}/menu", (string tokenId, HttpContext ctx, GuestQrHostEngine engine) =>
        {
            var clientIp = ctx.Request.Headers["X-Forwarded-For"].FirstOrDefault() ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
            var (status, code, session) = engine.ValidateAndConsumeRateLimit(tokenId, clientIp, DateTimeOffset.UtcNow);
            if (status != 200 || session is null)
            {
                return Results.Json(new { code, status }, statusCode: status);
            }
            return Results.Ok(new { table = session.TableLabel, outletId = session.OutletId, items = engine.GetPublicMenu() });
        });

        app.MapPost("/api/guest/{tokenId}/cart", (string tokenId, [FromBody] GuestCartPostRequest body, HttpContext ctx, GuestQrHostEngine engine) =>
        {
            var clientIp = ctx.Request.Headers["X-Forwarded-For"].FirstOrDefault() ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
            var (status, code, session) = engine.ValidateAndConsumeRateLimit(tokenId, clientIp, DateTimeOffset.UtcNow);
            if (status != 200 || session is null)
            {
                return Results.Json(new { code, status }, statusCode: status);
            }
            var cart = engine.SubmitPendingCart(session, body.Lines);
            return Results.Ok(cart);
        });

        app.MapGet("/api/guest/{tokenId}/ebill", (string tokenId, HttpContext ctx, GuestQrHostEngine engine) =>
        {
            var clientIp = ctx.Request.Headers["X-Forwarded-For"].FirstOrDefault() ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
            var (status, code, session) = engine.ValidateAndConsumeRateLimit(tokenId, clientIp, DateTimeOffset.UtcNow);
            if (status != 200 || session is null)
            {
                return Results.Json(new { code, status }, statusCode: status);
            }
            return Results.Ok(new { ebill = engine.GetEBill(tokenId) ?? "PENDING_SETTLEMENT" });
        });

        app.MapPost("/api/guest/{tokenId}/feedback", (string tokenId, [FromBody] GuestFeedbackPostRequest body, HttpContext ctx, GuestQrHostEngine engine) =>
        {
            var clientIp = ctx.Request.Headers["X-Forwarded-For"].FirstOrDefault() ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
            var (status, code, session) = engine.ValidateAndConsumeRateLimit(tokenId, clientIp, DateTimeOffset.UtcNow);
            if (status != 200 || session is null)
            {
                return Results.Json(new { code, status }, statusCode: status);
            }
            var saved = engine.SubmitZeroGatedFeedback(body.StarRating, body.Comment, "https://g.page/r/pinnacle-outlet/review");
            return Results.Ok(saved);
        });

        app.MapPost("/api/staff/orders/void", (HttpContext ctx, GuestQrHostEngine engine) =>
        {
            var audience = ctx.Request.Headers["X-Token-Audience"].FirstOrDefault() ?? string.Empty;
            var roleText = ctx.Request.Headers["X-Staff-Role"].FirstOrDefault();
            var parsedRole = Enum.TryParse<StaffRole>(roleText, true, out var r) ? r : (StaffRole?)null;
            var outletId = Guid.TryParse(ctx.Request.Headers["X-Outlet-Id"].FirstOrDefault(), out var oid) ? oid : Guid.NewGuid();
            var tenantId = Guid.TryParse(ctx.Request.Headers["X-Tenant-Id"].FirstOrDefault(), out var tid) ? tid : Guid.NewGuid();

            var decision = engine.ValidateStaffEndpointAccess(audience, parsedRole, tenantId, outletId);
            if (!decision.Allowed)
            {
                return Results.Json(new { code = decision.DenialCode, message = decision.Message }, statusCode: 403);
            }
            return Results.Ok(new { status = "AUTHORIZED" });
        });
    }
}

public class Program
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddSingleton(new GuestQrHostEngine());
        var app = builder.Build();
        LocalQrHostAppBuilder.MapGuestQrEndpoints(app);
        app.Run();
    }
}
