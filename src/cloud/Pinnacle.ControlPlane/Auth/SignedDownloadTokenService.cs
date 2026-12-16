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
using System.Text;
using Pinnacle.Security.Licensing;

namespace Pinnacle.ControlPlane.Auth;

/// <summary>
/// Derives time-limited HMAC-SHA256 tokens protecting installer downloads so only approved/active owners can fetch binaries.
/// </summary>
public sealed class SignedDownloadTokenService
{
    private readonly byte[] _hmacKey;

    public SignedDownloadTokenService(Ed25519KeyPair signingKeys)
    {
        _hmacKey = SHA256.HashData(signingKeys.PrivateKey32.Concat(Encoding.UTF8.GetBytes("|PINNACLE_DL_V1")).ToArray());
    }

    public string CreateSignedUrl(string artifactId, Guid tenantId, Guid requestId, TimeSpan ttl)
    {
        var exp = DateTimeOffset.UtcNow.Add(ttl).ToUnixTimeSeconds();
        var sig = ComputeSignature(artifactId, tenantId, requestId, exp);
        return $"/api/v1/downloads/file/{Uri.EscapeDataString(artifactId)}?tid={tenantId:D}&rid={requestId:D}&exp={exp}&sig={sig}";
    }

    public bool Verify(string artifactId, Guid tenantId, Guid requestId, long expiresUnix, string signatureHex)
    {
        if (string.IsNullOrWhiteSpace(artifactId) || tenantId == Guid.Empty || requestId == Guid.Empty || string.IsNullOrWhiteSpace(signatureHex))
        {
            return false;
        }

        if (DateTimeOffset.FromUnixTimeSeconds(expiresUnix) < DateTimeOffset.UtcNow)
        {
            return false;
        }

        var expected = ComputeSignature(artifactId, tenantId, requestId, expiresUnix);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected),
            Encoding.ASCII.GetBytes(signatureHex.Trim().ToLowerInvariant()));
    }

    private string ComputeSignature(string artifactId, Guid tenantId, Guid requestId, long exp)
    {
        var payload = Encoding.UTF8.GetBytes($"{artifactId}|{tenantId:D}|{requestId:D}|{exp}");
        var mac = HMACSHA256.HashData(_hmacKey, payload);
        return Convert.ToHexString(mac).ToLowerInvariant();
    }
}
