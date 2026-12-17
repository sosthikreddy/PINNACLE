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
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;

namespace Pinnacle.Security.Backups;

public sealed record BackupManifestEntry(string RelativePath, long ByteLength, string Sha256Hex);

public sealed record BackupManifest(
    Guid BackupId,
    Guid TenantId,
    Guid OutletId,
    DateTimeOffset CreatedAtUtc,
    IReadOnlyList<BackupManifestEntry> Entries);

public sealed record BackupArtifactInput(string RelativePath, byte[] Content);

public sealed record DecryptedBackupArchive(
    BackupManifest Manifest,
    IReadOnlyDictionary<string, byte[]> Artifacts);

/// <summary>
/// Encrypts and authenticates outlet backups using Argon2id KDF + AES-256-GCM + per-artifact SHA-256 manifests.
/// </summary>
public static class EncryptedBackupArchive
{
    private static readonly byte[] MagicHeader = Encoding.ASCII.GetBytes("PNCBKP01");
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private sealed record EncryptedPayloadEnvelope(
        BackupManifest Manifest,
        Dictionary<string, string> Base64Artifacts);

    public static BackupManifest CreateEncryptedBackup(
        string outputPath,
        Guid tenantId,
        Guid outletId,
        IReadOnlyList<BackupArtifactInput> artifacts,
        byte[] recoverySecret32)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(artifacts);
        ValidateSecret(recoverySecret32);

        var entries = new List<BackupManifestEntry>(artifacts.Count);
        var map = new Dictionary<string, string>(artifacts.Count, StringComparer.Ordinal);
        foreach (var art in artifacts)
        {
            var rel = art.RelativePath.Replace('\\', '/').TrimStart('/');
            var sha = Convert.ToHexString(SHA256.HashData(art.Content));
            entries.Add(new BackupManifestEntry(rel, art.Content.LongLength, sha));
            map[rel] = Convert.ToBase64String(art.Content);
        }

        var manifest = new BackupManifest(
            Guid.NewGuid(),
            tenantId,
            outletId,
            DateTimeOffset.UtcNow,
            entries);

        var envelope = new EncryptedPayloadEnvelope(manifest, map);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOpts);

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var derivedKey = DeriveArgon2idKey(recoverySecret32, salt);

        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSize];
        using (var aes = new AesGcm(derivedKey, TagSize))
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag, MagicHeader);
        }

        CryptographicOperations.ZeroMemory(derivedKey);
        CryptographicOperations.ZeroMemory(plaintext);

        var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using var fs = File.Create(outputPath);
        fs.Write(MagicHeader);
        fs.Write(salt);
        fs.Write(nonce);
        fs.Write(tag);
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lenBuf, ciphertext.Length);
        fs.Write(lenBuf);
        fs.Write(ciphertext);

        return manifest;
    }

    public static DecryptedBackupArchive DecryptAndVerifyBackup(string archivePath, byte[] recoverySecret32)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ValidateSecret(recoverySecret32);

        var raw = File.ReadAllBytes(archivePath);
        int headerLen = MagicHeader.Length + SaltSize + NonceSize + TagSize + 4;
        if (raw.Length < headerLen || !raw.AsSpan(0, MagicHeader.Length).SequenceEqual(MagicHeader))
        {
            throw new CryptographicException("Invalid PINNACLE encrypted backup archive header.");
        }

        int offset = MagicHeader.Length;
        var salt = raw.AsSpan(offset, SaltSize).ToArray();
        offset += SaltSize;
        var nonce = raw.AsSpan(offset, NonceSize);
        offset += NonceSize;
        var tag = raw.AsSpan(offset, TagSize);
        offset += TagSize;
        int cipherLen = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset, 4));
        offset += 4;

        if (cipherLen < 0 || offset + cipherLen != raw.Length)
        {
            throw new CryptographicException("Corrupted encrypted backup payload length.");
        }

        var ciphertext = raw.AsSpan(offset, cipherLen);
        var derivedKey = DeriveArgon2idKey(recoverySecret32, salt);
        var plaintext = new byte[cipherLen];

        try
        {
            using var aes = new AesGcm(derivedKey, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, MagicHeader);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(derivedKey);
        }

        EncryptedPayloadEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<EncryptedPayloadEnvelope>(plaintext, JsonOpts);
        }
        catch (JsonException ex)
        {
            throw new CryptographicException("Backup payload JSON deserialization failed.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }

        if (envelope?.Manifest is null || envelope.Base64Artifacts is null)
        {
            throw new CryptographicException("Missing backup manifest or artifact payload.");
        }

        var verifiedArtifacts = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in envelope.Manifest.Entries)
        {
            if (!envelope.Base64Artifacts.TryGetValue(entry.RelativePath, out var b64))
            {
                throw new CryptographicException($"Backup artifact missing from payload: {entry.RelativePath}");
            }

            var bytes = Convert.FromBase64String(b64);
            var actualSha = Convert.ToHexString(SHA256.HashData(bytes));
            if (bytes.LongLength != entry.ByteLength ||
                !string.Equals(actualSha, entry.Sha256Hex, StringComparison.OrdinalIgnoreCase))
            {
                throw new CryptographicException($"SHA-256 verification failed for artifact: {entry.RelativePath}");
            }

            verifiedArtifacts[entry.RelativePath] = bytes;
        }

        return new DecryptedBackupArchive(envelope.Manifest, verifiedArtifacts);
    }

    private static byte[] DeriveArgon2idKey(byte[] secret, byte[] salt)
    {
        var parameters = new Argon2Parameters.Builder(Argon2Parameters.Argon2id)
            .WithSalt(salt)
            .WithIterations(2)
            .WithMemoryAsKB(32768)
            .WithParallelism(2)
            .Build();

        var gen = new Argon2BytesGenerator();
        gen.Init(parameters);
        var key = new byte[32];
        gen.GenerateBytes(secret, key);
        return key;
    }

    private static void ValidateSecret(byte[] secret)
    {
        if (secret is null || secret.Length != 32)
        {
            throw new CryptographicException("Backup recovery secret must be exactly 32 bytes.");
        }
    }
}
