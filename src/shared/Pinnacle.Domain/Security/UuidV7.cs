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

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Pinnacle.Domain.Security;

/// <summary>
/// RFC 9562 UUIDv7 generator and strict validator for mutating RPC idempotency keys.
/// </summary>
public static class UuidV7
{
    public static Guid NewGuid(DateTimeOffset? timestampUtc = null)
    {
        var unixMs = (timestampUtc ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);

        Span<byte> tsBytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(tsBytes, unixMs);
        tsBytes.Slice(2, 6).CopyTo(bytes[..6]);

        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x70); // Version 7
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // Variant RFC 4122/9562 (10xx)

        return new Guid(bytes, bigEndian: true);
    }

    public static string NewIdempotencyKey(DateTimeOffset? timestampUtc = null) =>
        NewGuid(timestampUtc).ToString("D");

    public static bool IsValidUuidV7(string? value)
    {
        if (!Guid.TryParseExact(value?.Trim(), "D", out var parsed))
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[16];
        parsed.TryWriteBytes(bytes, bigEndian: true, out _);

        var version = (bytes[6] >> 4) & 0x0F;
        var variant = (bytes[8] >> 6) & 0x03;
        return version == 7 && variant == 2;
    }
}
