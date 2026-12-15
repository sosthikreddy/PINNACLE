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

using Pinnacle.Domain.Compliance;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class OnboardingComplianceTests
{
    [Theory]
    [InlineData(null, "Spice", "IN", "KA", "IN-GST-DPDP", true, "ENTITY_IDENTITY_REQUIRED")]
    [InlineData("Spice Hospitality Pvt Ltd", "Spice", "", "KA", "IN-GST-DPDP", true, "LOCATION_COUNTRY_REQUIRED")]
    [InlineData("Spice Hospitality Pvt Ltd", "Spice", "IN", "", "IN-GST-DPDP", true, "LOCATION_REGION_REQUIRED")]
    [InlineData("Spice Hospitality Pvt Ltd", "Spice", "IN", "KA", "", true, "JURISDICTION_AND_COMPLIANCE_REQUIRED")]
    [InlineData("Spice Hospitality Pvt Ltd", "Spice", "IN", "KA", "UNKNOWN-PACK", true, "JURISDICTION_AND_COMPLIANCE_REQUIRED")]
    [InlineData("Spice Hospitality Pvt Ltd", "Spice", "IN", "KA", "IN-GST-DPDP", false, "COMPLIANCE_ACKNOWLEDGMENT_REQUIRED")]
    public void Signup_Rejects_Missing_Location_Or_Compliance_Selection(
        string? legal,
        string? brand,
        string? country,
        string? region,
        string? packId,
        bool accepted,
        string expectedError)
    {
        var result = SignupComplianceValidator.ValidateOnboarding(legal, brand, country, region, packId, accepted);
        Assert.False(result.IsValid);
        Assert.Equal(expectedError, result.ErrorCode);
    }

    [Theory]
    [InlineData("IN", "Karnataka", "IN-GST-DPDP")]
    [InlineData("US", "California", "US-SALES-TAX")]
    [InlineData("DE", "Bavaria", "EU-GDPR-TSE")]
    [InlineData("SA", "Riyadh", "GCC-ZATCA")]
    public void Signup_Accepts_Explicit_Location_And_Supported_Compliance_Pack(string country, string region, string packId)
    {
        var result = SignupComplianceValidator.ValidateOnboarding("Demo Hospitality", "Demo", country, region, packId, true);
        Assert.True(result.IsValid);
        Assert.Null(result.ErrorCode);
    }
}
