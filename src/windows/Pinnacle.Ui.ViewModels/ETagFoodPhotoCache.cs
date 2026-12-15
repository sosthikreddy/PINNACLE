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

namespace Pinnacle.Ui.ViewModels;

public sealed record CachedFoodPhotoFetchResult(bool UsedCached304, string ETagSha256, byte[] ImageBytes);

public interface IFoodPhotoTransport
{
    Task<(bool NotModified, string ETagSha256, byte[] Bytes)> FetchAsync(Guid mediaId, string profileKey, string? ifNoneMatchETag, CancellationToken ct = default);
}

/// <summary>
/// Thread-safe ETag food photo cache supporting instant 304 NotModified reuse for WinUI 3 POS & Manager grids.
/// </summary>
public sealed class ETagFoodPhotoCache
{
    private readonly IFoodPhotoTransport _transport;
    private readonly ConcurrentDictionary<(Guid MediaId, string ProfileKey), (string ETag, byte[] Bytes)> _cache = new();

    public int NetworkByteFetchCount { get; private set; }
    public int Cache304HitCount { get; private set; }

    public ETagFoodPhotoCache(IFoodPhotoTransport transport)
    {
        _transport = transport;
    }

    public async Task<CachedFoodPhotoFetchResult> GetOrRefreshAsync(Guid mediaId, string profileKey, CancellationToken ct = default)
    {
        var key = (mediaId, profileKey);
        string? existingEtag = _cache.TryGetValue(key, out var cached) ? cached.ETag : null;

        var (notModified, etag, bytes) = await _transport.FetchAsync(mediaId, profileKey, existingEtag, ct);
        if (notModified && existingEtag is not null)
        {
            Cache304HitCount++;
            return new CachedFoodPhotoFetchResult(UsedCached304: true, existingEtag, cached.Bytes);
        }

        NetworkByteFetchCount++;
        _cache[key] = (etag, bytes);
        return new CachedFoodPhotoFetchResult(UsedCached304: false, etag, bytes);
    }
}
