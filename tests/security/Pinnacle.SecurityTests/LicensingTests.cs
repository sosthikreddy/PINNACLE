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
using Pinnacle.Domain.Enums;
using Pinnacle.Security.Licensing;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class LicensingTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OutletA = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OutletB = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static (Ed25519KeyPair Keys, SignedEntitlementBundle Bundle, byte[] HmacKey) CreateFixture(DateTimeOffset baseUtc)
    {
        var keys = Ed25519LicenseAuthority.GenerateKeyPair();
        var payload = new EntitlementPayload(
            BundleId: Guid.NewGuid(),
            TenantId: TenantA,
            OutletId: OutletA,
            JurisdictionPackId: "IN-GST-DPDP",
            EnabledModules: new[] { PlatformModuleFlags.PosCore, PlatformModuleFlags.Kds, PlatformModuleFlags.Khata },
            RoleDeviceLimits: new Dictionary<StaffRole, int>
            {
                [StaffRole.Owner] = 2,
                [StaffRole.Manager] = 2,
                [StaffRole.Cashier] = 3,
                [StaffRole.Captain] = 6,
                [StaffRole.KitchenStaff] = 4,
                [StaffRole.Employee] = 25
            },
            IssuedAtUtc: baseUtc,
            ValidUntilUtc: baseUtc.AddDays(30),
            GraceUntilUtc: baseUtc.AddDays(37),
            KeyId: "ed25519-k1");

        var bundle = Ed25519LicenseAuthority.SignBundle(payload, keys.PrivateKey32);
        var hmacKey = RandomNumberGenerator.GetBytes(32);
        return (keys, bundle, hmacKey);
    }

    [Fact]
    public void Offline_Activation_Succeeds_And_Enforces_Module_And_Seat_Limits()
    {
        var baseUtc = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        var (keys, bundle, hmacKey) = CreateFixture(baseUtc);
        var evaluator = new OfflineLicenseEvaluator(keys.PublicKey32, new MonotonicClockGuard(new InMemoryMonotonicClockStore(), hmacKey));

        var shiftOpen = evaluator.Evaluate(bundle, TenantA, OutletA, baseUtc.AddDays(1), LicenseOperation.NewShiftOpen);
        Assert.Equal(LicenseState.Active, shiftOpen.State);
        Assert.True(shiftOpen.IsOperationAllowed);

        var allowedMod = evaluator.Evaluate(bundle, TenantA, OutletA, baseUtc.AddDays(1), LicenseOperation.ModuleFeature, PlatformModuleFlags.Khata);
        Assert.True(allowedMod.IsOperationAllowed);

        var blockedMod = evaluator.Evaluate(bundle, TenantA, OutletA, baseUtc.AddDays(1), LicenseOperation.ModuleFeature, PlatformModuleFlags.AggregatorGateway);
        Assert.False(blockedMod.IsOperationAllowed);
        Assert.Equal("MODULE_NOT_ENTITLED", blockedMod.DenialCode);

        Assert.True(evaluator.IsSeatCountWithinLimit(bundle, StaffRole.Cashier, 3));
        Assert.False(evaluator.IsSeatCountWithinLimit(bundle, StaffRole.Cashier, 4));
    }

    [Fact]
    public void One_Byte_Tamper_In_Payload_Or_Signature_Or_Wrong_Outlet_Is_Rejected()
    {
        var baseUtc = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        var (keys, bundle, hmacKey) = CreateFixture(baseUtc);
        var evaluator = new OfflineLicenseEvaluator(keys.PublicKey32, new MonotonicClockGuard(new InMemoryMonotonicClockStore(), hmacKey));

        // 1-byte tamper in signature
        var sigBytes = Convert.FromBase64String(bundle.SignatureBase64);
        sigBytes[0] ^= 0x01;
        var tamperedSig = bundle with { SignatureBase64 = Convert.ToBase64String(sigBytes) };
        var sigRes = evaluator.Evaluate(tamperedSig, TenantA, OutletA, baseUtc.AddHours(1), LicenseOperation.NewShiftOpen);
        Assert.False(sigRes.IsOperationAllowed);
        Assert.Equal("SIGNATURE_INVALID", sigRes.DenialCode);

        // 1-day extension tamper in payload
        var tamperedPayload = bundle with { Payload = bundle.Payload with { ValidUntilUtc = bundle.Payload.ValidUntilUtc.AddDays(1) } };
        var payloadRes = evaluator.Evaluate(tamperedPayload, TenantA, OutletA, baseUtc.AddHours(1), LicenseOperation.NewShiftOpen);
        Assert.False(payloadRes.IsOperationAllowed);
        Assert.Equal("SIGNATURE_INVALID", payloadRes.DenialCode);

        // Wrong outlet binding
        var wrongOutlet = evaluator.Evaluate(bundle, TenantA, OutletB, baseUtc.AddHours(1), LicenseOperation.NewShiftOpen);
        Assert.False(wrongOutlet.IsOperationAllowed);
        Assert.Equal("OUTLET_MISMATCH", wrongOutlet.DenialCode);
    }

    [Fact]
    public void Clock_Rollback_And_Watermark_Tamper_Are_Detected()
    {
        var baseUtc = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        var (keys, bundle, hmacKey) = CreateFixture(baseUtc);
        var store = new InMemoryMonotonicClockStore();
        var evaluator = new OfflineLicenseEvaluator(keys.PublicKey32, new MonotonicClockGuard(store, hmacKey));

        Assert.True(evaluator.Evaluate(bundle, TenantA, OutletA, baseUtc.AddDays(10), LicenseOperation.NewShiftOpen).IsOperationAllowed);

        // Roll OS clock backward to Day 2 -> must detect rollback and block NewShiftOpen permanently
        var rollbackRes = evaluator.Evaluate(bundle, TenantA, OutletA, baseUtc.AddDays(2), LicenseOperation.NewShiftOpen);
        Assert.False(rollbackRes.IsOperationAllowed);
        Assert.Equal("CLOCK_ROLLBACK_DETECTED", rollbackRes.DenialCode);

        // Even setting clock forward again remains latched
        var afterLatch = evaluator.Evaluate(bundle, TenantA, OutletA, baseUtc.AddDays(11), LicenseOperation.NewShiftOpen);
        Assert.False(afterLatch.IsOperationAllowed);
        Assert.Equal("CLOCK_ROLLBACK_DETECTED", afterLatch.DenialCode);

        // Tampering with persisted watermark record on disk/store fails HMAC check
        var store2 = new InMemoryMonotonicClockStore();
        var guard2 = new MonotonicClockGuard(store2, hmacKey);
        var eval2 = new OfflineLicenseEvaluator(keys.PublicKey32, guard2);
        Assert.True(eval2.Evaluate(bundle, TenantA, OutletA, baseUtc.AddDays(5), LicenseOperation.NewShiftOpen).IsOperationAllowed);
        store2.WriteAuthenticatedRecord(store2.ReadAuthenticatedRecord()!.Replace("|False|", "|True|"));
        var tamperedStoreRes = eval2.Evaluate(bundle, TenantA, OutletA, baseUtc.AddDays(6), LicenseOperation.NewShiftOpen);
        Assert.False(tamperedStoreRes.IsOperationAllowed);
        Assert.Equal("CLOCK_WATERMARK_TAMPERED", tamperedStoreRes.DenialCode);
    }

    [Fact]
    public void Grace_And_Expired_Grace_Behavior_Is_Non_Disruptive()
    {
        var baseUtc = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        var (keys, bundle, hmacKey) = CreateFixture(baseUtc);
        var evaluator = new OfflineLicenseEvaluator(keys.PublicKey32, new MonotonicClockGuard(new InMemoryMonotonicClockStore(), hmacKey));

        // Inside 7-day grace window (day 33): permitted with grace warning
        var inGrace = evaluator.Evaluate(bundle, TenantA, OutletA, baseUtc.AddDays(33), LicenseOperation.NewShiftOpen);
        Assert.Equal(LicenseState.GracePeriod, inGrace.State);
        Assert.True(inGrace.IsOperationAllowed);
        Assert.Equal("LICENSE_IN_GRACE_PERIOD", inGrace.WarningCode);

        // Past grace expiry (day 38): NewShiftOpen blocked, but SettleOpenTable, StaffClockOut, and LocalDataExport stay ALLOWED
        var afterGraceShift = evaluator.Evaluate(bundle, TenantA, OutletA, baseUtc.AddDays(38), LicenseOperation.NewShiftOpen);
        Assert.Equal(LicenseState.ExpiredOrTampered, afterGraceShift.State);
        Assert.False(afterGraceShift.IsOperationAllowed);
        Assert.Equal("LICENSE_GRACE_EXPIRED", afterGraceShift.DenialCode);

        var settleTable = evaluator.Evaluate(bundle, TenantA, OutletA, baseUtc.AddDays(38), LicenseOperation.SettleOpenTable);
        Assert.True(settleTable.IsOperationAllowed);

        var clockOut = evaluator.Evaluate(bundle, TenantA, OutletA, baseUtc.AddDays(38), LicenseOperation.StaffClockOut);
        Assert.True(clockOut.IsOperationAllowed);

        var exportData = evaluator.Evaluate(bundle, TenantA, OutletA, baseUtc.AddDays(38), LicenseOperation.LocalDataExport);
        Assert.True(exportData.IsOperationAllowed);
    }

    [Fact]
    public void Admin_Revocation_Locks_Operations_And_PosProfile_Tamper_Fails()
    {
        var baseUtc = new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
        var (keys, bundle, hmacKey) = CreateFixture(baseUtc);
        var evaluator = new OfflineLicenseEvaluator(keys.PublicKey32, new MonotonicClockGuard(new InMemoryMonotonicClockStore(), hmacKey));

        // 1. Revoked license immediately denies operational features & shift opens while allowing CSV backup export
        var revokedShift = evaluator.Evaluate(bundle, TenantA, OutletA, baseUtc.AddHours(1), LicenseOperation.NewShiftOpen, isRevokedByAdmin: true, revocationReason: "Non-payment");
        Assert.Equal(LicenseState.Revoked, revokedShift.State);
        Assert.False(revokedShift.IsOperationAllowed);
        Assert.Equal("LICENSE_REVOKED_BY_ADMIN", revokedShift.DenialCode);

        var revokedExport = evaluator.Evaluate(bundle, TenantA, OutletA, baseUtc.AddHours(1), LicenseOperation.LocalDataExport, isRevokedByAdmin: true);
        Assert.True(revokedExport.IsOperationAllowed);

        // 2. Changing PosProfile without re-signing breaks Ed25519 signature verification
        var forgedPos = bundle with { Payload = bundle.Payload with { PosProfile = "ENTERPRISE_FRANCHISE" } };
        var forgedRes = evaluator.Evaluate(forgedPos, TenantA, OutletA, baseUtc.AddHours(1), LicenseOperation.NewShiftOpen);
        Assert.False(forgedRes.IsOperationAllowed);
        Assert.Equal("SIGNATURE_INVALID", forgedRes.DenialCode);
    }
}
