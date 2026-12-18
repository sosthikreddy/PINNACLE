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

using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;

namespace Pinnacle.Data.Security;

public sealed record OperatorTokenValidationResult(
    bool IsValid,
    int HttpStatusCode,
    string ErrorCode,
    string Message,
    AuthorizationSubject? Subject,
    Guid TokenId = default,
    int TokenVersion = 0,
    DateTimeOffset IssuedAtUtc = default,
    DateTimeOffset ExpiresAtUtc = default);

/// <summary>
/// Cryptographic local hub operator JWT authority (HMAC-SHA256) with in-memory + DB-backed revocation support.
/// </summary>
public sealed class LocalHubTokenAuthority
{
    public const string Issuer = "pinnacle-outlet-hub";

    private readonly byte[] _signingKey32;
    private readonly SymmetricSecurityKey _securityKey;
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _revokedJtis = new();
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset RevokedBeforeUtc, int? MinVersion, bool Deactivated)> _revokedUsers = new();

    public LocalHubTokenAuthority(byte[]? signingKey32 = null, string? persistDirectory = null)
    {
        if (signingKey32 is { Length: >= 32 })
        {
            _signingKey32 = signingKey32[..32];
        }
        else if (!string.IsNullOrWhiteSpace(persistDirectory))
        {
            _signingKey32 = LoadOrCreateSecret(Path.Combine(persistDirectory, "outlet-secret.bin"), 32);
        }
        else
        {
            _signingKey32 = RandomNumberGenerator.GetBytes(32);
        }

        _securityKey = new SymmetricSecurityKey(_signingKey32);
    }

    public byte[] SigningKeyCopy() => _signingKey32.ToArray();

    public static byte[] LoadOrCreateSecret(string path, int bytes = 32)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (File.Exists(path))
        {
            var existing = File.ReadAllBytes(path);
            if (existing.Length >= bytes)
            {
                return existing[..bytes];
            }
        }

        var created = RandomNumberGenerator.GetBytes(bytes);
        File.WriteAllBytes(path, created);
        return created;
    }

    public (string Token, Guid TokenId, DateTimeOffset ExpiresAtUtc) IssueSignedToken(
        Guid tenantId,
        Guid outletId,
        Guid userId,
        string fullName,
        StaffRole role,
        int maxDiscountBps,
        long maxRefundMinor,
        Guid? terminalDeviceId = null,
        int tokenVersion = 1,
        string audience = RbacPolicyEngine.StaffAudience,
        TimeSpan? lifetime = null,
        DateTimeOffset? utcNow = null)
    {
        var now = utcNow ?? DateTimeOffset.UtcNow;
        var effectiveLifetime = lifetime ?? TimeSpan.FromHours(4);
        var expires = now.Add(effectiveLifetime);
        var jti = UuidV7.NewGuid();
        var termId = terminalDeviceId ?? outletId;

        var claims = new Claim[]
        {
            new(JwtRegisteredClaimNames.Jti, jti.ToString("D")),
            new(JwtRegisteredClaimNames.Sub, userId.ToString("D")),
            new(JwtRegisteredClaimNames.Iat, now.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64),
            new("tenant_id", tenantId.ToString("D")),
            new("outlet_id", outletId.ToString("D")),
            new("terminal_id", termId.ToString("D")),
            new("staff_role", role.ToString()),
            new("full_name", fullName),
            new("max_discount_bps", maxDiscountBps.ToString()),
            new("max_refund_minor", maxRefundMinor.ToString()),
            new("token_version", tokenVersion.ToString())
        };

        var creds = new SigningCredentials(_securityKey, SecurityAlgorithms.HmacSha256);
        // Bypass handler clamp when issuing backdated/short-lived tokens in tests cleanly
        var nbf = now.AddSeconds(-5);
        if (expires <= nbf)
        {
            nbf = expires.AddSeconds(-1);
        }

        var jwt = new JwtSecurityToken(
            issuer: Issuer,
            audience: audience,
            claims: claims,
            notBefore: nbf.UtcDateTime,
            expires: expires.UtcDateTime,
            signingCredentials: creds);

        return (new JwtSecurityTokenHandler().WriteToken(jwt), jti, expires);
    }

    public void RevokeTokenId(Guid jti, DateTimeOffset expiresAtUtc)
    {
        _revokedJtis[jti] = expiresAtUtc;
        CleanupExpiredCache();
    }

    public void RevokeUserSessions(Guid userId, DateTimeOffset revokedBeforeUtc, int? minTokenVersion = null, bool deactivated = false)
    {
        _revokedUsers[userId] = (revokedBeforeUtc, minTokenVersion, deactivated);
    }

    public OperatorTokenValidationResult ValidateToken(
        string? rawToken,
        Guid expectedTenantId,
        Guid expectedOutletId,
        Guid? expectedTerminalId = null,
        DateTimeOffset? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return new OperatorTokenValidationResult(false, 401, "OPERATOR_AUTH_REQUIRED", "Missing cryptographic operator token.", null);
        }

        var now = utcNow ?? DateTimeOffset.UtcNow;
        var handler = new JwtSecurityTokenHandler();
        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = Issuer,
            // Validate audience explicitly below so customer tokens yield deterministic 403 Forbidden
            ValidateAudience = false,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = _securityKey,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(5),
            LifetimeValidator = (notBefore, expires, _, _) =>
            {
                if (!expires.HasValue || expires.Value <= now.UtcDateTime.AddSeconds(-5))
                {
                    return false;
                }
                if (notBefore.HasValue && notBefore.Value > now.UtcDateTime.AddSeconds(5))
                {
                    return false;
                }
                return true;
            }
        };

        ClaimsPrincipal principal;
        SecurityToken validatedToken;
        try
        {
            principal = handler.ValidateToken(rawToken.Trim(), parameters, out validatedToken);
        }
        catch (SecurityTokenExpiredException)
        {
            return new OperatorTokenValidationResult(false, 401, "OPERATOR_TOKEN_EXPIRED", "Operator session token has expired.", null);
        }
        catch (SecurityTokenInvalidLifetimeException)
        {
            return new OperatorTokenValidationResult(false, 401, "OPERATOR_TOKEN_EXPIRED", "Operator session token has expired.", null);
        }
        catch
        {
            return new OperatorTokenValidationResult(false, 401, "INVALID_OPERATOR_TOKEN", "Invalid or forged operator session token.", null);
        }

        var jwt = validatedToken as JwtSecurityToken;
        var aud = jwt?.Audiences.FirstOrDefault() ?? principal.FindFirst("aud")?.Value ?? string.Empty;
        if (!string.Equals(aud, RbacPolicyEngine.StaffAudience, StringComparison.Ordinal))
        {
            return new OperatorTokenValidationResult(false, 403, "CUSTOMER_OR_NONSTAFF_TOKEN_FORBIDDEN", "Only verified staff tokens may access outlet operational APIs.", null);
        }

        var tidRaw = principal.FindFirst("tenant_id")?.Value;
        var oidRaw = principal.FindFirst("outlet_id")?.Value;
        var uidRaw = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
        var roleRaw = principal.FindFirst(ClaimTypes.Role)?.Value ?? principal.FindFirst("staff_role")?.Value;
        var jtiRaw = principal.FindFirst(JwtRegisteredClaimNames.Jti)?.Value;
        var verRaw = principal.FindFirst("token_version")?.Value;
        var iatRaw = principal.FindFirst(JwtRegisteredClaimNames.Iat)?.Value;
        var discRaw = principal.FindFirst("max_discount_bps")?.Value;
        var refRaw = principal.FindFirst("max_refund_minor")?.Value;
        var termRaw = principal.FindFirst("terminal_id")?.Value;

        if (!Guid.TryParse(uidRaw, out var uid) || !StaffRoleExtensions.TryParseRole(roleRaw, out var role) ||
            !Guid.TryParse(tidRaw, out var tid) || !Guid.TryParse(oidRaw, out var oid))
        {
            return new OperatorTokenValidationResult(false, 401, "INVALID_OPERATOR_TOKEN", "Operator token claims are malformed.", null);
        }

        if (tid != expectedTenantId || oid != expectedOutletId)
        {
            return new OperatorTokenValidationResult(false, 403, "CROSS_OUTLET_FORBIDDEN", "Operator token does not belong to this tenant or outlet.", null);
        }

        if (expectedTerminalId.HasValue && Guid.TryParse(termRaw, out var tokTerm) && tokTerm != expectedTerminalId.Value)
        {
            return new OperatorTokenValidationResult(false, 403, "TERMINAL_BINDING_MISMATCH", "Operator token is bound to a different terminal.", null);
        }

        var jti = Guid.TryParse(jtiRaw, out var parsedJti) ? parsedJti : Guid.Empty;
        var tokenVer = int.TryParse(verRaw, out var tv) ? tv : 1;
        var iat = long.TryParse(iatRaw, out var iatSec)
            ? DateTimeOffset.FromUnixTimeSeconds(iatSec)
            : new DateTimeOffset(jwt?.ValidFrom ?? DateTime.UtcNow, TimeSpan.Zero);
        var exp = new DateTimeOffset(jwt?.ValidTo ?? DateTime.UtcNow, TimeSpan.Zero);

        if (jti != Guid.Empty && _revokedJtis.TryGetValue(jti, out var expCache) && expCache >= now.AddMinutes(-1))
        {
            return new OperatorTokenValidationResult(false, 401, "OPERATOR_TOKEN_REVOKED", "Operator token was explicitly revoked.", null);
        }

        if (_revokedUsers.TryGetValue(uid, out var userState))
        {
            if (userState.Deactivated)
            {
                return new OperatorTokenValidationResult(false, 401, "OPERATOR_DEACTIVATED", "Staff operator account is deactivated.", null);
            }
            if (userState.MinVersion.HasValue && tokenVer < userState.MinVersion.Value)
            {
                return new OperatorTokenValidationResult(false, 401, "OPERATOR_TOKEN_REVOKED", "Operator session version was invalidated.", null);
            }
            if (!userState.MinVersion.HasValue && iat < DateTimeOffset.FromUnixTimeSeconds(userState.RevokedBeforeUtc.ToUnixTimeSeconds()))
            {
                return new OperatorTokenValidationResult(false, 401, "OPERATOR_TOKEN_REVOKED", "Operator sessions issued prior to revocation are blocked.", null);
            }
        }

        var subject = new AuthorizationSubject(
            TokenAudience: RbacPolicyEngine.StaffAudience,
            UserId: uid,
            TenantId: tid,
            Role: role,
            AssignedOutletIds: new HashSet<Guid> { oid },
            DelegatedManagerPermissions: new HashSet<string>(),
            TerminalId: Guid.TryParse(termRaw, out var tGuid) ? tGuid : expectedTerminalId,
            MaxDiscountBps: int.TryParse(discRaw, out var d) ? d : null,
            MaxRefundMinor: long.TryParse(refRaw, out var rm) ? rm : null);

        return new OperatorTokenValidationResult(true, 200, "OK", "Token verified.", subject, jti, tokenVer, iat, exp);
    }

    private void CleanupExpiredCache()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var kv in _revokedJtis)
        {
            if (kv.Value < now)
            {
                _revokedJtis.TryRemove(kv.Key, out _);
            }
        }
    }
}
