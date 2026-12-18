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
using System.Text.Json;
using Pinnacle.Security.Certificates;

namespace Pinnacle.OutletService;

public static class Program
{
    public static void Main(string[] args)
    {
        var dataDir = Environment.GetEnvironmentVariable("PINNACLE_HUB_DATA_DIR");
        if (string.IsNullOrWhiteSpace(dataDir))
        {
            dataDir = Environment.GetEnvironmentVariable("PINNACLE_MENU_DATA_DIR");
        }
        if (string.IsNullOrWhiteSpace(dataDir))
        {
            dataDir = Path.Combine(AppContext.BaseDirectory, "hub-data");
        }
        Directory.CreateDirectory(dataDir);

        var identityFile = Path.Combine(dataDir, "hub-identity.json");
        var tenantRaw = Environment.GetEnvironmentVariable("PINNACLE_OUTLET_TENANT_ID");
        var outletRaw = Environment.GetEnvironmentVariable("PINNACLE_OUTLET_ID");
        Guid tenantId;
        Guid outletId;

        if (Guid.TryParse(tenantRaw, out var envTid) && Guid.TryParse(outletRaw, out var envOid))
        {
            tenantId = envTid;
            outletId = envOid;
        }
        else if (File.Exists(identityFile))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(identityFile));
            tenantId = doc.RootElement.GetProperty("tenantId").GetGuid();
            outletId = doc.RootElement.GetProperty("outletId").GetGuid();
        }
        else
        {
            tenantId = Guid.NewGuid();
            outletId = Guid.NewGuid();
            var tmpId = $"{identityFile}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmpId, JsonSerializer.Serialize(new { tenantId, outletId }));
            File.Move(tmpId, identityFile, overwrite: true);
        }

        IKeyProtector protector = PersistentKeyProtectorFactory.CreateForStore(dataDir);
        var caStateFile = Path.Combine(dataDir, $"outlet-ca-{outletId:N}.enc.json");
        var trustStateFile = Path.Combine(dataDir, $"device-trust-{outletId:N}.enc.json");

        using var ca = OutletCertificateAuthority.LoadOrCreate(tenantId, outletId, protector, caStateFile);
        using var serverCert = ca.IssueHubServerCertificate();
        var registry = DeviceTrustRegistry.OpenPersistent(trustStateFile, protector);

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
