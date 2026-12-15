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

using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace Pinnacle.Security.Licensing;

public sealed record Ed25519KeyPair(byte[] PrivateKey32, byte[] PublicKey32);

/// <summary>
/// Ed25519 offline entitlement signer and verifier. Private keys remain strictly inside Control Plane enclaves.
/// </summary>
public static class Ed25519LicenseAuthority
{
    public static Ed25519KeyPair GenerateKeyPair()
    {
        var gen = new Ed25519KeyPairGenerator();
        gen.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
        var kp = gen.GenerateKeyPair();
        var priv = ((Ed25519PrivateKeyParameters)kp.Private).GetEncoded();
        var pub = ((Ed25519PublicKeyParameters)kp.Public).GetEncoded();
        return new Ed25519KeyPair(priv, pub);
    }

    public static SignedEntitlementBundle SignBundle(EntitlementPayload payload, byte[] privateKey32)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var message = payload.ToCanonicalUtf8Bytes();
        var signature = SignBytes(message, privateKey32);
        return new SignedEntitlementBundle(payload, Convert.ToBase64String(signature));
    }

    public static byte[] SignBytes(byte[] message, byte[] privateKey32)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (privateKey32 is null || privateKey32.Length != Ed25519PrivateKeyParameters.KeySize)
        {
            throw new ArgumentException("Ed25519 private key must be 32 bytes.", nameof(privateKey32));
        }

        var signer = new Ed25519Signer();
        signer.Init(forSigning: true, new Ed25519PrivateKeyParameters(privateKey32, 0));
        signer.BlockUpdate(message, 0, message.Length);
        return signer.GenerateSignature();
    }

    public static bool VerifySignature(SignedEntitlementBundle bundle, byte[] publicKey32)
    {
        if (bundle?.Payload is null || string.IsNullOrWhiteSpace(bundle.SignatureBase64))
        {
            return false;
        }

        if (publicKey32 is null || publicKey32.Length != Ed25519PublicKeyParameters.KeySize)
        {
            return false;
        }

        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(bundle.SignatureBase64);
        }
        catch (FormatException)
        {
            return false;
        }

        if (signature.Length != Org.BouncyCastle.Math.EC.Rfc8032.Ed25519.SignatureSize)
        {
            return false;
        }

        var message = bundle.Payload.ToCanonicalUtf8Bytes();
        var verifier = new Ed25519Signer();
        verifier.Init(forSigning: false, new Ed25519PublicKeyParameters(publicKey32, 0));
        verifier.BlockUpdate(message, 0, message.Length);
        return verifier.VerifySignature(signature);
    }
}
