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

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace Pinnacle.ControlPlane.Auth;

public sealed class ControlPlaneJwtService
{
    public const string Issuer = "https://control.pinnacle-hospitality.local";
    public const string TenantOwnerAudience = "pinnacle-tenant-owner";
    public const string PlatformAdminAudience = "pinnacle-platform-admin";

    private readonly ECDsa _signingKey;
    public ECDsaSecurityKey ValidationKey { get; }
    public SigningCredentials SigningCredentials { get; }

    public ControlPlaneJwtService(string? pemPrivateKey = null)
    {
        _signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        if (!string.IsNullOrWhiteSpace(pemPrivateKey))
        {
            _signingKey.ImportFromPem(pemPrivateKey);
        }

        ValidationKey = new ECDsaSecurityKey(_signingKey);
        SigningCredentials = new SigningCredentials(ValidationKey, SecurityAlgorithms.EcdsaSha256);
    }

    public string IssueTenantOwnerToken(Guid tenantId, Guid primaryOutletId, string jurisdictionPackId, TimeSpan? lifetime = null) =>
        IssueTenantScopedToken(tenantId, primaryOutletId, jurisdictionPackId, tokenScope: "tenant_owner", lifetime);

    public string IssueOutletScopedToken(Guid tenantId, Guid outletId, string jurisdictionPackId, TimeSpan? lifetime = null) =>
        IssueTenantScopedToken(tenantId, outletId, jurisdictionPackId, tokenScope: "outlet_only", lifetime);

    private string IssueTenantScopedToken(
        Guid tenantId,
        Guid outletId,
        string jurisdictionPackId,
        string tokenScope,
        TimeSpan? lifetime = null)
    {
        var claims = new[]
        {
            new Claim("tenant_id", tenantId.ToString("D")),
            new Claim("outlet_id", outletId.ToString("D")),
            new Claim("jurisdiction_pack_id", jurisdictionPackId),
            new Claim("token_scope", tokenScope),
            new Claim(ClaimTypes.Role, "Owner")
        };

        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: TenantOwnerAudience,
            claims: claims,
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.Add(lifetime ?? TimeSpan.FromHours(4)),
            signingCredentials: SigningCredentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public string IssuePlatformAdminToken(Guid adminId, string username, TimeSpan? lifetime = null)
    {
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, adminId.ToString("D")),
            new Claim(JwtRegisteredClaimNames.UniqueName, username),
            new Claim(ClaimTypes.Role, "PlatformAdmin")
        };

        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: PlatformAdminAudience,
            claims: claims,
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.Add(lifetime ?? TimeSpan.FromMinutes(20)),
            signingCredentials: SigningCredentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
