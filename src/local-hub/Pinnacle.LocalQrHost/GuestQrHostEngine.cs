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
using System.Security.Cryptography;
using System.Text;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;

namespace Pinnacle.LocalQrHost;

public sealed record GuestMenuCatalogItem(
    Guid ItemId,
    string Name,
    long UnitPriceMinor,
    string DietaryTag,
    IReadOnlyList<string> Allergens,
    string FssaiLicenseRef,
    string Card400Url,
    string Hero1080Url,
    bool Is86Available);

public sealed record GuestTableQrSession(
    string TokenId,
    Guid TenantId,
    Guid OutletId,
    Guid TableId,
    string TableLabel,
    string HmacSignature,
    bool IsClosedOrRevoked,
    DateTimeOffset IssuedAtUtc);

public sealed record GuestCartLineInput(Guid ItemId, int Quantity, string? SpecialNotes);

public sealed record GuestCartSubmission(
    Guid CartId,
    string TokenId,
    Guid OutletId,
    Guid TableId,
    string Status,
    IReadOnlyList<GuestCartLineInput> Lines,
    long EstimatedSubtotalMinor,
    DateTimeOffset SubmittedAtUtc);

public sealed record GuestFeedbackSubmission(
    int StarRating,
    string? Comment,
    string? GoogleReviewUrl);

public sealed record GuestHostConfig(
    int RateLimitMaxRequestsPerWindow = 10,
    int RateLimitWindowSeconds = 60,
    string FssaiNumber = "11223344556677");

/// <summary>
/// Step 4.1 Local Wi-Fi Zero-Internet Guest QR Host Engine (per-IP/per-token 429 rate limiter, revocable 401 tokens, PENDING_APPROVAL carts).
/// </summary>
public sealed class GuestQrHostEngine
{
    private readonly GuestHostConfig _config;
    private readonly byte[] _qrSigningKey = RandomNumberGenerator.GetBytes(32);
    private readonly ConcurrentDictionary<string, GuestTableQrSession> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, GuestMenuCatalogItem> _catalog = new();
    private readonly ConcurrentDictionary<Guid, GuestCartSubmission> _pendingCarts = new();
    private readonly ConcurrentDictionary<string, string> _eBills = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _rateBuckets = new(StringComparer.Ordinal);
    private readonly object _rateLock = new();

    public GuestQrHostEngine(GuestHostConfig? config = null)
    {
        _config = config ?? new GuestHostConfig();
        SeedDefaultDemoMenu();
    }

    public GuestTableQrSession IssueTableQrSession(Guid tenantId, Guid outletId, Guid tableId, string tableLabel)
    {
        var tokenId = $"qr_{Guid.NewGuid():N}";
        var sig = ComputeSignature(tokenId, outletId, tableId);
        var session = new GuestTableQrSession(tokenId, tenantId, outletId, tableId, tableLabel, sig, false, DateTimeOffset.UtcNow);
        _sessions[tokenId] = session;
        return session;
    }

    public bool CloseOrRevokeTableToken(string tokenId)
    {
        if (!_sessions.TryGetValue(tokenId, out var current))
        {
            return false;
        }
        _sessions[tokenId] = current with { IsClosedOrRevoked = true };
        return true;
    }

    public void RegisterMenuItem(GuestMenuCatalogItem item) => _catalog[item.ItemId] = item;

    public void AttachEBill(string tokenId, string ebillSummary) => _eBills[tokenId] = ebillSummary;

    public (int HttpStatus, string Code, GuestTableQrSession? Session) ValidateAndConsumeRateLimit(
        string tokenId,
        string clientIp,
        DateTimeOffset utcNow)
    {
        // Per-IP + per-token flood rate limiting (Rule 0.2 / Threat #6)
        if (!TryAcquireRateSlot($"ip:{clientIp}", utcNow) || !TryAcquireRateSlot($"tok:{tokenId}", utcNow))
        {
            return (429, "RATE_LIMIT_EXCEEDED", null);
        }

        if (!_sessions.TryGetValue(tokenId, out var session) || session.IsClosedOrRevoked)
        {
            return (401, "TOKEN_CLOSED_OR_REVOKED", null);
        }

        var expectedSig = ComputeSignature(session.TokenId, session.OutletId, session.TableId);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expectedSig), Encoding.UTF8.GetBytes(session.HmacSignature)))
        {
            return (401, "TOKEN_SIGNATURE_INVALID", null);
        }

        return (200, "OK", session);
    }

    public IReadOnlyList<GuestMenuCatalogItem> GetPublicMenu() =>
        _catalog.Values.OrderBy(i => i.Name, StringComparer.Ordinal).ToList();

    public GuestCartSubmission SubmitPendingCart(GuestTableQrSession session, IReadOnlyList<GuestCartLineInput> lines)
    {
        long subtotal = 0;
        foreach (var l in lines)
        {
            if (_catalog.TryGetValue(l.ItemId, out var item))
            {
                subtotal += item.UnitPriceMinor * Math.Max(1, l.Quantity);
            }
        }
        var cart = new GuestCartSubmission(
            UuidV7.NewGuid(),
            session.TokenId,
            session.OutletId,
            session.TableId,
            "PENDING_APPROVAL",
            lines,
            subtotal,
            DateTimeOffset.UtcNow);
        _pendingCarts[cart.CartId] = cart;
        return cart;
    }

    public string? GetEBill(string tokenId) => _eBills.TryGetValue(tokenId, out var text) ? text : null;

    public GuestFeedbackSubmission SubmitZeroGatedFeedback(int starRating, string? comment, string googleReviewUrl)
    {
        int clamped = Math.Clamp(starRating, 1, 5);
        // Zero Google Review Gating: every rating 1..5 receives the identical review link without suppression!
        return new GuestFeedbackSubmission(clamped, comment, googleReviewUrl);
    }

    public AuthorizationDecision ValidateStaffEndpointAccess(string tokenAudience, StaffRole? role, Guid tenantId, Guid outletId)
    {
        var subject = new AuthorizationSubject(
            tokenAudience,
            Guid.NewGuid(),
            tenantId,
            role,
            new HashSet<Guid> { outletId },
            new HashSet<string>());
        return RbacPolicyEngine.Evaluate(subject, outletId, Permissions.OrderVoidPostKot, DateTimeOffset.UtcNow);
    }

    private bool TryAcquireRateSlot(string bucketKey, DateTimeOffset now)
    {
        var cutoff = now.AddSeconds(-_config.RateLimitWindowSeconds);
        lock (_rateLock)
        {
            if (!_rateBuckets.TryGetValue(bucketKey, out var queue))
            {
                queue = new Queue<DateTimeOffset>();
                _rateBuckets[bucketKey] = queue;
            }
            while (queue.Count > 0 && queue.Peek() < cutoff)
            {
                queue.Dequeue();
            }
            if (queue.Count >= _config.RateLimitMaxRequestsPerWindow)
            {
                return false;
            }
            queue.Enqueue(now);
            return true;
        }
    }

    private string ComputeSignature(string tokenId, Guid outletId, Guid tableId)
    {
        using var hmac = new HMACSHA256(_qrSigningKey);
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{tokenId}|{outletId}|{tableId}")));
    }

    private void SeedDefaultDemoMenu()
    {
        var paneerId = Guid.Parse("11111111-1111-7111-8111-111111111101");
        _catalog[paneerId] = new GuestMenuCatalogItem(
            paneerId,
            "Smoked Paneer Tikka",
            34500,
            "VEG",
            ["CONTAINS_DAIRY", "CASHEW_TRACES"],
            $"FSSAI {_config.FssaiNumber}",
            "/media/paneer-tikka/card_400.webp",
            "/media/paneer-tikka/hero_1080.webp",
            true);
    }
}
