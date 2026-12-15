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

using System.Security.Cryptography;
using Pinnacle.Security.Certificates;

namespace Pinnacle.OutletService;

public static class Program
{
    public static void Main(string[] args)
    {
        var tenantRaw = Environment.GetEnvironmentVariable("PINNACLE_OUTLET_TENANT_ID");
        var outletRaw = Environment.GetEnvironmentVariable("PINNACLE_OUTLET_ID");
        var tenantId = Guid.TryParse(tenantRaw, out var tid) ? tid : Guid.NewGuid();
        var outletId = Guid.TryParse(outletRaw, out var oid) ? oid : Guid.NewGuid();

        IKeyProtector protector = OperatingSystem.IsWindows()
            ? new DpapiKeyProtector()
            : new AesGcmKeyProtector(RandomNumberGenerator.GetBytes(32));

        using var ca = OutletCertificateAuthority.Create(tenantId, outletId, protector);
        using var serverCert = ca.IssueHubServerCertificate();
        var registry = new DeviceTrustRegistry();

        var portRaw = Environment.GetEnvironmentVariable("PINNACLE_HUB_PORT");
        var port = int.TryParse(portRaw, out var p) ? p : 5443;

        var app = OutletHubHostBuilder.Build(
            args,
            new OutletHubIdentity(tenantId, outletId),
            ca,
            registry,
            serverCert,
            listenPort: port,
            configureWindowsService: true);

        app.Run();
    }
}
