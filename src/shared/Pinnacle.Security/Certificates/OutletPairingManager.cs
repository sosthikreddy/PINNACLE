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
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Pinnacle.Domain.Enums;
using Pinnacle.Security.Licensing;

namespace Pinnacle.Security.Certificates;

public sealed record PairingTicket(
    string ShortCode,
    string QrPayload,
    Guid TenantId,
    Guid OutletId,
    StaffRole Role,
    DateTimeOffset ExpiresAtUtc);

public sealed record PairingCompletionResult(
    bool Succeeded,
    string? ErrorCode,
    Guid? DeviceId,
    X509Certificate2? ClientCertificate);

/// <summary>
/// Issues short-lived QR/short-code device pairing tickets and enforces per-role license seat limits.
/// </summary>
public sealed class OutletPairingManager
{
    private readonly OutletCertificateAuthority _ca;
    private readonly DeviceTrustRegistry _registry;
    private readonly OfflineLicenseEvaluator _licenseEvaluator;
    private readonly SignedEntitlementBundle _entitlement;
    private readonly ConcurrentDictionary<string, PairingTicket> _activeTickets = new(StringComparer.Ordinal);

    public OutletPairingManager(
        OutletCertificateAuthority ca,
        DeviceTrustRegistry registry,
        OfflineLicenseEvaluator licenseEvaluator,
        SignedEntitlementBundle entitlement)
    {
        _ca = ca;
        _registry = registry;
        _licenseEvaluator = licenseEvaluator;
        _entitlement = entitlement;
    }

    public PairingTicket CreatePairingTicket(StaffRole role, DateTimeOffset nowUtc, TimeSpan? ttl = null)
    {
        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(4));
        var expires = nowUtc.Add(ttl ?? TimeSpan.FromMinutes(5));
        var qr = $"pinnacle://pair?t={_ca.TenantId:D}&o={_ca.OutletId:D}&r={role}&c={code}&pin={_ca.CaSha256Thumbprint}";
        var ticket = new PairingTicket(code, qr, _ca.TenantId, _ca.OutletId, role, expires);
        _activeTickets[code] = ticket;
        return ticket;
    }

    public PairingCompletionResult CompletePairing(string shortCode, string deviceLabel, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(shortCode) || !_activeTickets.TryRemove(shortCode.Trim().ToUpperInvariant(), out var ticket))
        {
            return new PairingCompletionResult(false, "INVALID_OR_USED_PAIRING_CODE", null, null);
        }

        if (nowUtc > ticket.ExpiresAtUtc)
        {
            return new PairingCompletionResult(false, "PAIRING_CODE_EXPIRED", null, null);
        }

        var nextSeatCount = _registry.ActiveCountForRole(ticket.Role) + 1;
        if (!_licenseEvaluator.IsSeatCountWithinLimit(_entitlement, ticket.Role, nextSeatCount))
        {
            return new PairingCompletionResult(false, "SEAT_LIMIT_EXCEEDED", null, null);
        }

        var deviceId = Guid.NewGuid();
        var cert = _ca.IssueDeviceClientCertificate(deviceId, ticket.Role);
        var thumbprint = cert.GetCertHashString(HashAlgorithmName.SHA256);

        _registry.RegisterPairedDevice(new PairedDeviceRecord(
            deviceId,
            _ca.TenantId,
            _ca.OutletId,
            ticket.Role,
            string.IsNullOrWhiteSpace(deviceLabel) ? $"{ticket.Role}-Device" : deviceLabel.Trim(),
            thumbprint,
            nowUtc,
            IsRevoked: false,
            RevokedAtUtc: null,
            ExpiresAtUtc: new DateTimeOffset(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero)));

        return new PairingCompletionResult(true, null, deviceId, cert);
    }

    public PairingCompletionResult RenewPairedDevice(DeviceCertificateClaims currentClaims, TimeSpan? validity = null)
    {
        if (currentClaims.TenantId != _ca.TenantId || currentClaims.OutletId != _ca.OutletId)
        {
            return new PairingCompletionResult(false, "OUTLET_IDENTITY_MISMATCH", null, null);
        }

        if (!_registry.IsCertificateActive(currentClaims.ThumbprintSha256))
        {
            return new PairingCompletionResult(false, "DEVICE_REVOKED_OR_INACTIVE", null, null);
        }

        var renewed = _ca.IssueDeviceClientCertificate(currentClaims.DeviceId, currentClaims.Role, validity);
        var newThumb = renewed.GetCertHashString(HashAlgorithmName.SHA256);
        var newExp = new DateTimeOffset(renewed.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        if (!_registry.TryRenewDeviceCertificate(currentClaims.DeviceId, newThumb, newExp))
        {
            renewed.Dispose();
            return new PairingCompletionResult(false, "DEVICE_REVOKED_OR_UNKNOWN", null, null);
        }

        return new PairingCompletionResult(true, null, currentClaims.DeviceId, renewed);
    }
}
