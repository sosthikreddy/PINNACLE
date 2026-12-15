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

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Pinnacle.Security.Licensing;

public sealed record MonotonicClockCheck(bool IsValid, string? ViolationCode);

public interface IMonotonicClockStore
{
    string? ReadAuthenticatedRecord();
    void WriteAuthenticatedRecord(string record);
}

public sealed class InMemoryMonotonicClockStore : IMonotonicClockStore
{
    private string? _record;
    public string? ReadAuthenticatedRecord() => _record;
    public void WriteAuthenticatedRecord(string record) => _record = record;
}

public sealed class FileMonotonicClockStore : IMonotonicClockStore
{
    private readonly string _filePath;
    public FileMonotonicClockStore(string filePath) => _filePath = filePath;

    public string? ReadAuthenticatedRecord() =>
        File.Exists(_filePath) ? File.ReadAllText(_filePath, Encoding.UTF8) : null;

    public void WriteAuthenticatedRecord(string record)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }
        File.WriteAllText(_filePath, record, Encoding.UTF8);
    }
}

/// <summary>
/// Detects OS clock-rollback piracy and watermark file tampering using HMAC-SHA256 authenticated high-watermarks.
/// </summary>
public sealed class MonotonicClockGuard
{
    private readonly IMonotonicClockStore _store;
    private readonly byte[] _hmacKey;
    private readonly TimeSpan _allowedJitter;

    public MonotonicClockGuard(IMonotonicClockStore store, byte[] hmacKey32, TimeSpan? allowedJitter = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (hmacKey32 is null || hmacKey32.Length < 32)
        {
            throw new ArgumentException("HMAC key must be at least 32 bytes.", nameof(hmacKey32));
        }

        _store = store;
        _hmacKey = hmacKey32.ToArray();
        _allowedJitter = allowedJitter ?? TimeSpan.FromSeconds(5);
    }

    public MonotonicClockCheck RecordAndVerify(DateTimeOffset currentUtc)
    {
        var nowTicks = currentUtc.ToUniversalTime().UtcTicks;
        var existing = _store.ReadAuthenticatedRecord();
        if (existing is null)
        {
            Persist(nowTicks, tampered: false);
            return new MonotonicClockCheck(true, null);
        }

        var parts = existing.Split('|');
        if (parts.Length != 3 ||
            !long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxTicks) ||
            !bool.TryParse(parts[1], out var latchedTamper))
        {
            return new MonotonicClockCheck(false, "CLOCK_WATERMARK_TAMPERED");
        }

        var expectedMac = ComputeMac($"{parts[0]}|{parts[1]}");
        if (!CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expectedMac),
            Encoding.ASCII.GetBytes(parts[2])))
        {
            return new MonotonicClockCheck(false, "CLOCK_WATERMARK_TAMPERED");
        }

        if (latchedTamper)
        {
            return new MonotonicClockCheck(false, "CLOCK_ROLLBACK_DETECTED");
        }

        if (nowTicks < maxTicks - _allowedJitter.Ticks)
        {
            Persist(maxTicks, tampered: true);
            return new MonotonicClockCheck(false, "CLOCK_ROLLBACK_DETECTED");
        }

        if (nowTicks > maxTicks)
        {
            Persist(nowTicks, tampered: false);
        }

        return new MonotonicClockCheck(true, null);
    }

    private void Persist(long maxTicks, bool tampered)
    {
        var payload = $"{maxTicks.ToString(CultureInfo.InvariantCulture)}|{tampered.ToString(CultureInfo.InvariantCulture)}";
        var mac = ComputeMac(payload);
        _store.WriteAuthenticatedRecord($"{payload}|{mac}");
    }

    private string ComputeMac(string payload)
    {
        using var hmac = new HMACSHA256(_hmacKey);
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload)));
    }
}
