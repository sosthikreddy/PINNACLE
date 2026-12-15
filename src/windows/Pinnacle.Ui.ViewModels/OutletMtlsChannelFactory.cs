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

using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Grpc.Net.Client;

namespace Pinnacle.Ui.ViewModels;

/// <summary>
/// Creates pinned Private-CA mutual-TLS gRPC channels from Windows WinUI 3 apps to the Local Outlet Hub.
/// </summary>
public static class OutletMtlsChannelFactory
{
    public static GrpcChannel CreatePinnedChannel(
        Uri hubEndpoint,
        X509Certificate2 outletCaPublicCert,
        X509Certificate2 deviceClientCert)
    {
        if (hubEndpoint.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException("SECURITY_VIOLATION: Local Outlet Hub connections MUST use https/mTLS.");
        }

        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        };

        handler.SslOptions.ClientCertificates = new X509CertificateCollection { deviceClientCert };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, sslPolicyErrors) =>
        {
            if (certificate is null)
            {
                return false;
            }

            if (sslPolicyErrors == SslPolicyErrors.None)
            {
                return true;
            }

            using var serverCert = new X509Certificate2(certificate);
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(outletCaPublicCert);
            chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
            return chain.Build(serverCert);
        };

        return GrpcChannel.ForAddress(hubEndpoint, new GrpcChannelOptions
        {
            HttpHandler = handler,
            DisposeHttpClient = true
        });
    }
}
