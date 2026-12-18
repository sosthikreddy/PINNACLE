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
using System.Text.Json;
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
    DateTimeOffset? RevokedAtUtc,
    DateTimeOffset? ExpiresAtUtc = null);

internal sealed record PersistedOutletCaState(
    int Version,
    Guid TenantId,
    Guid OutletId,
    string ProtectedCaPfxBase64,
    string ProtectedPfxPinBase64,
    string PublicCertDerBase64,
    IReadOnlyList<string>? PreviousPublicCertsDerBase64,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? RotatedAtUtc = null);

/// <summary>
/// Local Outlet Private CA issuing TPM/DPAPI-protected mTLS certificates bound to a single tenant & outlet.
/// </summary>
public sealed class OutletCertificateAuthority : IDisposable
{
    public const string ClaimsExtensionOid = "1.3.6.1.4.1.62900.1.1";

    private IKeyProtector _keyProtector;
    private byte[] _protectedCaPfx;
    private string _ephemeralPfxPin;
    private readonly List<X509Certificate2> _previousCaPublicCerts = [];

    public Guid TenantId { get; }
    public Guid OutletId { get; }
    public X509Certificate2 CaPublicCertificate { get; private set; }
    public IReadOnlyList<X509Certificate2> PreviousCaPublicCertificates => _previousCaPublicCerts;
    public string CaSha256Thumbprint => CaPublicCertificate.GetCertHashString(HashAlgorithmName.SHA256);

    private OutletCertificateAuthority(
        Guid tenantId,
        Guid outletId,
        IKeyProtector keyProtector,
        byte[] protectedCaPfx,
        string ephemeralPfxPin,
        X509Certificate2 caPublicCert,
        IEnumerable<X509Certificate2>? previousCaCerts = null)
    {
        TenantId = tenantId;
        OutletId = outletId;
        _keyProtector = keyProtector;
        _protectedCaPfx = protectedCaPfx;
        _ephemeralPfxPin = ephemeralPfxPin;
        CaPublicCertificate = caPublicCert;
        if (previousCaCerts is not null)
        {
            _previousCaPublicCerts.AddRange(previousCaCerts);
        }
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

    public static OutletCertificateAuthority LoadOrCreate(
        Guid tenantId,
        Guid outletId,
        IKeyProtector keyProtector,
        string stateFilePath)
    {
        if (string.IsNullOrWhiteSpace(stateFilePath))
        {
            throw new ArgumentException("CA persistence file path is required.", nameof(stateFilePath));
        }

        if (File.Exists(stateFilePath))
        {
            return Load(tenantId, outletId, keyProtector, stateFilePath);
        }

        var created = Create(tenantId, outletId, keyProtector);
        created.SaveToFile(stateFilePath);
        return created;
    }

    public static OutletCertificateAuthority Load(
        Guid tenantId,
        Guid outletId,
        IKeyProtector keyProtector,
        string stateFilePath)
    {
        var json = File.ReadAllText(stateFilePath, Encoding.UTF8);
        var env = JsonSerializer.Deserialize<PersistedOutletCaState>(json)
            ?? throw new CryptographicException("Invalid persisted CA envelope.");
        if (env.TenantId != tenantId || env.OutletId != outletId)
        {
            throw new CryptographicException($"CA identity mismatch: expected {tenantId:D}/{outletId:D}, found {env.TenantId:D}/{env.OutletId:D}.");
        }

        var protectedPfx = Convert.FromBase64String(env.ProtectedCaPfxBase64);
        var protectedPin = Convert.FromBase64String(env.ProtectedPfxPinBase64);
        var pinBytes = keyProtector.Unprotect(protectedPin, $"outlet-ca-pin:{tenantId:D}:{outletId:D}");
        string pin;
        try
        {
            pin = Encoding.UTF8.GetString(pinBytes);
        }
        finally
        {
            Array.Clear(pinBytes);
        }

        var pubCert = new X509Certificate2(Convert.FromBase64String(env.PublicCertDerBase64));
        var prevCerts = (env.PreviousPublicCertsDerBase64 ?? [])
            .Select(b => new X509Certificate2(Convert.FromBase64String(b)))
            .ToList();

        var authority = new OutletCertificateAuthority(tenantId, outletId, keyProtector, protectedPfx, pin, pubCert, prevCerts);
        // Verify CA private key unseals cleanly at startup
        using var verifyCa = authority.UnprotectCa();
        return authority;
    }

    public void SaveToFile(string stateFilePath)
    {
        var dir = Path.GetDirectoryName(stateFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var protectedPin = _keyProtector.Protect(
            Encoding.UTF8.GetBytes(_ephemeralPfxPin),
            $"outlet-ca-pin:{TenantId:D}:{OutletId:D}");
        var env = new PersistedOutletCaState(
            Version: 1,
            TenantId: TenantId,
            OutletId: OutletId,
            ProtectedCaPfxBase64: Convert.ToBase64String(_protectedCaPfx),
            ProtectedPfxPinBase64: Convert.ToBase64String(protectedPin),
            PublicCertDerBase64: Convert.ToBase64String(CaPublicCertificate.Export(X509ContentType.Cert)),
            PreviousPublicCertsDerBase64: _previousCaPublicCerts.Select(c => Convert.ToBase64String(c.Export(X509ContentType.Cert))).ToList(),
            CreatedAtUtc: new DateTimeOffset(CaPublicCertificate.NotBefore.ToUniversalTime(), TimeSpan.Zero),
            ExpiresAtUtc: new DateTimeOffset(CaPublicCertificate.NotAfter.ToUniversalTime(), TimeSpan.Zero),
            RotatedAtUtc: _previousCaPublicCerts.Count > 0 ? DateTimeOffset.UtcNow : null);

        var json = JsonSerializer.Serialize(env, new JsonSerializerOptions { WriteIndented = false });
        var tmp = $"{stateFilePath}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmp, json, Encoding.UTF8);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        File.Move(tmp, stateFilePath, overwrite: true);
    }

    public byte[] ExportEncryptedBackup(string backupPassword)
    {
        if (string.IsNullOrWhiteSpace(backupPassword) || backupPassword.Length < 12)
        {
            throw new ArgumentException("Backup encryption password must be at least 12 characters.", nameof(backupPassword));
        }

        using var caWithKey = UnprotectCa();
        var innerPin = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var innerPfx = caWithKey.Export(X509ContentType.Pfx, innerPin);
        var backupPayload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            tenantId = TenantId,
            outletId = OutletId,
            pfxBase64 = Convert.ToBase64String(innerPfx),
            pin = innerPin,
            previousPublicCerts = _previousCaPublicCerts.Select(c => Convert.ToBase64String(c.Export(X509ContentType.Cert))).ToList()
        });
        Array.Clear(innerPfx);

        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Rfc2898DeriveBytes.Pbkdf2(backupPassword, salt, 210_000, HashAlgorithmName.SHA256, 32);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[backupPayload.Length];
        var tag = new byte[16];
        var aad = Encoding.UTF8.GetBytes($"pinnacle-ca-backup:{TenantId:D}:{OutletId:D}");
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, backupPayload, cipher, tag, aad);
        Array.Clear(backupPayload);
        Array.Clear(key);

        var packet = new byte[4 + 16 + 12 + 16 + cipher.Length];
        Encoding.ASCII.GetBytes("PCA1", packet.AsSpan(0, 4));
        Buffer.BlockCopy(salt, 0, packet, 4, 16);
        Buffer.BlockCopy(nonce, 0, packet, 20, 12);
        Buffer.BlockCopy(tag, 0, packet, 32, 16);
        Buffer.BlockCopy(cipher, 0, packet, 48, cipher.Length);
        return packet;
    }

    public static OutletCertificateAuthority RestoreFromEncryptedBackup(
        Guid tenantId,
        Guid outletId,
        byte[] backupBlob,
        string backupPassword,
        IKeyProtector targetProtector,
        string? saveStateFilePath = null)
    {
        if (backupBlob is null || backupBlob.Length < 49 || Encoding.ASCII.GetString(backupBlob, 0, 4) != "PCA1")
        {
            throw new CryptographicException("Invalid CA backup header.");
        }

        var salt = backupBlob.AsSpan(4, 16);
        var nonce = backupBlob.AsSpan(20, 12);
        var tag = backupBlob.AsSpan(32, 16);
        var cipher = backupBlob.AsSpan(48);
        var key = Rfc2898DeriveBytes.Pbkdf2(backupPassword, salt, 210_000, HashAlgorithmName.SHA256, 32);
        var plain = new byte[cipher.Length];
        var aad = Encoding.UTF8.GetBytes($"pinnacle-ca-backup:{tenantId:D}:{outletId:D}");
        using (var aes = new AesGcm(key, 16))
        {
            aes.Decrypt(nonce, cipher, tag, plain, aad);
        }
        Array.Clear(key);

        try
        {
            using var doc = JsonDocument.Parse(plain);
            var root = doc.RootElement;
            if (root.GetProperty("tenantId").GetGuid() != tenantId || root.GetProperty("outletId").GetGuid() != outletId)
            {
                throw new CryptographicException("CA backup does not match target outlet identity.");
            }

            var rawPfx = Convert.FromBase64String(root.GetProperty("pfxBase64").GetString()!);
            var rawPin = root.GetProperty("pin").GetString()!;
            using var cert = new X509Certificate2(rawPfx, rawPin, X509KeyStorageFlags.Exportable);
            var protectedPfx = targetProtector.Protect(rawPfx, $"outlet-ca:{tenantId:D}:{outletId:D}");
            Array.Clear(rawPfx);

            var pubCert = new X509Certificate2(cert.Export(X509ContentType.Cert));
            var prev = new List<X509Certificate2>();
            if (root.TryGetProperty("previousPublicCerts", out var prevArr) && prevArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in prevArr.EnumerateArray())
                {
                    prev.Add(new X509Certificate2(Convert.FromBase64String(item.GetString()!)));
                }
            }

            var restored = new OutletCertificateAuthority(tenantId, outletId, targetProtector, protectedPfx, rawPin, pubCert, prev);
            if (!string.IsNullOrWhiteSpace(saveStateFilePath))
            {
                restored.SaveToFile(saveStateFilePath);
            }
            return restored;
        }
        finally
        {
            Array.Clear(plain);
        }
    }

    public void ReWrapWithNewProtector(IKeyProtector newProtector, string? saveStateFilePath = null)
    {
        using var caWithKey = UnprotectCa();
        var newPin = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var pfxBytes = caWithKey.Export(X509ContentType.Pfx, newPin);
        var newProtected = newProtector.Protect(pfxBytes, $"outlet-ca:{TenantId:D}:{OutletId:D}");
        Array.Clear(pfxBytes);

        _keyProtector = newProtector;
        _protectedCaPfx = newProtected;
        _ephemeralPfxPin = newPin;

        if (!string.IsNullOrWhiteSpace(saveStateFilePath))
        {
            SaveToFile(saveStateFilePath);
        }
    }

    public void RotateCaAuthority(bool keepPreviousCaTrusted = true, string? saveStateFilePath = null)
    {
        if (keepPreviousCaTrusted)
        {
            _previousCaPublicCerts.Add(new X509Certificate2(CaPublicCertificate.Export(X509ContentType.Cert)));
        }
        else
        {
            foreach (var c in _previousCaPublicCerts) c.Dispose();
            _previousCaPublicCerts.Clear();
        }

        using var fresh = Create(TenantId, OutletId, _keyProtector);
        using var freshKey = fresh.UnprotectCa();
        var newPin = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var pfxBytes = freshKey.Export(X509ContentType.Pfx, newPin);
        _protectedCaPfx = _keyProtector.Protect(pfxBytes, $"outlet-ca:{TenantId:D}:{OutletId:D}");
        Array.Clear(pfxBytes);
        _ephemeralPfxPin = newPin;

        var oldPub = CaPublicCertificate;
        CaPublicCertificate = new X509Certificate2(fresh.CaPublicCertificate.Export(X509ContentType.Cert));
        oldPub.Dispose();

        if (!string.IsNullOrWhiteSpace(saveStateFilePath))
        {
            SaveToFile(saveStateFilePath);
        }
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

    public X509Certificate2 IssueDeviceClientCertificate(Guid deviceId, StaffRole role, TimeSpan? validity = null, DateTimeOffset? issuedAtUtc = null)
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
        var caNotBefore = new DateTimeOffset(caWithKey.NotBefore.ToUniversalTime(), TimeSpan.Zero);
        var caNotAfter = new DateTimeOffset(caWithKey.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        var anchor = issuedAtUtc ?? DateTimeOffset.UtcNow;
        var notBefore = anchor.AddMinutes(-5);
        if (notBefore < caNotBefore)
        {
            notBefore = caNotBefore;
        }
        var notAfter = anchor.Add(validity ?? TimeSpan.FromDays(365));
        if (notAfter > caNotAfter)
        {
            notAfter = caNotAfter;
        }
        if (notAfter <= notBefore)
        {
            notAfter = notBefore.AddSeconds(1);
        }

        using var leaf = req.Create(caWithKey, notBefore, notAfter, serial);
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

    public bool TryValidateClientCertificate(
        X509Certificate2? clientCert,
        out DeviceCertificateClaims? claims,
        out string? errorCode,
        DateTimeOffset? utcNow = null)
    {
        claims = null;
        if (clientCert is null)
        {
            errorCode = "MISSING_CLIENT_CERTIFICATE";
            return false;
        }

        var checkTime = utcNow ?? DateTimeOffset.UtcNow;
        if (clientCert.NotAfter.ToUniversalTime() < checkTime.UtcDateTime)
        {
            errorCode = "EXPIRED_CLIENT_CERTIFICATE";
            return false;
        }
        if (clientCert.NotBefore.ToUniversalTime() > checkTime.AddMinutes(5).UtcDateTime)
        {
            errorCode = "NOT_YET_VALID_CLIENT_CERTIFICATE";
            return false;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.VerificationTime = checkTime.UtcDateTime;
        chain.ChainPolicy.CustomTrustStore.Add(CaPublicCertificate);
        foreach (var prevCa in _previousCaPublicCerts)
        {
            chain.ChainPolicy.CustomTrustStore.Add(prevCa);
        }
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
        foreach (var prev in _previousCaPublicCerts)
        {
            prev.Dispose();
        }
    }
}

/// <summary>
/// Tracks active paired devices and instant CRL revocation state, supporting durable encrypted file persistence across restarts.
/// </summary>
public sealed class DeviceTrustRegistry
{
    private sealed record PersistedTrustStore(
        int Version,
        List<PairedDeviceRecord> Devices,
        List<string> RevokedThumbprints);

    private readonly ConcurrentDictionary<Guid, PairedDeviceRecord> _devices = new();
    private readonly ConcurrentDictionary<string, Guid> _thumbprintToDeviceId = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _revokedThumbprints = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _persistLock = new();
    private readonly string? _stateFilePath;
    private readonly IKeyProtector? _protector;

    public DeviceTrustRegistry()
    {
    }

    private DeviceTrustRegistry(string stateFilePath, IKeyProtector? protector)
    {
        _stateFilePath = stateFilePath;
        _protector = protector;
    }

    public static DeviceTrustRegistry OpenPersistent(string stateFilePath, IKeyProtector? protector = null)
    {
        if (string.IsNullOrWhiteSpace(stateFilePath))
        {
            throw new ArgumentException("Device trust persistence path is required.", nameof(stateFilePath));
        }

        var registry = new DeviceTrustRegistry(stateFilePath, protector);
        registry.LoadFromDiskIfExists();
        return registry;
    }

    public int ActiveCountForRole(StaffRole role) =>
        _devices.Values.Count(d => d.Role == role && !d.IsRevoked);

    public void RegisterPairedDevice(PairedDeviceRecord record)
    {
        lock (_persistLock)
        {
            _devices[record.DeviceId] = record;
            _thumbprintToDeviceId[record.ThumbprintSha256] = record.DeviceId;
            if (record.IsRevoked)
            {
                _revokedThumbprints[record.ThumbprintSha256] = 1;
            }
            PersistLocked();
        }
    }

    public bool TryRenewDeviceCertificate(Guid deviceId, string newThumbprintSha256, DateTimeOffset newExpiresAtUtc)
    {
        lock (_persistLock)
        {
            if (!_devices.TryGetValue(deviceId, out var existing) || existing.IsRevoked)
            {
                return false;
            }

            _revokedThumbprints[existing.ThumbprintSha256] = 1;
            var updated = existing with
            {
                ThumbprintSha256 = newThumbprintSha256,
                ExpiresAtUtc = newExpiresAtUtc
            };
            _devices[deviceId] = updated;
            _thumbprintToDeviceId[newThumbprintSha256] = deviceId;
            PersistLocked();
            return true;
        }
    }

    public bool IsCertificateActive(string thumbprintSha256, DateTimeOffset? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(thumbprintSha256) || _revokedThumbprints.ContainsKey(thumbprintSha256))
        {
            return false;
        }

        if (!_thumbprintToDeviceId.TryGetValue(thumbprintSha256, out var deviceId) ||
            !_devices.TryGetValue(deviceId, out var rec) ||
            rec.IsRevoked ||
            !string.Equals(rec.ThumbprintSha256, thumbprintSha256, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (rec.ExpiresAtUtc.HasValue && rec.ExpiresAtUtc.Value < (utcNow ?? DateTimeOffset.UtcNow))
        {
            return false;
        }

        return true;
    }

    public bool RevokeDevice(Guid deviceId)
    {
        lock (_persistLock)
        {
            if (!_devices.TryGetValue(deviceId, out var existing))
            {
                return false;
            }

            _revokedThumbprints[existing.ThumbprintSha256] = 1;
            _devices[deviceId] = existing with { IsRevoked = true, RevokedAtUtc = DateTimeOffset.UtcNow };
            PersistLocked();
            return true;
        }
    }

    public IReadOnlyList<PairedDeviceRecord> ListDevices() => _devices.Values.ToArray();

    private void LoadFromDiskIfExists()
    {
        if (string.IsNullOrWhiteSpace(_stateFilePath) || !File.Exists(_stateFilePath))
        {
            return;
        }

        var raw = File.ReadAllBytes(_stateFilePath);
        byte[] jsonBytes = _protector is not null
            ? _protector.Unprotect(raw, "outlet-device-trust-v1")
            : raw;

        var parsed = JsonSerializer.Deserialize<PersistedTrustStore>(jsonBytes)
            ?? throw new CryptographicException("Corrupt persisted device trust registry.");
        foreach (var rec in parsed.Devices)
        {
            _devices[rec.DeviceId] = rec;
            _thumbprintToDeviceId[rec.ThumbprintSha256] = rec.DeviceId;
            if (rec.IsRevoked)
            {
                _revokedThumbprints[rec.ThumbprintSha256] = 1;
            }
        }
        foreach (var rev in parsed.RevokedThumbprints)
        {
            _revokedThumbprints[rev] = 1;
        }
    }

    private void PersistLocked()
    {
        if (string.IsNullOrWhiteSpace(_stateFilePath))
        {
            return;
        }

        var dir = Path.GetDirectoryName(_stateFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var snapshot = new PersistedTrustStore(1, _devices.Values.ToList(), _revokedThumbprints.Keys.ToList());
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(snapshot);
        var toWrite = _protector is not null
            ? _protector.Protect(jsonBytes, "outlet-device-trust-v1")
            : jsonBytes;

        var tmp = $"{_stateFilePath}.{Guid.NewGuid():N}.tmp";
        File.WriteAllBytes(tmp, toWrite);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        File.Move(tmp, _stateFilePath, overwrite: true);
    }
}
