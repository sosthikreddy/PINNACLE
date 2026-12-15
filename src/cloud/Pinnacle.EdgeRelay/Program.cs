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
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddSingleton<ZeroRetentionEdgeRelayService>();
        var app = builder.Build();
        EdgeRelayAppBuilder.MapEdgeRelayEndpoints(app);
        app.Run();
    }
}
