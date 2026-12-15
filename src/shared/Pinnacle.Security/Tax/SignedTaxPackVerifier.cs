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
using Pinnacle.Security.Licensing;

namespace Pinnacle.Security.Tax;

public sealed record SignedJurisdictionPackEnvelope(
    string PackId,
    string Version,
    string CanonicalPackJson,
    string Ed25519SignatureBase64);

/// <summary>
/// Signs and verifies declarative Jurisdiction Tax Packs with Ed25519 so local fiscal formulas cannot be silently tampered with.
/// </summary>
public static class SignedTaxPackVerifier
{
    public static SignedJurisdictionPackEnvelope SignPack(string packId, string version, string canonicalJson, byte[] privateKey32)
    {
        var payload = BuildSigningBytes(packId, version, canonicalJson);
        var sig = Ed25519LicenseAuthority.SignBytes(payload, privateKey32);
        return new SignedJurisdictionPackEnvelope(packId, version, canonicalJson, Convert.ToBase64String(sig));
    }

    public static bool VerifyPack(SignedJurisdictionPackEnvelope envelope, byte[] publicKey32)
    {
        if (envelope is null || string.IsNullOrWhiteSpace(envelope.Ed25519SignatureBase64) || publicKey32.Length != 32)
        {
            return false;
        }

        byte[] sig;
        try
        {
            sig = Convert.FromBase64String(envelope.Ed25519SignatureBase64);
        }
        catch (FormatException)
        {
            return false;
        }

        if (sig.Length != 64)
        {
            return false;
        }

        var payload = BuildSigningBytes(envelope.PackId, envelope.Version, envelope.CanonicalPackJson);
        var verifier = new Org.BouncyCastle.Crypto.Signers.Ed25519Signer();
        verifier.Init(false, new Org.BouncyCastle.Crypto.Parameters.Ed25519PublicKeyParameters(publicKey32, 0));
        verifier.BlockUpdate(payload, 0, payload.Length);
        return verifier.VerifySignature(sig);
    }

    private static byte[] BuildSigningBytes(string packId, string version, string canonicalJson) =>
        Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"TAXPACK|{packId}|{version}|{canonicalJson}"));
}
