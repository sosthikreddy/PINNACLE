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

using System.Globalization;
using System.Text;
using System.Text.Json;
using Pinnacle.Domain.Enums;

namespace Pinnacle.Security.Licensing;

public enum LicenseState
{
    Active = 1,
    GracePeriod = 2,
    ExpiredOrTampered = 3,
    Revoked = 4
}

public enum LicenseOperation
{
    NewShiftOpen = 1,
    SettleOpenTable = 2,
    StaffClockOut = 3,
    LocalDataExport = 4,
    ModuleFeature = 5
}

public sealed record EntitlementPayload(
    Guid BundleId,
    Guid TenantId,
    Guid OutletId,
    string JurisdictionPackId,
    IReadOnlyList<string> EnabledModules,
    IReadOnlyDictionary<StaffRole, int> RoleDeviceLimits,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ValidUntilUtc,
    DateTimeOffset GraceUntilUtc,
    string KeyId,
    string PosProfile = "FULL_DINE_IN_TABLE",
    int OfflineMaxDays = 7)
{
    /// <summary>
    /// Deterministic canonical UTF-8 representation for Ed25519 signing and 1-byte tamper detection.
    /// </summary>
    public byte[] ToCanonicalUtf8Bytes()
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteString("bundle_id", BundleId.ToString("D"));
            writer.WriteString("tenant_id", TenantId.ToString("D"));
            writer.WriteString("outlet_id", OutletId.ToString("D"));
            writer.WriteString("jurisdiction_pack_id", JurisdictionPackId);

            writer.WriteStartArray("enabled_modules");
            foreach (var mod in EnabledModules.OrderBy(m => m, StringComparer.Ordinal))
            {
                writer.WriteStringValue(mod);
            }
            writer.WriteEndArray();

            writer.WriteStartObject("role_device_limits");
            foreach (var kv in RoleDeviceLimits.OrderBy(k => (int)k.Key))
            {
                writer.WriteNumber(kv.Key.ToString(), kv.Value);
            }
            writer.WriteEndObject();

            writer.WriteString("issued_at_utc", IssuedAtUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            writer.WriteString("valid_until_utc", ValidUntilUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            writer.WriteString("grace_until_utc", GraceUntilUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            writer.WriteString("key_id", KeyId);
            writer.WriteString("pos_profile", PosProfile);
            writer.WriteNumber("offline_max_days", OfflineMaxDays);
            writer.WriteEndObject();
        }

        return ms.ToArray();
    }
}

public sealed record SignedEntitlementBundle(
    EntitlementPayload Payload,
    string SignatureBase64);

public sealed record LicenseEvaluationResult(
    LicenseState State,
    bool IsOperationAllowed,
    string? DenialCode,
    string? WarningCode,
    string Message);
