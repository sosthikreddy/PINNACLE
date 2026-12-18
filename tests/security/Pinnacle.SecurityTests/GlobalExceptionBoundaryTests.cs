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
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Pinnacle.Hosting;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class GlobalExceptionBoundaryTests
{
    private static async Task<HttpClient> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.UseGlobalExceptionBoundary();
        app.MapGet("/boom", () => { throw new InvalidOperationException("secret-connection-string Password=hunter2"); });
        app.MapGet("/ok", () => Results.Ok(new { fine = true }));
        await app.StartAsync();
        return app.GetTestClient();
    }

    [Fact]
    public async Task UnhandledException_Returns500WithTraceIdAndNoInternalDetail()
    {
        var client = await StartAsync();
        var resp = await client.GetAsync("/boom");
        var body = await resp.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, resp.StatusCode);
        Assert.DoesNotContain("hunter2", body);
        Assert.DoesNotContain("InvalidOperationException", body);
        Assert.DoesNotContain("   at ", body);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("INTERNAL_ERROR", doc.RootElement.GetProperty("error").GetString());
        var traceId = doc.RootElement.GetProperty("traceId").GetString();
        Assert.False(string.IsNullOrWhiteSpace(traceId));
        Assert.Equal(traceId, resp.Headers.GetValues(GlobalExceptionMiddleware.CorrelationHeader).Single());
    }

    [Fact]
    public async Task HealthyRequest_PassesThroughUntouched()
    {
        var client = await StartAsync();
        var resp = await client.GetAsync("/ok");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Contains("fine", await resp.Content.ReadAsStringAsync());
    }
}

