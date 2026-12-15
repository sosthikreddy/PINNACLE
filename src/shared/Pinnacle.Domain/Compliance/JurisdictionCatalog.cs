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

namespace Pinnacle.Domain.Compliance;

/// <summary>
/// Validates mandatory explicit location and compliance selection during tenant/outlet onboarding.
/// </summary>
public static class SignupComplianceValidator
{
    public static readonly IReadOnlySet<string> SupportedJurisdictionPacks =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "IN-GST-DPDP",
            "US-SALES-TAX",
            "EU-GDPR-TSE",
            "GCC-ZATCA"
        };

    public static ValidationResult ValidateOnboarding(
        string? legalName,
        string? brandName,
        string? countryCode,
        string? stateOrRegion,
        string? jurisdictionPackId,
        bool complianceAccepted)
    {
        if (string.IsNullOrWhiteSpace(legalName) || string.IsNullOrWhiteSpace(brandName))
        {
            return ValidationResult.Fail("ENTITY_IDENTITY_REQUIRED", "Legal entity name and brand name are required.");
        }

        if (string.IsNullOrWhiteSpace(countryCode) || countryCode.Trim().Length != 2)
        {
            return ValidationResult.Fail("LOCATION_COUNTRY_REQUIRED", "Explicit ISO-3166 alpha-2 countryCode selection is required during signup.");
        }

        if (string.IsNullOrWhiteSpace(stateOrRegion))
        {
            return ValidationResult.Fail("LOCATION_REGION_REQUIRED", "Explicit state or region selection is required during signup.");
        }

        if (string.IsNullOrWhiteSpace(jurisdictionPackId) || !SupportedJurisdictionPacks.Contains(jurisdictionPackId.Trim()))
        {
            return ValidationResult.Fail("JURISDICTION_AND_COMPLIANCE_REQUIRED", "Explicit supported jurisdictionPackId selection is required (no silent defaults permitted).");
        }

        if (!complianceAccepted)
        {
            return ValidationResult.Fail("COMPLIANCE_ACKNOWLEDGMENT_REQUIRED", "Explicit acceptance of the selected jurisdiction tax and privacy compliance pack is required.");
        }

        return ValidationResult.Success();
    }
}

public sealed record ValidationResult(bool IsValid, string? ErrorCode, string? Message)
{
    public static ValidationResult Success() => new(true, null, null);
    public static ValidationResult Fail(string code, string message) => new(false, code, message);
}
