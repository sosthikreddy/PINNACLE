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

package com.pinnacle.core.database

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import java.io.File
import java.nio.charset.StandardCharsets
import java.security.KeyStore
import java.security.SecureRandom
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * Guards encrypted offline caches against accidentally persisting Tier 1 customer PII.
 */
object OfflineCachePiiSanitizer {
    private val forbiddenFieldRegex = Regex(
        "(?i)(customer_name|customer_phone|customer_email|customer_address|mobile_number|phone_number|email_address|gstin_personal|credit_card|cvv)"
    )

    fun assertZeroTier1Pii(payload: String) {
        val match = forbiddenFieldRegex.find(payload)
        if (match != null) {
            throw SecurityException("PII_BOUNDARY_VIOLATION: Offline cache refuses Tier 1 PII field '${match.value}'.")
        }
    }
}

/**
 * Authenticated AES-256-GCM envelope for wrapping SQLCipher keys and offline disk snapshots.
 */
object AesGcmPayloadCipher {
    private const val GCM_TAG_BITS = 128
    private const val NONCE_BYTES = 12
    private val random = SecureRandom()

    fun generateKeyBytes(): ByteArray = ByteArray(32).also { random.nextBytes(it) }

    fun encrypt(keyBytes: ByteArray, plaintext: ByteArray, aad: ByteArray = ByteArray(0)): ByteArray {
        require(keyBytes.size == 32) { "AES-256 key must be 32 bytes." }
        val nonce = ByteArray(NONCE_BYTES).also { random.nextBytes(it) }
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, SecretKeySpec(keyBytes, "AES"), GCMParameterSpec(GCM_TAG_BITS, nonce))
        if (aad.isNotEmpty()) cipher.updateAAD(aad)
        val ciphertext = cipher.doFinal(plaintext)
        return nonce + ciphertext
    }

    fun decrypt(keyBytes: ByteArray, blob: ByteArray, aad: ByteArray = ByteArray(0)): ByteArray {
        require(keyBytes.size == 32) { "AES-256 key must be 32 bytes." }
        require(blob.size > NONCE_BYTES + 16) { "Corrupted encrypted blob." }
        val nonce = blob.copyOfRange(0, NONCE_BYTES)
        val ciphertext = blob.copyOfRange(NONCE_BYTES, blob.size)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE, SecretKeySpec(keyBytes, "AES"), GCMParameterSpec(GCM_TAG_BITS, nonce))
        if (aad.isNotEmpty()) cipher.updateAAD(aad)
        return cipher.doFinal(ciphertext)
    }
}

/**
 * Provisions and protects the random 256-bit SQLCipher database passphrase inside AndroidKeyStore.
 */
object SqlCipherKeyVault {
    private const val KEYSTORE_PROVIDER = "AndroidKeyStore"
    private const val MASTER_ALIAS = "pinnacle_sqlcipher_master_key_v1"
    private const val PREFS_FILE = "pinnacle_key_vault_prefs"
    private const val PREF_WRAPPED_DB_KEY = "wrapped_db_passphrase_b64"
    private const val PREF_WRAPPED_IV = "wrapped_db_iv_b64"

    fun getOrCreateDatabasePassphrase(context: Context): ByteArray {
        val prefs = context.getSharedPreferences(PREFS_FILE, Context.MODE_PRIVATE)
        val masterKey = getOrCreateMasterKey()
        val wrappedB64 = prefs.getString(PREF_WRAPPED_DB_KEY, null)
        val ivB64 = prefs.getString(PREF_WRAPPED_IV, null)

        if (wrappedB64 != null && ivB64 != null) {
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(
                Cipher.DECRYPT_MODE,
                masterKey,
                GCMParameterSpec(128, Base64.decode(ivB64, Base64.NO_WRAP))
            )
            return cipher.doFinal(Base64.decode(wrappedB64, Base64.NO_WRAP))
        }

        val rawPassphrase = AesGcmPayloadCipher.generateKeyBytes()
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, masterKey)
        val wrapped = cipher.doFinal(rawPassphrase)
        prefs.edit()
            .putString(PREF_WRAPPED_DB_KEY, Base64.encodeToString(wrapped, Base64.NO_WRAP))
            .putString(PREF_WRAPPED_IV, Base64.encodeToString(cipher.iv, Base64.NO_WRAP))
            .apply()
        return rawPassphrase
    }

    private fun getOrCreateMasterKey(): SecretKey {
        val ks = KeyStore.getInstance(KEYSTORE_PROVIDER).apply { load(null) }
        (ks.getKey(MASTER_ALIAS, null) as? SecretKey)?.let { return it }

        val keyGen = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, KEYSTORE_PROVIDER)
        val spec = KeyGenParameterSpec.Builder(
            MASTER_ALIAS,
            KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT
        )
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
            .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
            .setKeySize(256)
            .build()
        keyGen.init(spec)
        return keyGen.generateKey()
    }

    fun writeEncryptedOfflineSnapshot(targetFile: File, keyBytes: ByteArray, jsonPayload: String) {
        OfflineCachePiiSanitizer.assertZeroTier1Pii(jsonPayload)
        val sealed = AesGcmPayloadCipher.encrypt(
            keyBytes,
            jsonPayload.toByteArray(StandardCharsets.UTF_8),
            "pinnacle-offline-cache".toByteArray(StandardCharsets.UTF_8)
        )
        targetFile.parentFile?.mkdirs()
        targetFile.writeBytes(sealed)
    }
}
