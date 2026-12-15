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
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Pinnacle.Domain.Enums;
using Pinnacle.OutletService;
using Pinnacle.Security.Certificates;
using Pinnacle.Security.Licensing;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class MtlsAndDevicePairingTests
{
    private static HttpClient CreateMtlsClient(X509Certificate2 expectedCaCert, X509Certificate2? clientCert)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, _) =>
        {
            if (cert is null) return false;
            using var serverCert = new X509Certificate2(cert);
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(expectedCaCert);
            return chain.Build(serverCert);
        };
        if (clientCert is not null)
        {
            handler.SslOptions.ClientCertificates = new X509CertificateCollection { clientCert };
        }

        return new HttpClient(handler);
    }

    [Fact]
    public async Task Enforces_Mtls_SeatLimits_RoleRestrictions_And_Instant_Crl_Revocation()
    {
        var tenantId = Guid.NewGuid();
        var outletA = Guid.NewGuid();
        var outletB = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

        IKeyProtector protector = OperatingSystem.IsWindows()
            ? new DpapiKeyProtector()
            : new AesGcmKeyProtector(RandomNumberGenerator.GetBytes(32));

        using var caA = OutletCertificateAuthority.Create(tenantId, outletA, protector);
        using var caB = OutletCertificateAuthority.Create(tenantId, outletB, protector);
        using var serverCertA = caA.IssueHubServerCertificate();
        var registry = new DeviceTrustRegistry();

        var licenseKeys = Ed25519LicenseAuthority.GenerateKeyPair();
        var bundle = Ed25519LicenseAuthority.SignBundle(new EntitlementPayload(
            Guid.NewGuid(),
            tenantId,
            outletA,
            "IN-GST-DPDP",
            new[] { PlatformModuleFlags.PosCore, PlatformModuleFlags.Kds },
            new Dictionary<StaffRole, int>
            {
                [StaffRole.Owner] = 1,
                [StaffRole.Cashier] = 1,
                [StaffRole.KitchenStaff] = 1
            },
            now.AddMinutes(-5),
            now.AddDays(30),
            now.AddDays(37),
            "k1"), licenseKeys.PrivateKey32);

        var evaluator = new OfflineLicenseEvaluator(licenseKeys.PublicKey32, new MonotonicClockGuard(new InMemoryMonotonicClockStore(), RandomNumberGenerator.GetBytes(32)));
        var pairing = new OutletPairingManager(caA, registry, evaluator, bundle);

        // Pair Owner (1/1) and Cashier (1/1); second Cashier must hit SEAT_LIMIT_EXCEEDED
        var ownerTicket = pairing.CreatePairingTicket(StaffRole.Owner, now);
        var ownerPair = pairing.CompletePairing(ownerTicket.ShortCode, "Owner Studio", now.AddSeconds(10));
        Assert.True(ownerPair.Succeeded);
        using var ownerCert = ownerPair.ClientCertificate!;

        var cashierTicket1 = pairing.CreatePairingTicket(StaffRole.Cashier, now);
        var cashierPair1 = pairing.CompletePairing(cashierTicket1.ShortCode, "Front POS 1", now.AddSeconds(15));
        Assert.True(cashierPair1.Succeeded);
        using var cashierCert = cashierPair1.ClientCertificate!;

        var cashierTicket2 = pairing.CreatePairingTicket(StaffRole.Cashier, now);
        var cashierPair2 = pairing.CompletePairing(cashierTicket2.ShortCode, "Front POS 2", now.AddSeconds(20));
        Assert.False(cashierPair2.Succeeded);
        Assert.Equal("SEAT_LIMIT_EXCEEDED", cashierPair2.ErrorCode);

        // Replay of used Owner pairing code and expired ticket both fail
        var replayPair = pairing.CompletePairing(ownerTicket.ShortCode, "Replay", now.AddSeconds(25));
        Assert.False(replayPair.Succeeded);
        Assert.Equal("INVALID_OR_USED_PAIRING_CODE", replayPair.ErrorCode);

        var kdsTicket = pairing.CreatePairingTicket(StaffRole.KitchenStaff, now, TimeSpan.FromSeconds(10));
        var expiredPair = pairing.CompletePairing(kdsTicket.ShortCode, "Late KDS", now.AddSeconds(30));
        Assert.False(expiredPair.Succeeded);
        Assert.Equal("PAIRING_CODE_EXPIRED", expiredPair.ErrorCode);

        // Start real HTTPS + mTLS Kestrel Hub on ephemeral localhost port
        var app = OutletHubHostBuilder.Build(
            Array.Empty<string>(),
            new OutletHubIdentity(tenantId, outletA),
            caA,
            registry,
            serverCertA,
            listenPort: 0);

        await app.StartAsync();
        try
        {
            var server = app.Services.GetRequiredService<IServer>();
            var addresses = server.Features.Get<IServerAddressesFeature>()!.Addresses;
            Assert.Single(addresses);
            Assert.StartsWith("https://", addresses.First(), StringComparison.OrdinalIgnoreCase);
            var httpsBase = new Uri(addresses.First());

            // 1. Plain HTTP to the Hub port fails directly at TLS handshake
            using (var plainHttp = new HttpClient(new SocketsHttpHandler { UseProxy = false }))
            {
                var plainUri = new UriBuilder(httpsBase) { Scheme = "http" }.Uri;
                await Assert.ThrowsAnyAsync<HttpRequestException>(() => plainHttp.GetAsync(new Uri(plainUri, "/hub/v1/device/me")));
            }

            // 2. Missing client certificate fails TLS/auth
            using (var noCertClient = CreateMtlsClient(caA.CaPublicCertificate, clientCert: null))
            {
                await Assert.ThrowsAnyAsync<Exception>(() => noCertClient.GetAsync(new Uri(httpsBase, "/hub/v1/device/me")));
            }

            // 3. Untrusted foreign CA cert (Outlet B) fails TLS/auth
            using var foreignCert = caB.IssueDeviceClientCertificate(Guid.NewGuid(), StaffRole.Owner);
            using (var foreignClient = CreateMtlsClient(caA.CaPublicCertificate, foreignCert))
            {
                await Assert.ThrowsAnyAsync<Exception>(() => foreignClient.GetAsync(new Uri(httpsBase, "/hub/v1/device/me")));
            }

            // 4. Valid Cashier mTLS succeeds on /hub/v1/device/me and /hub/v1/pos/shift-status, but gets 403 on KDS & Owner revoke
            using var cashierClient = CreateMtlsClient(caA.CaPublicCertificate, cashierCert);
            var meResp = await cashierClient.GetAsync(new Uri(httpsBase, "/hub/v1/device/me"));
            Assert.Equal(HttpStatusCode.OK, meResp.StatusCode);

            var posResp = await cashierClient.GetAsync(new Uri(httpsBase, "/hub/v1/pos/shift-status"));
            Assert.Equal(HttpStatusCode.OK, posResp.StatusCode);

            var kdsForbidden = await cashierClient.GetAsync(new Uri(httpsBase, "/hub/v1/kds/tickets"));
            Assert.Equal(HttpStatusCode.Forbidden, kdsForbidden.StatusCode);

            var revokeForbidden = await cashierClient.PostAsJsonAsync(new Uri(httpsBase, $"/hub/v1/owner/devices/{cashierPair1.DeviceId}/revoke"), new { });
            Assert.Equal(HttpStatusCode.Forbidden, revokeForbidden.StatusCode);

            // 5. Owner revokes Cashier device via CRL -> BOTH existing connection & new connection are rejected immediately!
            using var ownerClient = CreateMtlsClient(caA.CaPublicCertificate, ownerCert);
            var revokeOk = await ownerClient.PostAsJsonAsync(new Uri(httpsBase, $"/hub/v1/owner/devices/{cashierPair1.DeviceId}/revoke"), new { });
            Assert.Equal(HttpStatusCode.OK, revokeOk.StatusCode);

            try
            {
                var existingConnAfterRevoke = await cashierClient.GetAsync(new Uri(httpsBase, "/hub/v1/device/me"));
                Assert.True(existingConnAfterRevoke.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
            }
            catch (HttpRequestException)
            {
                // Expected if TLS handshake/session rejects the CRL-revoked certificate at transport layer
            }

            using var freshRevokedClient = CreateMtlsClient(caA.CaPublicCertificate, cashierCert);
            try
            {
                var afterRevoke = await freshRevokedClient.GetAsync(new Uri(httpsBase, "/hub/v1/device/me"));
                Assert.True(afterRevoke.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
            }
            catch (HttpRequestException)
            {
                // Expected if TLS handshake itself rejects the CRL-revoked certificate immediately
            }
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
