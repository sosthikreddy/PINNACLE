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
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Pinnacle.Domain.Enums;
using Pinnacle.OutletService;
using Pinnacle.Security.Certificates;
using Pinnacle.Security.Licensing;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class PersistentCaAndDeviceTrustTests
{
    private static HttpClient CreateMtlsClient(X509Certificate2 expectedCaCert, X509Certificate2? clientCert)
    {
        var handler = new SocketsHttpHandler { UseProxy = false };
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
    public async Task Section6_CaAndDeviceTrust_SurviveMultipleRestarts_EnforceRevocationExpirationUnknownCa_And_SupportBackupRotationRenewal()
    {
        var pkiDir = Path.Combine(Path.GetTempPath(), $"pinnacle-pki-{Guid.NewGuid():N}");
        Directory.CreateDirectory(pkiDir);
        var tenantId = Guid.NewGuid();
        var outletId = Guid.NewGuid();
        var caPath = Path.Combine(pkiDir, "outlet-ca.enc.json");
        var trustPath = Path.Combine(pkiDir, "device-trust.enc.json");

        try
        {
            var licenseKeys = Ed25519LicenseAuthority.GenerateKeyPair();
            var now = DateTimeOffset.UtcNow;
            var bundle = Ed25519LicenseAuthority.SignBundle(new EntitlementPayload(
                Guid.NewGuid(),
                tenantId,
                outletId,
                "IN-GST-DPDP",
                [PlatformModuleFlags.PosCore, PlatformModuleFlags.Kds],
                new Dictionary<StaffRole, int>
                {
                    [StaffRole.Owner] = 2,
                    [StaffRole.Cashier] = 4,
                    [StaffRole.KitchenStaff] = 4
                },
                now.AddMinutes(-5),
                now.AddDays(30),
                now.AddDays(37),
                "k1"), licenseKeys.PrivateKey32);
            var evaluator = new OfflineLicenseEvaluator(
                licenseKeys.PublicKey32,
                new MonotonicClockGuard(new InMemoryMonotonicClockStore(), RandomNumberGenerator.GetBytes(32)));

            // 1. First boot: Create persistent CA + DeviceTrustRegistry using platform persistent protector
            //    (verify plaintext private key is never written unencrypted to disk)
            IKeyProtector protector1 = PersistentKeyProtectorFactory.CreateForStore(pkiDir);
            string originalCaThumbprint;
            Guid cashierDeviceId;
            X509Certificate2 ownerCert;
            X509Certificate2 cashierCert;
            byte[] caBackupBlob;

            using (var ca1 = OutletCertificateAuthority.LoadOrCreate(tenantId, outletId, protector1, caPath))
            {
                originalCaThumbprint = ca1.CaSha256Thumbprint;
                var caDiskText = File.ReadAllText(caPath);
                Assert.DoesNotContain("BEGIN PRIVATE KEY", caDiskText);
                Assert.DoesNotContain("BEGIN EC PRIVATE KEY", caDiskText);

                var trust1 = DeviceTrustRegistry.OpenPersistent(trustPath, protector1);
                var pairing1 = new OutletPairingManager(ca1, trust1, evaluator, bundle);

                // 2 & 3. Pair Owner & Cashier devices and issue device certificates
                var ownerTicket = pairing1.CreatePairingTicket(StaffRole.Owner, now);
                var ownerRes = pairing1.CompletePairing(ownerTicket.ShortCode, "Owner Tablet", now.AddSeconds(2));
                Assert.True(ownerRes.Succeeded);
                ownerCert = ownerRes.ClientCertificate!;

                var cashierTicket = pairing1.CreatePairingTicket(StaffRole.Cashier, now);
                var cashierRes = pairing1.CompletePairing(cashierTicket.ShortCode, "Counter POS 1", now.AddSeconds(4));
                Assert.True(cashierRes.Succeeded);
                cashierDeviceId = cashierRes.DeviceId!.Value;
                cashierCert = cashierRes.ClientCertificate!;

                caBackupBlob = ca1.ExportEncryptedBackup("BackupVaultPass#2026!");
            }

            // Verify unknown CA certificate fails cleanly
            using var rogueCa = OutletCertificateAuthority.Create(tenantId, outletId, new AesGcmKeyProtector(RandomNumberGenerator.GetBytes(32)));
            using var unknownCaClientCert = rogueCa.IssueDeviceClientCertificate(Guid.NewGuid(), StaffRole.Cashier);

            // 4 & 5 & 6. Restart #1: Reload CA and DeviceTrustRegistry with fresh protector instance (no shared RAM state)
            IKeyProtector protector2 = PersistentKeyProtectorFactory.CreateForStore(pkiDir);
            using (var ca2 = OutletCertificateAuthority.LoadOrCreate(tenantId, outletId, protector2, caPath))
            {
                Assert.Equal(originalCaThumbprint, ca2.CaSha256Thumbprint);
                var trust2 = DeviceTrustRegistry.OpenPersistent(trustPath, protector2);
                Assert.Equal(2, trust2.ListDevices().Count);

                using var serverCert2 = ca2.IssueHubServerCertificate();
                var hub2 = OutletHubHostBuilder.Build([], new OutletHubIdentity(tenantId, outletId), ca2, trust2, serverCert2, listenPort: 0);
                await hub2.StartAsync();
                try
                {
                    var httpsUri = new Uri(hub2.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());

                    // Existing paired Cashier device remains trusted over mTLS after restart!
                    using (var cashierClient = CreateMtlsClient(ca2.CaPublicCertificate, cashierCert))
                    {
                        var meResp = await cashierClient.GetAsync(new Uri(httpsUri, "/hub/v1/device/me"));
                        Assert.Equal(HttpStatusCode.OK, meResp.StatusCode);

                        // Device certificate renewal issues new cert & retires old thumbprint cleanly
                        var renewResp = await cashierClient.PostAsync(new Uri(httpsUri, "/hub/v1/device/renew"), null);
                        Assert.Equal(HttpStatusCode.OK, renewResp.StatusCode);
                        var renewDoc = await renewResp.Content.ReadFromJsonAsync<JsonElement>();
                        var renewedPfx = Convert.FromBase64String(renewDoc.GetProperty("pfxBase64").GetString()!);
                        var renewedPin = renewDoc.GetProperty("pfxPin").GetString()!;
                        using var renewedCashierCert = new X509Certificate2(renewedPfx, renewedPin, X509KeyStorageFlags.Exportable);

                        // Old Cashier cert rejected immediately after renewal!
                        try
                        {
                            var staleResp = await cashierClient.GetAsync(new Uri(httpsUri, "/hub/v1/device/me"));
                            Assert.True(staleResp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
                        }
                        catch (HttpRequestException) { }

                        cashierCert.Dispose();
                        cashierCert = new X509Certificate2(renewedPfx, renewedPin, X509KeyStorageFlags.Exportable);
                    }

                    // 10. Expired certificate rejected loudly
                    using var expiredCert = ca2.IssueDeviceClientCertificate(
                        Guid.NewGuid(),
                        StaffRole.Cashier,
                        validity: TimeSpan.FromMinutes(1),
                        issuedAtUtc: DateTimeOffset.UtcNow.AddDays(-2));
                    Assert.False(ca2.TryValidateClientCertificate(expiredCert, out _, out var expErr));
                    Assert.Equal("EXPIRED_CLIENT_CERTIFICATE", expErr);

                    // 11. Unknown CA cert rejected over mTLS
                    using (var unknownClient = CreateMtlsClient(ca2.CaPublicCertificate, unknownCaClientCert))
                    {
                        await Assert.ThrowsAnyAsync<Exception>(() => unknownClient.GetAsync(new Uri(httpsUri, "/hub/v1/device/me")));
                    }

                    // Renewed Cashier cert succeeds, then Owner revokes Cashier device (Step 7)
                    using (var renewedClient = CreateMtlsClient(ca2.CaPublicCertificate, cashierCert))
                    {
                        Assert.Equal(HttpStatusCode.OK, (await renewedClient.GetAsync(new Uri(httpsUri, "/hub/v1/device/me"))).StatusCode);
                    }
                    using (var ownerClient = CreateMtlsClient(ca2.CaPublicCertificate, ownerCert))
                    {
                        var revResp = await ownerClient.PostAsJsonAsync(new Uri(httpsUri, $"/hub/v1/owner/devices/{cashierDeviceId}/revoke"), new { });
                        Assert.Equal(HttpStatusCode.OK, revResp.StatusCode);
                    }
                }
                finally
                {
                    await hub2.StopAsync();
                    await hub2.DisposeAsync();
                }
            }

            // 8 & 9. Restart #2: Reload CA & DeviceTrustRegistry again -> revoked Cashier remains revoked, Owner remains trusted!
            IKeyProtector protector3 = PersistentKeyProtectorFactory.CreateForStore(pkiDir);
            using (var ca3 = OutletCertificateAuthority.LoadOrCreate(tenantId, outletId, protector3, caPath))
            {
                Assert.Equal(originalCaThumbprint, ca3.CaSha256Thumbprint);
                var trust3 = DeviceTrustRegistry.OpenPersistent(trustPath, protector3);
                Assert.False(trust3.IsCertificateActive(cashierCert.GetCertHashString(HashAlgorithmName.SHA256)));
                Assert.True(trust3.IsCertificateActive(ownerCert.GetCertHashString(HashAlgorithmName.SHA256)));

                using var serverCert3 = ca3.IssueHubServerCertificate();
                var hub3 = OutletHubHostBuilder.Build([], new OutletHubIdentity(tenantId, outletId), ca3, trust3, serverCert3, listenPort: 0);
                await hub3.StartAsync();
                try
                {
                    var httpsUri = new Uri(hub3.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());

                    using (var revokedClient = CreateMtlsClient(ca3.CaPublicCertificate, cashierCert))
                    {
                        try
                        {
                            var r = await revokedClient.GetAsync(new Uri(httpsUri, "/hub/v1/device/me"));
                            Assert.True(r.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
                        }
                        catch (HttpRequestException) { }
                    }

                    using (var ownerClient = CreateMtlsClient(ca3.CaPublicCertificate, ownerCert))
                    {
                        Assert.Equal(HttpStatusCode.OK, (await ownerClient.GetAsync(new Uri(httpsUri, "/hub/v1/owner/devices"))).StatusCode);
                    }
                }
                finally
                {
                    await hub3.StopAsync();
                    await hub3.DisposeAsync();
                }

                // Safe protector re-wrap + encrypted backup restore + graceful CA rollover preserve pre-existing device trust
                var rotatedKeyProtector = new AesGcmKeyProtector(RandomNumberGenerator.GetBytes(32));
                ca3.ReWrapWithNewProtector(rotatedKeyProtector);
                ca3.RotateCaAuthority(keepPreviousCaTrusted: true);
                Assert.NotEqual(originalCaThumbprint, ca3.CaSha256Thumbprint);
                Assert.True(ca3.TryValidateClientCertificate(ownerCert, out var ownerClaimsAfterRot, out _));
                Assert.NotNull(ownerClaimsAfterRot);
            }

            // Backup restore onto a fresh host/protector restores identical CA thumbprint & trusts Owner cert
            var freshRestorePath = Path.Combine(pkiDir, "restored-ca.enc.json");
            var newHostProtector = new AesGcmKeyProtector(RandomNumberGenerator.GetBytes(32));
            using (var restoredCa = OutletCertificateAuthority.RestoreFromEncryptedBackup(
                tenantId, outletId, caBackupBlob, "BackupVaultPass#2026!", newHostProtector, freshRestorePath))
            {
                Assert.Equal(originalCaThumbprint, restoredCa.CaSha256Thumbprint);
                Assert.True(restoredCa.TryValidateClientCertificate(ownerCert, out _, out _));
            }

            ownerCert.Dispose();
            cashierCert.Dispose();
        }
        finally
        {
            if (Directory.Exists(pkiDir)) Directory.Delete(pkiDir, recursive: true);
        }
    }
}
