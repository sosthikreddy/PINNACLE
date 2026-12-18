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
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Pinnacle.Data.Security;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Pinnacle.EdgeRelay;
using Pinnacle.LocalQrHost;
using Xunit;

namespace Pinnacle.ChaosTests;

public sealed class RateLimitFloodTests
{
    [Fact]
    public async Task FloodReturns429_ClosedTokenReturns401_CustomerOnStaffReturns403_And_EdgeRelayPurgesPostAck()
    {
        var engine = new GuestQrHostEngine(new GuestHostConfig(RateLimitMaxRequestsPerWindow: 5, RateLimitWindowSeconds: 60));
        await using var localHostFactory = new WebApplicationFactory<Pinnacle.LocalQrHost.Program>()
            .WithWebHostBuilder(b => b.ConfigureServices(services =>
            {
                services.AddSingleton(engine);
            }));

        using var client = localHostFactory.CreateClient();
        var tenantId = Guid.NewGuid();
        var outletId = Guid.NewGuid();
        var tableId = Guid.NewGuid();
        var session = engine.IssueTableQrSession(tenantId, outletId, tableId, "Table-T07");

        // 1. Valid requests succeed with card_400/hero_1080/PENDING_APPROVAL/zero-gating feedback
        var menuResp = await client.GetAsync($"/api/guest/{session.TokenId}/menu");
        Assert.Equal(HttpStatusCode.OK, menuResp.StatusCode);
        var menuJson = await menuResp.Content.ReadAsStringAsync();
        Assert.Contains("card_400.webp", menuJson);
        Assert.Contains("hero_1080.webp", menuJson);
        Assert.Contains("CONTAINS_DAIRY", menuJson);

        var cartResp = await client.PostAsJsonAsync($"/api/guest/{session.TokenId}/cart",
            new GuestCartPostRequest([new GuestCartLineInput(Guid.Parse("11111111-1111-7111-8111-111111111101"), 2, "Extra spicy")]));
        Assert.Equal(HttpStatusCode.OK, cartResp.StatusCode);
        var cartJson = await cartResp.Content.ReadAsStringAsync();
        Assert.Contains("PENDING_APPROVAL", cartJson);

        var fb1 = await client.PostAsJsonAsync($"/api/guest/{session.TokenId}/feedback", new GuestFeedbackPostRequest(1, "Cold soup"));
        Assert.Equal(HttpStatusCode.OK, fb1.StatusCode);
        Assert.Contains("g.page/r/pinnacle-outlet/review", await fb1.Content.ReadAsStringAsync());

        // 2. Flood same token/IP beyond 5 requests -> HTTP 429 TooManyRequests
        HttpResponseMessage? floodResponse = null;
        for (int i = 0; i < 6; i++)
        {
            floodResponse = await client.GetAsync($"/api/guest/{session.TokenId}/menu");
        }
        Assert.NotNull(floodResponse);
        Assert.Equal(HttpStatusCode.TooManyRequests, floodResponse!.StatusCode);

        // 3. Different table token from distinct IP -> verify closed/revoked token returns 401
        var session2 = engine.IssueTableQrSession(tenantId, outletId, Guid.NewGuid(), "Table-T08");
        Assert.True(engine.CloseOrRevokeTableToken(session2.TokenId));
        using var reqClosed = new HttpRequestMessage(HttpMethod.Get, $"/api/guest/{session2.TokenId}/menu");
        reqClosed.Headers.Add("X-Forwarded-For", "192.168.10.55");
        var closedResp = await client.SendAsync(reqClosed);
        Assert.Equal(HttpStatusCode.Unauthorized, closedResp.StatusCode);

        // 4a. Spoofed headers without signed token return 401 Unauthorized
        using var reqSpoofed = new HttpRequestMessage(HttpMethod.Post, "/api/staff/orders/void");
        reqSpoofed.Headers.Add("X-Token-Audience", RbacPolicyEngine.StaffAudience);
        reqSpoofed.Headers.Add("X-Staff-Role", nameof(StaffRole.Owner));
        reqSpoofed.Headers.Add("X-Outlet-Id", outletId.ToString());
        reqSpoofed.Headers.Add("X-Tenant-Id", tenantId.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(reqSpoofed)).StatusCode);

        // 4b. Customer-audience signed JWT hitting staff operational endpoint returns 403 Forbidden
        var tokenAuth = localHostFactory.Services.GetRequiredService<LocalHubTokenAuthority>();
        var licSnap = localHostFactory.Services.GetRequiredService<LocalLicenseAndSyncEngine>().GetStatusSnapshot();
        var customerJwt = tokenAuth.IssueSignedToken(
            licSnap.TenantId, licSnap.OutletId, Guid.NewGuid(), "Guest", StaffRole.Manager, 0, 0,
            audience: RbacPolicyEngine.CustomerAudience).Token;
        using var reqCustomerOnStaff = new HttpRequestMessage(HttpMethod.Post, "/api/staff/orders/void");
        reqCustomerOnStaff.Headers.Add("Authorization", $"Bearer {customerJwt}");
        var forbiddenResp = await client.SendAsync(reqCustomerOnStaff);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenResp.StatusCode);

        // 5. EdgeRelay Mode A refuse vs Opt-In ephemeral dispatch + strict post-ACK purge
        var relaySvc = new ZeroRetentionEdgeRelayService();
        relaySvc.ConfigureOutletMode(outletId, DataBoundaryMode.ModeA_StrictLocalOnly, optInEdgeRelayForGuests: true);
        await using var relayFactory = new WebApplicationFactory<Pinnacle.EdgeRelay.Program>()
            .WithWebHostBuilder(b => b.ConfigureServices(services => services.AddSingleton(relaySvc)));
        using var relayClient = relayFactory.CreateClient();

        var cipherBytes = Encoding.UTF8.GetBytes("AES-GCM-CIPHER-CART");
        var blockedRelay = await relayClient.PostAsJsonAsync("/api/relay/forward",
            new RelayEnvelopePostRequest(outletId, Convert.ToBase64String(cipherBytes)));
        Assert.Equal(HttpStatusCode.Forbidden, blockedRelay.StatusCode);

        relaySvc.ConfigureOutletMode(outletId, DataBoundaryMode.ModeB_ZeroKnowledgeCloudDr, optInEdgeRelayForGuests: true);
        var optInResp = await relayClient.PostAsJsonAsync("/api/relay/forward",
            new RelayEnvelopePostRequest(outletId, Convert.ToBase64String(cipherBytes)));
        Assert.Equal(HttpStatusCode.Accepted, optInResp.StatusCode);
        var enq = await optInResp.Content.ReadFromJsonAsync<EdgeRelayEnqueueResult>();
        Assert.NotNull(enq?.EnvelopeId);
        Assert.Equal(1, relaySvc.GetRetainedPayloadCount());

        var delivered = relaySvc.PopForLocalHubDelivery(enq!.EnvelopeId!.Value);
        Assert.NotNull(delivered);
        Assert.True(CryptographicOperations.FixedTimeEquals(cipherBytes, delivered!.EphemeralCiphertext));

        var ackResp = await relayClient.PostAsync($"/api/relay/ack/{enq.EnvelopeId}", null);
        Assert.Equal(HttpStatusCode.OK, ackResp.StatusCode);
        Assert.Equal(0, relaySvc.GetRetainedPayloadCount());
    }
}
