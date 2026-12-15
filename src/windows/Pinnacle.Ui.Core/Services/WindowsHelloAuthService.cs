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

using Pinnacle.Ui.ViewModels;
using Windows.Security.Credentials.UI;

namespace Pinnacle.Ui.Core.Services;

/// <summary>
/// Native Windows Hello / OS biometric step-up authenticator backed by WinRT UserConsentVerifier.
/// </summary>
public sealed class WindowsHelloStepUpAuthenticator : IWinStepUpAuthenticator
{
    public async Task<bool> VerifyStepUpAsync(string promptTitle, CancellationToken ct = default)
    {
        var availability = await UserConsentVerifier.CheckAvailabilityAsync();
        if (availability != UserConsentVerifierAvailability.Available)
        {
            return false;
        }

        var result = await UserConsentVerifier.RequestVerificationAsync(promptTitle);
        return result == UserConsentVerificationResult.Verified;
    }
}
