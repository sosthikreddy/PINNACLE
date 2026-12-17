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

namespace Pinnacle.Security.Backups;

public sealed record RecoveryKit(IReadOnlyList<string> Phrase24Words, byte[] MasterSecret32);

public sealed record ShamirShare(byte Index, int Threshold, byte[] Data);

/// <summary>
/// Generates and verifies 24-word checksummed 256-bit recovery phrases with onboarding word challenges.
/// </summary>
public static class RecoveryKitManager
{
    private static readonly string[] WordList = BuildWordList();
    private static readonly Dictionary<string, int> WordIndexMap = BuildWordIndexMap(WordList);

    public static RecoveryKit Generate()
    {
        var masterSecret = RandomNumberGenerator.GetBytes(32);
        var checksum = SHA256.HashData(masterSecret)[0];

        var payload = new byte[33];
        Buffer.BlockCopy(masterSecret, 0, payload, 0, 32);
        payload[32] = checksum;

        var words = new string[24];
        for (int i = 0; i < 24; i++)
        {
            int bitStart = i * 11;
            int idx = Read11Bits(payload, bitStart);
            words[i] = WordList[idx];
        }

        return new RecoveryKit(words, masterSecret);
    }

    public static byte[] DecodeAndVerify24Words(IReadOnlyList<string> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        if (words.Count != 24)
        {
            throw new CryptographicException("Recovery phrase must contain exactly 24 words.");
        }

        var payload = new byte[33];
        for (int i = 0; i < 24; i++)
        {
            var normalized = (words[i] ?? string.Empty).Trim().ToLowerInvariant();
            if (!WordIndexMap.TryGetValue(normalized, out int idx))
            {
                throw new CryptographicException($"Invalid recovery word at position {i + 1}.");
            }
            Write11Bits(payload, i * 11, idx);
        }

        var secret = new byte[32];
        Buffer.BlockCopy(payload, 0, secret, 0, 32);
        var expectedChecksum = SHA256.HashData(secret)[0];
        if (payload[32] != expectedChecksum)
        {
            throw new CryptographicException("Recovery phrase checksum verification failed.");
        }

        return secret;
    }

    public static bool VerifyOnboardingChallenge(
        IReadOnlyList<string> words,
        IReadOnlyDictionary<int, string> challengeOneBasedPositions)
    {
        if (words is null || words.Count != 24 || challengeOneBasedPositions is null || challengeOneBasedPositions.Count == 0)
        {
            return false;
        }

        try
        {
            _ = DecodeAndVerify24Words(words);
        }
        catch (CryptographicException)
        {
            return false;
        }

        foreach (var kvp in challengeOneBasedPositions)
        {
            if (kvp.Key < 1 || kvp.Key > words.Count)
            {
                return false;
            }

            var expected = words[kvp.Key - 1].Trim();
            var actual = (kvp.Value ?? string.Empty).Trim();
            if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static int Read11Bits(byte[] data, int bitStart)
    {
        int value = 0;
        for (int b = 0; b < 11; b++)
        {
            int pos = bitStart + b;
            int byteIdx = pos >> 3;
            int bitIdx = 7 - (pos & 7);
            int bit = (data[byteIdx] >> bitIdx) & 1;
            value = (value << 1) | bit;
        }
        return value;
    }

    private static void Write11Bits(byte[] data, int bitStart, int value)
    {
        for (int b = 0; b < 11; b++)
        {
            int pos = bitStart + b;
            int byteIdx = pos >> 3;
            int bitIdx = 7 - (pos & 7);
            int bit = (value >> (10 - b)) & 1;
            if (bit == 1)
            {
                data[byteIdx] |= (byte)(1 << bitIdx);
            }
        }
    }

    private static string[] BuildWordList()
    {
        string[] onsets = ["ba", "be", "bi", "bo", "bu", "ca", "ce", "ci", "co", "da", "de", "di", "do", "fa", "fe", "fi"];
        string[] middles = ["la", "le", "li", "lo", "ma", "me", "mi", "mo", "na", "ne", "ni", "no", "ra", "re", "ri", "ro"];
        string[] codas = ["bel", "cor", "dan", "fer", "gar", "kel", "len", "mar"];

        var list = new string[2048];
        int idx = 0;
        for (int i = 0; i < onsets.Length; i++)
        {
            for (int j = 0; j < middles.Length; j++)
            {
                for (int k = 0; k < codas.Length; k++)
                {
                    list[idx++] = onsets[i] + middles[j] + codas[k];
                }
            }
        }
        return list;
    }

    private static Dictionary<string, int> BuildWordIndexMap(string[] words)
    {
        var map = new Dictionary<string, int>(words.Length, StringComparer.Ordinal);
        for (int i = 0; i < words.Length; i++)
        {
            map[words[i]] = i;
        }
        return map;
    }
}

/// <summary>
/// Threshold Shamir Secret Sharing over GF(256) with AES polynomial 0x11B.
/// </summary>
public static class ShamirSecretSharing
{
    private static readonly byte[] ExpTable = new byte[512];
    private static readonly byte[] LogTable = new byte[256];

    static ShamirSecretSharing()
    {
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            ExpTable[i] = (byte)x;
            ExpTable[i + 255] = (byte)x;
            LogTable[x] = (byte)i;
            x <<= 1;
            if ((x & 0x100) != 0)
            {
                x ^= 0x11D;
            }
        }
    }

    public static IReadOnlyList<ShamirShare> Split(byte[] secret, int threshold, int totalShares)
    {
        ArgumentNullException.ThrowIfNull(secret);
        if (secret.Length == 0)
        {
            throw new ArgumentException("Secret cannot be empty.", nameof(secret));
        }
        if (threshold < 2 || totalShares < threshold || totalShares > 255)
        {
            throw new ArgumentOutOfRangeException(nameof(threshold), "Requires 2 <= threshold <= totalShares <= 255.");
        }

        var shareBuffers = new byte[totalShares][];
        for (int s = 0; s < totalShares; s++)
        {
            shareBuffers[s] = new byte[secret.Length];
        }

        var coeffs = new byte[threshold];
        for (int byteIdx = 0; byteIdx < secret.Length; byteIdx++)
        {
            coeffs[0] = secret[byteIdx];
            RandomNumberGenerator.Fill(coeffs.AsSpan(1));

            for (int s = 0; s < totalShares; s++)
            {
                byte x = (byte)(s + 1);
                byte y = 0;
                for (int deg = threshold - 1; deg >= 0; deg--)
                {
                    y = (byte)(GfMul(y, x) ^ coeffs[deg]);
                }
                shareBuffers[s][byteIdx] = y;
            }
        }

        var result = new List<ShamirShare>(totalShares);
        for (int s = 0; s < totalShares; s++)
        {
            result.Add(new ShamirShare((byte)(s + 1), threshold, shareBuffers[s]));
        }
        return result;
    }

    public static byte[] Reconstruct(IReadOnlyList<ShamirShare> shares)
    {
        if (shares is null || shares.Count == 0)
        {
            throw new CryptographicException("At least two Shamir shares are required.");
        }

        var distinct = shares
            .Where(s => s is not null && s.Index > 0)
            .DistinctBy(s => s.Index)
            .ToList();

        int requiredThreshold = Math.Max(2, distinct.FirstOrDefault()?.Threshold ?? 2);
        if (distinct.Count < requiredThreshold)
        {
            throw new CryptographicException($"Insufficient Shamir shares: received {distinct.Count}, threshold requires {requiredThreshold}.");
        }

        int len = distinct[0].Data.Length;
        if (len == 0 || distinct.Any(s => s.Data.Length != len || s.Threshold != requiredThreshold))
        {
            throw new CryptographicException("Mismatched Shamir share lengths or thresholds.");
        }

        var k = requiredThreshold;
        var subset = distinct.Take(k).ToList();
        var secret = new byte[len];

        for (int byteIdx = 0; byteIdx < len; byteIdx++)
        {
            byte acc = 0;
            for (int i = 0; i < k; i++)
            {
                byte xi = subset[i].Index;
                byte yi = subset[i].Data[byteIdx];
                byte num = 1;
                byte den = 1;
                for (int j = 0; j < k; j++)
                {
                    if (i == j) continue;
                    byte xj = subset[j].Index;
                    num = GfMul(num, xj);
                    den = GfMul(den, (byte)(xi ^ xj));
                }

                byte lagrange = GfDiv(num, den);
                acc ^= GfMul(yi, lagrange);
            }
            secret[byteIdx] = acc;
        }

        return secret;
    }

    private static byte GfMul(byte a, byte b)
    {
        if (a == 0 || b == 0) return 0;
        return ExpTable[LogTable[a] + LogTable[b]];
    }

    private static byte GfDiv(byte a, byte b)
    {
        if (b == 0) throw new CryptographicException("GF(256) division by zero.");
        if (a == 0) return 0;
        int diff = LogTable[a] - LogTable[b];
        if (diff < 0) diff += 255;
        return ExpTable[diff];
    }
}
