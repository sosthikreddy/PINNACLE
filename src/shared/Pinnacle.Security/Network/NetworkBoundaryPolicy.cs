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

using System.Net;
using System.Net.Sockets;

namespace Pinnacle.Security.Network;

/// <summary>
/// Shared network boundary enforcement: CIDR IP allowlists, trusted-proxy extraction,
/// RFC1918 offline LAN verification, and strict non-wildcard CORS origin validation.
/// </summary>
public static class NetworkBoundaryPolicy
{
    public static string[] ParseList(string? raw)
        => string.IsNullOrWhiteSpace(raw)
            ? []
            : raw.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static IPAddress? NormalizeIp(IPAddress? ip)
        => ip is null ? null : (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip);

    public static bool IsIpInAllowlist(IPAddress? ip, IReadOnlyList<string> entries)
    {
        var norm = NormalizeIp(ip);
        if (norm is null || entries.Count == 0)
        {
            return false;
        }

        foreach (var rawEntry in entries)
        {
            var entry = rawEntry.Trim();
            if (string.IsNullOrEmpty(entry))
            {
                continue;
            }

            var slashIdx = entry.IndexOf('/');
            if (slashIdx > 0 &&
                IPAddress.TryParse(entry[..slashIdx], out var netAddr) &&
                int.TryParse(entry[(slashIdx + 1)..], out var prefixLen))
            {
                var normNet = NormalizeIp(netAddr);
                if (normNet is not null && normNet.AddressFamily == norm.AddressFamily && MatchesCidr(norm, normNet, prefixLen))
                {
                    return true;
                }
                continue;
            }

            if (IPAddress.TryParse(entry, out var exactIp))
            {
                var normExact = NormalizeIp(exactIp);
                if (normExact is not null && normExact.Equals(norm))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static IPAddress? ResolveTrustedClientIp(
        IPAddress? peerIp,
        string? xRealIpHeader,
        string? xForwardedForHeader,
        string? trustedProxiesConfig)
    {
        var normalizedPeer = NormalizeIp(peerIp);
        if (normalizedPeer is null)
        {
            return null;
        }

        var trustedProxies = ParseList(trustedProxiesConfig);
        if (trustedProxies.Length > 0 && IsIpInAllowlist(normalizedPeer, trustedProxies))
        {
            if (!string.IsNullOrWhiteSpace(xRealIpHeader) && IPAddress.TryParse(xRealIpHeader.Trim(), out var realIp))
            {
                return NormalizeIp(realIp);
            }

            if (!string.IsNullOrWhiteSpace(xForwardedForHeader))
            {
                var hops = xForwardedForHeader.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                for (var i = hops.Length - 1; i >= 0; i--)
                {
                    if (IPAddress.TryParse(hops[i], out var hopIp))
                    {
                        var normHop = NormalizeIp(hopIp)!;
                        if (!IsIpInAllowlist(normHop, trustedProxies))
                        {
                            return normHop;
                        }
                    }
                }
            }
        }

        return normalizedPeer;
    }

    private static readonly string[] PrivateLanCidrs =
    [
        "127.0.0.0/8",
        "10.0.0.0/8",
        "172.16.0.0/12",
        "192.168.0.0/16",
        "169.254.0.0/16",
        "::1/128",
        "fc00::/7",
        "fe80::/10"
    ];

    public static bool IsPrivateOrLoopbackLanIp(IPAddress? ip)
        => IsIpInAllowlist(ip, PrivateLanCidrs);

    public static bool IsTrustedProxyPeer(IPAddress? peerIp, string? trustedProxiesConfig)
    {
        var proxies = ParseList(trustedProxiesConfig);
        return proxies.Length > 0 && IsIpInAllowlist(peerIp, proxies);
    }

    public static bool IsCorsOriginAllowed(string? origin, string? configuredOriginsRaw, bool isProduction)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            return false;
        }

        if (!Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var originUri))
        {
            return false;
        }

        if (isProduction && !string.Equals(originUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            // Strict TLS origin policy in Production (no plaintext http:// cross-origin allowed)
            var allowedExplicitHttpsOrLoopback = ParseList(configuredOriginsRaw);
            return allowedExplicitHttpsOrLoopback.Any(a =>
                !string.Equals(a, "*", StringComparison.Ordinal) &&
                string.Equals(a.TrimEnd('/'), origin.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase) &&
                (originUri.IsLoopback || string.Equals(originUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)));
        }

        var allowed = ParseList(configuredOriginsRaw);
        foreach (var candidate in allowed)
        {
            if (string.Equals(candidate, "*", StringComparison.Ordinal))
            {
                // Never allow wildcard CORS origin reflection
                continue;
            }

            if (string.Equals(candidate.TrimEnd('/'), origin.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool TryParseCidr(string entry, out IPAddress network, out int prefixLength)
    {
        network = IPAddress.None;
        prefixLength = 0;
        var slashIdx = entry.IndexOf('/');
        if (slashIdx <= 0)
        {
            return false;
        }

        if (!IPAddress.TryParse(entry[..slashIdx].Trim(), out var net) ||
            !int.TryParse(entry[(slashIdx + 1)..].Trim(), out prefixLength))
        {
            return false;
        }

        var norm = NormalizeIp(net);
        if (norm is null)
        {
            return false;
        }

        var maxBits = norm.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (prefixLength < 0 || prefixLength > maxBits)
        {
            return false;
        }

        network = norm;
        return true;
    }

    private static bool MatchesCidr(IPAddress ip, IPAddress network, int prefixLength)
    {
        var ipBytes = ip.GetAddressBytes();
        var netBytes = network.GetAddressBytes();
        var maxBits = ipBytes.Length * 8;
        if (prefixLength < 0 || prefixLength > maxBits)
        {
            return false;
        }

        var fullBytes = prefixLength / 8;
        var remBits = prefixLength % 8;
        for (var i = 0; i < fullBytes; i++)
        {
            if (ipBytes[i] != netBytes[i])
            {
                return false;
            }
        }

        if (remBits > 0)
        {
            var mask = (byte)(0xFF << (8 - remBits));
            if ((ipBytes[fullBytes] & mask) != (netBytes[fullBytes] & mask))
            {
                return false;
            }
        }

        return true;
    }

    public static int ParseRateLimitPerMinute(string? raw, int defaultLimit)
        => int.TryParse(raw, out var val) && val > 0 ? val : defaultLimit;

    public static IReadOnlyList<KeyValuePair<string, string>> BuildSecurityHeaders(
        bool isHttps,
        bool isStrictAdminOrigin,
        bool isApiPath)
    {
        var headers = new List<KeyValuePair<string, string>>(7)
        {
            new("X-Content-Type-Options", "nosniff"),
            new("X-Frame-Options", "DENY"),
            new("X-Permitted-Cross-Domain-Policies", "none"),
            new("Permissions-Policy", "geolocation=(), camera=(), microphone=()"),
            new("Referrer-Policy", isStrictAdminOrigin ? "no-referrer" : "strict-origin-when-cross-origin")
        };

        if (isHttps)
        {
            headers.Add(new("Strict-Transport-Security", "max-age=31536000; includeSubDomains"));
        }

        if (isApiPath)
        {
            headers.Add(new("Cache-Control", "no-store"));
        }

        return headers;
    }
}
