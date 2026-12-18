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

using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Pinnacle.Hosting;

/// <summary>
/// Centralized last-resort exception boundary shared by every PINNACLE HTTP host. Logs the full exception
/// server-side with a correlation id and returns a uniform JSON body that never leaks messages, stack traces or secrets.
/// </summary>
public sealed class GlobalExceptionMiddleware
{
    public const string CorrelationHeader = "X-Correlation-Id";

    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionMiddleware> _logger;

    public GlobalExceptionMiddleware(RequestDelegate next, ILogger<GlobalExceptionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext ctx)
    {
        try
        {
            await _next(ctx);
        }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
        {
            // Client disconnected; nothing to report.
            if (!ctx.Response.HasStarted)
            {
                ctx.Response.StatusCode = 499;
            }
        }
        catch (BadHttpRequestException ex)
        {
            await WriteAsync(ctx, ex.StatusCode, "BAD_REQUEST", "The request could not be processed.", ex, logAsError: false);
        }
        catch (Exception ex)
        {
            await WriteAsync(ctx, StatusCodes.Status500InternalServerError, "INTERNAL_ERROR", "An unexpected error occurred.", ex, logAsError: true);
        }
    }

    private async Task WriteAsync(HttpContext ctx, int status, string code, string message, Exception ex, bool logAsError)
    {
        var traceId = Activity.Current?.Id ?? ctx.TraceIdentifier;
        if (logAsError)
        {
            _logger.LogError(ex, "Unhandled exception {TraceId} on {Method} {Path}", traceId, ctx.Request.Method, ctx.Request.Path.Value);
        }
        else
        {
            _logger.LogWarning("Rejected request {TraceId} on {Method} {Path}: {ExceptionType}", traceId, ctx.Request.Method, ctx.Request.Path.Value, ex.GetType().Name);
        }

        if (ctx.Response.HasStarted)
        {
            ctx.Abort();
            return;
        }

        ctx.Response.Clear();
        ctx.Response.StatusCode = status;
        ctx.Response.Headers[CorrelationHeader] = traceId;
        await ctx.Response.WriteAsJsonAsync(new { error = code, message, traceId });
    }
}

public static class GlobalExceptionMiddlewareExtensions
{
    public static IApplicationBuilder UseGlobalExceptionBoundary(this IApplicationBuilder app) =>
        app.UseMiddleware<GlobalExceptionMiddleware>();
}
