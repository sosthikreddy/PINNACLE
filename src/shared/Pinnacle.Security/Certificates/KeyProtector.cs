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

using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Pinnacle.Security.Certificates;

public interface IKeyProtector
{
    byte[] Protect(byte[] plaintext, string purpose);
    byte[] Unprotect(byte[] protectedBytes, string purpose);
}

[SupportedOSPlatform("windows")]
public sealed class DpapiKeyProtector : IKeyProtector
{
    public byte[] Protect(byte[] plaintext, string purpose)
    {
        var entropy = SHA256.HashData(Encoding.UTF8.GetBytes($"PINNACLE::{purpose}"));
        return ProtectedData.Protect(plaintext, entropy, DataProtectionScope.CurrentUser);
    }

    public byte[] Unprotect(byte[] protectedBytes, string purpose)
    {
        var entropy = SHA256.HashData(Encoding.UTF8.GetBytes($"PINNACLE::{purpose}"));
        return ProtectedData.Unprotect(protectedBytes, entropy, DataProtectionScope.CurrentUser);
    }
}

/// <summary>
/// Cross-platform AES-256-GCM enclave protector for non-Windows CI or isolated unit testing.
/// </summary>
public sealed class AesGcmKeyProtector : IKeyProtector
{
    private readonly byte[] _masterKey32;

    public AesGcmKeyProtector(byte[] masterKey32)
    {
        if (masterKey32 is null || masterKey32.Length != 32)
        {
            throw new ArgumentException("Master key must be 32 bytes.", nameof(masterKey32));
        }

        _masterKey32 = masterKey32.ToArray();
    }

    public byte[] Protect(byte[] plaintext, string purpose)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        var aad = Encoding.UTF8.GetBytes(purpose);
        using var aes = new AesGcm(_masterKey32, 16);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);

        var output = new byte[12 + 16 + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, output, 0, 12);
        Buffer.BlockCopy(tag, 0, output, 12, 16);
        Buffer.BlockCopy(ciphertext, 0, output, 28, ciphertext.Length);
        return output;
    }

    public byte[] Unprotect(byte[] protectedBytes, string purpose)
    {
        if (protectedBytes.Length < 28)
        {
            throw new CryptographicException("Protected payload too short.");
        }

        var nonce = protectedBytes.AsSpan(0, 12);
        var tag = protectedBytes.AsSpan(12, 16);
        var ciphertext = protectedBytes.AsSpan(28);
        var plaintext = new byte[ciphertext.Length];
        var aad = Encoding.UTF8.GetBytes(purpose);
        using var aes = new AesGcm(_masterKey32, 16);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
        return plaintext;
    }
}

/// <summary>
/// Platform-appropriate persistent master key protector factory:
/// Windows uses DPAPI (CurrentUser); Linux/Docker uses a persistent 256-bit key file with 0600 permissions or explicit secret mount.
/// </summary>
public static class PersistentKeyProtectorFactory
{
    public static IKeyProtector CreateForStore(
        string storeDirectory,
        byte[]? explicitMasterKey32 = null,
        bool preferDpapiOnWindows = true)
    {
        if (explicitMasterKey32 is { Length: >= 32 })
        {
            return new AesGcmKeyProtector(explicitMasterKey32[..32]);
        }

        if (preferDpapiOnWindows && OperatingSystem.IsWindows())
        {
            return new DpapiKeyProtector();
        }

        var envKeyB64 = Environment.GetEnvironmentVariable("PINNACLE_CA_MASTER_KEY_B64");
        if (!string.IsNullOrWhiteSpace(envKeyB64))
        {
            var raw = Convert.FromBase64String(envKeyB64.Trim());
            if (raw.Length < 32)
            {
                throw new CryptographicException("PINNACLE_CA_MASTER_KEY_B64 must decode to at least 32 bytes.");
            }
            return new AesGcmKeyProtector(raw[..32]);
        }

        var keyFilePath = Environment.GetEnvironmentVariable("PINNACLE_CA_MASTER_KEY_FILE");
        if (string.IsNullOrWhiteSpace(keyFilePath))
        {
            if (string.IsNullOrWhiteSpace(storeDirectory))
            {
                throw new ArgumentException("Persistent key storeDirectory is required when using file-backed master keys.", nameof(storeDirectory));
            }
            Directory.CreateDirectory(storeDirectory);
            keyFilePath = Path.Combine(storeDirectory, "ca-master.key");
        }
        else
        {
            var parent = Path.GetDirectoryName(keyFilePath);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                Directory.CreateDirectory(parent);
            }
        }

        byte[] masterKey;
        if (File.Exists(keyFilePath))
        {
            masterKey = File.ReadAllBytes(keyFilePath);
            if (masterKey.Length != 32)
            {
                throw new CryptographicException($"Corrupt CA master key length ({masterKey.Length}) at {keyFilePath}.");
            }
        }
        else
        {
            masterKey = RandomNumberGenerator.GetBytes(32);
            var tmp = $"{keyFilePath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(tmp, masterKey);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            File.Move(tmp, keyFilePath, overwrite: true);
        }

        return new AesGcmKeyProtector(masterKey);
    }
}
