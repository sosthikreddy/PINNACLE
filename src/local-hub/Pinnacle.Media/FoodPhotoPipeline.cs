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
using Pinnacle.Domain.Security;
using SkiaSharp;

namespace Pinnacle.Media;

public sealed class MediaValidationException : Exception
{
    public string ErrorCode { get; }
    public MediaValidationException(string errorCode, string message) : base(message) => ErrorCode = errorCode;
}

public enum FoodPhotoProfile
{
    Thumb128,
    Card400,
    Hero1080,
    AggregatorSquare1200
}

public sealed record TranscodedRendition(
    FoodPhotoProfile Profile,
    string ProfileKey,
    string ContentType,
    int Width,
    int Height,
    byte[] Bytes,
    string Sha256Hex);

public sealed record ProcessedFoodPhotoSet(
    Guid MediaId,
    string ETagSha256,
    IReadOnlyDictionary<FoodPhotoProfile, TranscodedRendition> Renditions);

public sealed record MediaFetchResult(
    bool NotModified,
    string ETagSha256,
    string ContentType,
    byte[] Content);

/// <summary>
/// Sanitizes uploaded food photos (magic-byte check, polyglot rejection, 100% EXIF/IPTC/XMP/GPS strip)
/// and transcodes locally into 4 deterministic profiles with focal-point crop and SHA-256 ETag caching.
/// </summary>
public sealed class FoodPhotoPipeline
{
    public const int MaxUploadBytes = 10 * 1024 * 1024;
    public const int MaxDimensionPx = 8000;

    private static readonly string[] ForbiddenPolyglotMarkers =
    {
        "<svg", "<?xml", "<html", "<!doctype", "<script", "<?php", "javascript:"
    };

    public static ProcessedFoodPhotoSet ProcessAndSanitize(
        byte[] rawBytes,
        float focalX = 0.5f,
        float focalY = 0.5f,
        Guid? mediaId = null)
    {
        if (rawBytes is null || rawBytes.Length < 12)
        {
            throw new MediaValidationException("EMPTY_OR_CORRUPT_IMAGE", "Uploaded image payload is empty or too short.");
        }

        if (rawBytes.Length > MaxUploadBytes)
        {
            throw new MediaValidationException("IMAGE_TOO_LARGE", $"Uploaded image exceeds {MaxUploadBytes} byte limit.");
        }

        ValidateMagicBytesAndRejectPolyglots(rawBytes);

        focalX = Math.Clamp(focalX, 0f, 1f);
        focalY = Math.Clamp(focalY, 0f, 1f);

        using var inputStream = new SKMemoryStream(rawBytes);
        using var codec = SKCodec.Create(inputStream)
            ?? throw new MediaValidationException("UNDECODABLE_IMAGE", "Uploaded file is not a valid JPEG, PNG, or WebP raster image.");

        if (codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp))
        {
            throw new MediaValidationException("UNSUPPORTED_IMAGE_FORMAT", "Only JPEG, PNG, and WebP images are permitted.");
        }

        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0 || info.Width > MaxDimensionPx || info.Height > MaxDimensionPx)
        {
            throw new MediaValidationException("IMAGE_DIMENSIONS_OUT_OF_RANGE", $"Image dimensions must be within 1..{MaxDimensionPx}px.");
        }

        // Decode raw RGBA pixels ONLY — discards 100% of EXIF, IPTC, XMP, GPS, and trailing polyglot bytes.
        var decodeInfo = new SKImageInfo(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var decoded = SKBitmap.Decode(codec, decodeInfo)
            ?? throw new MediaValidationException("PIXEL_DECODE_FAILED", "Failed to decode raster pixels.");

        using var oriented = ApplyOrientationAndDetachMetadata(decoded, codec.EncodedOrigin);

        var id = mediaId ?? UuidV7.NewGuid();
        var renditions = new Dictionary<FoodPhotoProfile, TranscodedRendition>
        {
            [FoodPhotoProfile.Thumb128] = TranscodeProfile(oriented, FoodPhotoProfile.Thumb128, "thumb_128", 128, 128, SKEncodedImageFormat.Webp, "image/webp", initialQuality: 78, maxBytes: 18 * 1024, focalX, focalY),
            [FoodPhotoProfile.Card400] = TranscodeProfile(oriented, FoodPhotoProfile.Card400, "card_400", 400, 300, SKEncodedImageFormat.Webp, "image/webp", initialQuality: 82, maxBytes: 55 * 1024, focalX, focalY),
            [FoodPhotoProfile.Hero1080] = TranscodeProfile(oriented, FoodPhotoProfile.Hero1080, "hero_1080", 1080, 720, SKEncodedImageFormat.Webp, "image/webp", initialQuality: 85, maxBytes: 180 * 1024, focalX, focalY),
            [FoodPhotoProfile.AggregatorSquare1200] = TranscodeProfile(oriented, FoodPhotoProfile.AggregatorSquare1200, "aggregator_square_1200", 1200, 1200, SKEncodedImageFormat.Jpeg, "image/jpeg", initialQuality: 88, maxBytes: 1500 * 1024, focalX, focalY)
        };

        var combinedSha = ComputeCombinedETag(renditions.Values);
        return new ProcessedFoodPhotoSet(id, combinedSha, renditions);
    }

    private static void ValidateMagicBytesAndRejectPolyglots(byte[] bytes)
    {
        var isJpeg = bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;
        var isPng = bytes.Length >= 8 &&
                    bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
                    bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A;
        var isWebp = bytes.Length >= 12 &&
                     bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
                     bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P';

        if (!isJpeg && !isPng && !isWebp)
        {
            throw new MediaValidationException("INVALID_MAGIC_BYTES", "Rejected file: magic bytes must strictly match JPEG, PNG, or WebP.");
        }

        // Scan raw payload for embedded HTML/SVG/script polyglot tags
        var ascii = Encoding.ASCII.GetString(bytes).ToLowerInvariant();
        foreach (var marker in ForbiddenPolyglotMarkers)
        {
            if (ascii.Contains(marker, StringComparison.Ordinal))
            {
                throw new MediaValidationException("POLYGLOT_PAYLOAD_REJECTED", $"Rejected polyglot image containing forbidden marker '{marker}'.");
            }
        }
    }

    private static SKBitmap ApplyOrientationAndDetachMetadata(SKBitmap src, SKEncodedOrigin origin)
    {
        var swapAxes = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var w = swapAxes ? src.Height : src.Width;
        var h = swapAxes ? src.Width : src.Height;

        var clean = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(clean);
        canvas.Clear(SKColors.White);

        switch (origin)
        {
            case SKEncodedOrigin.BottomRight:
                canvas.RotateDegrees(180, w / 2f, h / 2f);
                break;
            case SKEncodedOrigin.RightTop:
                canvas.Translate(w, 0);
                canvas.RotateDegrees(90);
                break;
            case SKEncodedOrigin.LeftBottom:
                canvas.Translate(0, h);
                canvas.RotateDegrees(270);
                break;
        }

        canvas.DrawBitmap(src, 0, 0);
        canvas.Flush();
        return clean;
    }

    private static TranscodedRendition TranscodeProfile(
        SKBitmap source,
        FoodPhotoProfile profile,
        string profileKey,
        int targetW,
        int targetH,
        SKEncodedImageFormat format,
        string contentType,
        int initialQuality,
        int maxBytes,
        float focalX,
        float focalY)
    {
        var srcRatio = (float)source.Width / source.Height;
        var dstRatio = (float)targetW / targetH;

        float cropW, cropH;
        if (srcRatio > dstRatio)
        {
            cropH = source.Height;
            cropW = cropH * dstRatio;
        }
        else
        {
            cropW = source.Width;
            cropH = cropW / dstRatio;
        }

        var left = Math.Clamp((source.Width - cropW) * focalX, 0f, source.Width - cropW);
        var top = Math.Clamp((source.Height - cropH) * focalY, 0f, source.Height - cropH);
        var srcRect = new SKRect(left, top, left + cropW, top + cropH);
        var dstRect = new SKRect(0, 0, targetW, targetH);

        using var targetBmp = new SKBitmap(targetW, targetH, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(targetBmp))
        {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High };
            canvas.DrawBitmap(source, srcRect, dstRect, paint);
            canvas.Flush();
        }

        using var image = SKImage.FromBitmap(targetBmp);
        byte[] encodedBytes = Array.Empty<byte>();
        for (var q = initialQuality; q >= 35; q -= 8)
        {
            using var data = image.Encode(format, q);
            encodedBytes = data.ToArray();
            if (encodedBytes.Length <= maxBytes)
            {
                break;
            }
        }

        var shaHex = Convert.ToHexString(SHA256.HashData(encodedBytes)).ToLowerInvariant();
        return new TranscodedRendition(profile, profileKey, contentType, targetW, targetH, encodedBytes, shaHex);
    }

    private static string ComputeCombinedETag(IEnumerable<TranscodedRendition> renditions)
    {
        var concat = string.Join("|", renditions.OrderBy(r => r.ProfileKey, StringComparer.Ordinal).Select(r => r.Sha256Hex));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(concat))).ToLowerInvariant();
    }
}

/// <summary>
/// Stores sanitized food photo renditions safely under an outlet media root with SHA-256 ETag 304 support.
/// </summary>
public sealed class MediaStorageService
{
    private readonly string _mediaRootDir;
    private readonly Dictionary<Guid, ProcessedFoodPhotoSet> _index = new();

    public MediaStorageService(string mediaRootDir)
    {
        _mediaRootDir = Path.GetFullPath(mediaRootDir);
        Directory.CreateDirectory(_mediaRootDir);
    }

    public ProcessedFoodPhotoSet SavePhoto(byte[] rawBytes, float focalX = 0.5f, float focalY = 0.5f)
    {
        var processed = FoodPhotoPipeline.ProcessAndSanitize(rawBytes, focalX, focalY);
        var itemDir = Path.Combine(_mediaRootDir, processed.MediaId.ToString("N"));
        Directory.CreateDirectory(itemDir);

        foreach (var r in processed.Renditions.Values)
        {
            var ext = r.ContentType == "image/jpeg" ? "jpg" : "webp";
            var path = Path.Combine(itemDir, $"{r.ProfileKey}.{ext}");
            File.WriteAllBytes(path, r.Bytes);
        }

        _index[processed.MediaId] = processed;
        return processed;
    }

    public MediaFetchResult? GetRendition(Guid mediaId, FoodPhotoProfile profile, string? ifNoneMatchETag = null)
    {
        if (!_index.TryGetValue(mediaId, out var set) || !set.Renditions.TryGetValue(profile, out var rendition))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(ifNoneMatchETag) &&
            string.Equals(ifNoneMatchETag.Trim('"'), rendition.Sha256Hex, StringComparison.OrdinalIgnoreCase))
        {
            return new MediaFetchResult(NotModified: true, rendition.Sha256Hex, rendition.ContentType, Array.Empty<byte>());
        }

        return new MediaFetchResult(NotModified: false, rendition.Sha256Hex, rendition.ContentType, rendition.Bytes);
    }
}
