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

using Pinnacle.Domain.Enums;

namespace Pinnacle.Security.Licensing;

/// <summary>
/// Evaluates offline Ed25519 entitlement bundles with non-disruptive grace expiry enforcement.
/// Expired grace blocks NEW shift opens only, never open table settlement, staff clock-outs, or exports.
/// </summary>
public sealed class OfflineLicenseEvaluator
{
    private readonly byte[] _authorityPublicKey32;
    private readonly MonotonicClockGuard _clockGuard;

    public OfflineLicenseEvaluator(byte[] authorityPublicKey32, MonotonicClockGuard clockGuard)
    {
        if (authorityPublicKey32 is null || authorityPublicKey32.Length != 32)
        {
            throw new ArgumentException("Ed25519 authority public key must be 32 bytes.", nameof(authorityPublicKey32));
        }

        _authorityPublicKey32 = authorityPublicKey32.ToArray();
        _clockGuard = clockGuard ?? throw new ArgumentNullException(nameof(clockGuard));
    }

    public LicenseEvaluationResult Evaluate(
        SignedEntitlementBundle bundle,
        Guid boundTenantId,
        Guid boundOutletId,
        DateTimeOffset nowUtc,
        LicenseOperation operation,
        string? requiredModule = null,
        bool isRevokedByAdmin = false,
        string? revocationReason = null)
    {
        if (isRevokedByAdmin)
        {
            var reasonText = string.IsNullOrWhiteSpace(revocationReason)
                ? "License access has been revoked by the PINNACLE Administrator."
                : $"License revoked by PINNACLE Admin: {revocationReason}";
            // Admin revocation locks operational POS/Shift/Feature access immediately while still permitting emergency local CSV export
            var allowSafe = operation == LicenseOperation.LocalDataExport;
            return new LicenseEvaluationResult(
                LicenseState.Revoked,
                allowSafe,
                allowSafe ? null : "LICENSE_REVOKED_BY_ADMIN",
                null,
                reasonText);
        }

        if (!Ed25519LicenseAuthority.VerifySignature(bundle, _authorityPublicKey32))
        {
            return BlockOrAllowSafely(operation, "SIGNATURE_INVALID", "Ed25519 license signature verification failed.");
        }

        var p = bundle.Payload;
        if (p.TenantId != boundTenantId || p.OutletId != boundOutletId)
        {
            return BlockOrAllowSafely(operation, "OUTLET_MISMATCH", "Entitlement bundle is bound to a different tenant or outlet.");
        }

        if (p.ValidUntilUtc < p.IssuedAtUtc || p.GraceUntilUtc < p.ValidUntilUtc)
        {
            return BlockOrAllowSafely(operation, "INVALID_TIMELINE", "Entitlement validity window is malformed.");
        }

        var clockCheck = _clockGuard.RecordAndVerify(nowUtc);
        if (!clockCheck.IsValid)
        {
            return BlockOrAllowSafely(operation, clockCheck.ViolationCode!, "System clock rollback or watermark tampering detected.");
        }

        if (nowUtc < p.IssuedAtUtc)
        {
            return BlockOrAllowSafely(operation, "LICENSE_NOT_YET_VALID", "Current time precedes bundle issued_at_utc.");
        }

        if (nowUtc > p.GraceUntilUtc)
        {
            return BlockOrAllowSafely(
                operation,
                "LICENSE_GRACE_EXPIRED",
                "License grace window expired. New shift opens are blocked; active table settlements, staff clock-outs, and local exports remain permitted.");
        }

        if (operation == LicenseOperation.ModuleFeature &&
            (string.IsNullOrWhiteSpace(requiredModule) || !p.EnabledModules.Contains(requiredModule, StringComparer.Ordinal)))
        {
            var currentState = nowUtc <= p.ValidUntilUtc ? LicenseState.Active : LicenseState.GracePeriod;
            return new LicenseEvaluationResult(currentState, false, "MODULE_NOT_ENTITLED", null, $"Module '{requiredModule}' is not included in the signed entitlement bundle.");
        }

        if (nowUtc > p.ValidUntilUtc)
        {
            return new LicenseEvaluationResult(
                LicenseState.GracePeriod,
                true,
                null,
                "LICENSE_IN_GRACE_PERIOD",
                "License subscription is in offline grace window; renew entitlement bundle before grace expiry.");
        }

        return new LicenseEvaluationResult(LicenseState.Active, true, null, null, "Entitlement active.");
    }

    public bool IsSeatCountWithinLimit(SignedEntitlementBundle bundle, StaffRole role, int activeDeviceCount)
    {
        return bundle.Payload.RoleDeviceLimits.TryGetValue(role, out var maxSeats) && activeDeviceCount <= maxSeats;
    }

    private static LicenseEvaluationResult BlockOrAllowSafely(LicenseOperation operation, string code, string message)
    {
        // Rule 0.3: Expired/tampered grace blocks NEW shift opens and new feature launches only;
        // never disrupt open table settlements, active staff clock-outs, or local data exports.
        var nonDisruptiveAllowed = operation is
            LicenseOperation.SettleOpenTable or
            LicenseOperation.StaffClockOut or
            LicenseOperation.LocalDataExport;

        return new LicenseEvaluationResult(
            LicenseState.ExpiredOrTampered,
            nonDisruptiveAllowed,
            nonDisruptiveAllowed ? null : code,
            nonDisruptiveAllowed ? code : null,
            message);
    }
}
