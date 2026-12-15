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

using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Pinnacle.Domain.Enums;

namespace Pinnacle.Security.Certificates;

public sealed record DeviceCertificateClaims(
    Guid TenantId,
    Guid OutletId,
    Guid DeviceId,
    StaffRole Role,
    string ThumbprintSha256);

public sealed record PairedDeviceRecord(
    Guid DeviceId,
    Guid TenantId,
    Guid OutletId,
    StaffRole Role,
    string DeviceLabel,
    string ThumbprintSha256,
    DateTimeOffset PairedAtUtc,
    bool IsRevoked,
    DateTimeOffset? RevokedAtUtc);

/// <summary>
/// Local Outlet Private CA issuing TPM/DPAPI-protected mTLS certificates bound to a single tenant & outlet.
/// </summary>
public sealed class OutletCertificateAuthority : IDisposable
{
    public const string ClaimsExtensionOid = "1.3.6.1.4.1.62900.1.1";

    private readonly IKeyProtector _keyProtector;
    private readonly byte[] _protectedCaPfx;
    private readonly string _ephemeralPfxPin;

    public Guid TenantId { get; }
    public Guid OutletId { get; }
    public X509Certificate2 CaPublicCertificate { get; }
    public string CaSha256Thumbprint => CaPublicCertificate.GetCertHashString(HashAlgorithmName.SHA256);

    private OutletCertificateAuthority(
        Guid tenantId,
        Guid outletId,
        IKeyProtector keyProtector,
        byte[] protectedCaPfx,
        string ephemeralPfxPin,
        X509Certificate2 caPublicCert)
    {
        TenantId = tenantId;
        OutletId = outletId;
        _keyProtector = keyProtector;
        _protectedCaPfx = protectedCaPfx;
        _ephemeralPfxPin = ephemeralPfxPin;
        CaPublicCertificate = caPublicCert;
    }

    public static OutletCertificateAuthority Create(Guid tenantId, Guid outletId, IKeyProtector keyProtector)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest(
            $"CN=PINNACLE Outlet CA ({outletId:D}), OU=Tenant-{tenantId:D}, O=PINNACLE",
            ecdsa,
            HashAlgorithmName.SHA256);

        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: true, pathLengthConstraint: 0, critical: true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, critical: true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, critical: false));

        var now = DateTimeOffset.UtcNow;
        using var caWithKey = req.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(10));
        var pin = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var pfxBytes = caWithKey.Export(X509ContentType.Pfx, pin);
        var protectedPfx = keyProtector.Protect(pfxBytes, $"outlet-ca:{tenantId:D}:{outletId:D}");
        Array.Clear(pfxBytes);

        var publicOnly = new X509Certificate2(caWithKey.Export(X509ContentType.Cert));
        return new OutletCertificateAuthority(tenantId, outletId, keyProtector, protectedPfx, pin, publicOnly);
    }

    public X509Certificate2 IssueHubServerCertificate()
    {
        using var caWithKey = UnprotectCa();
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest(
            $"CN=pinnacle-hub-{OutletId:N}.local, O=PINNACLE",
            ecdsa,
            HashAlgorithmName.SHA256);

        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));

        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        san.AddDnsName("localhost");
        san.AddDnsName($"pinnacle-hub-{OutletId:N}.local");
        req.CertificateExtensions.Add(san.Build());

        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        var now = DateTimeOffset.UtcNow;
        using var leaf = req.Create(caWithKey, now.AddMinutes(-5), now.AddYears(2), serial);
        using var leafWithKey = leaf.CopyWithPrivateKey(ecdsa);

        var exportPin = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var pfx = leafWithKey.Export(X509ContentType.Pfx, exportPin);
        try
        {
            return new X509Certificate2(pfx, exportPin, X509KeyStorageFlags.Exportable);
        }
        finally
        {
            Array.Clear(pfx);
        }
    }

    public X509Certificate2 IssueDeviceClientCertificate(Guid deviceId, StaffRole role, TimeSpan? validity = null)
    {
        using var caWithKey = UnprotectCa();
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest(
            $"CN=device:{deviceId:D}, OU=role:{role}, OU=outlet:{OutletId:D}, O=PINNACLE",
            ecdsa,
            HashAlgorithmName.SHA256);

        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.2") }, false));

        var claimPayload = Encoding.UTF8.GetBytes($"{TenantId:D}|{OutletId:D}|{deviceId:D}|{role}");
        req.CertificateExtensions.Add(new X509Extension(new Oid(ClaimsExtensionOid), claimPayload, critical: false));

        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        var now = DateTimeOffset.UtcNow;
        using var leaf = req.Create(caWithKey, now.AddMinutes(-5), now.Add(validity ?? TimeSpan.FromDays(365)), serial);
        using var leafWithKey = leaf.CopyWithPrivateKey(ecdsa);

        var exportPin = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var pfx = leafWithKey.Export(X509ContentType.Pfx, exportPin);
        try
        {
            return new X509Certificate2(pfx, exportPin, X509KeyStorageFlags.Exportable);
        }
        finally
        {
            Array.Clear(pfx);
        }
    }

    public bool TryValidateClientCertificate(X509Certificate2? clientCert, out DeviceCertificateClaims? claims, out string? errorCode)
    {
        claims = null;
        if (clientCert is null)
        {
            errorCode = "MISSING_CLIENT_CERTIFICATE";
            return false;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(CaPublicCertificate);
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;

        if (!chain.Build(clientCert))
        {
            errorCode = "UNTRUSTED_CLIENT_CERTIFICATE";
            return false;
        }

        var ext = clientCert.Extensions[ClaimsExtensionOid];
        if (ext is null)
        {
            errorCode = "MISSING_DEVICE_CLAIMS";
            return false;
        }

        var parts = Encoding.UTF8.GetString(ext.RawData).Split('|');
        if (parts.Length != 4 ||
            !Guid.TryParse(parts[0], out var certTenantId) ||
            !Guid.TryParse(parts[1], out var certOutletId) ||
            !Guid.TryParse(parts[2], out var certDeviceId) ||
            !Enum.TryParse<StaffRole>(parts[3], out var role))
        {
            errorCode = "MALFORMED_DEVICE_CLAIMS";
            return false;
        }

        if (certTenantId != TenantId || certOutletId != OutletId)
        {
            errorCode = "WRONG_OUTLET_CERTIFICATE";
            return false;
        }

        claims = new DeviceCertificateClaims(
            certTenantId,
            certOutletId,
            certDeviceId,
            role,
            clientCert.GetCertHashString(HashAlgorithmName.SHA256));
        errorCode = null;
        return true;
    }

    private X509Certificate2 UnprotectCa()
    {
        var pfx = _keyProtector.Unprotect(_protectedCaPfx, $"outlet-ca:{TenantId:D}:{OutletId:D}");
        try
        {
            return new X509Certificate2(pfx, _ephemeralPfxPin, X509KeyStorageFlags.Exportable);
        }
        finally
        {
            Array.Clear(pfx);
        }
    }

    public void Dispose()
    {
        CaPublicCertificate.Dispose();
    }
}

/// <summary>
/// Tracks active paired devices and instant CRL revocation state.
/// </summary>
public sealed class DeviceTrustRegistry
{
    private readonly ConcurrentDictionary<Guid, PairedDeviceRecord> _devices = new();
    private readonly ConcurrentDictionary<string, Guid> _thumbprintToDeviceId = new(StringComparer.OrdinalIgnoreCase);

    public int ActiveCountForRole(StaffRole role) =>
        _devices.Values.Count(d => d.Role == role && !d.IsRevoked);

    public void RegisterPairedDevice(PairedDeviceRecord record)
    {
        _devices[record.DeviceId] = record;
        _thumbprintToDeviceId[record.ThumbprintSha256] = record.DeviceId;
    }

    public bool IsCertificateActive(string thumbprintSha256)
    {
        return _thumbprintToDeviceId.TryGetValue(thumbprintSha256, out var deviceId) &&
               _devices.TryGetValue(deviceId, out var rec) &&
               !rec.IsRevoked;
    }

    public bool RevokeDevice(Guid deviceId)
    {
        if (!_devices.TryGetValue(deviceId, out var existing))
        {
            return false;
        }

        _devices[deviceId] = existing with { IsRevoked = true, RevokedAtUtc = DateTimeOffset.UtcNow };
        return true;
    }

    public IReadOnlyList<PairedDeviceRecord> ListDevices() => _devices.Values.ToArray();
}
