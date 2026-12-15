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

package com.pinnacle.core.network

import android.os.Build
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.security.keystore.StrongBoxUnavailableException
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.spec.ECGenParameterSpec

/**
 * Provisions non-exportable EC P-256 device mTLS identity keys in hardware StrongBox (API 28+) with TEE fallback.
 */
object StrongBoxKeyProvisioner {
    private const val ANDROID_KEYSTORE = "AndroidKeyStore"

    fun getOrCreateDeviceKeyPair(alias: String): Pair<KeyPair, Boolean> {
        val ks = KeyStore.getInstance(ANDROID_KEYSTORE).apply { load(null) }
        val existingPrivate = ks.getKey(alias, null) as? java.security.PrivateKey
        val existingCert = ks.getCertificate(alias)
        if (existingPrivate != null && existingCert != null) {
            return Pair(KeyPair(existingCert.publicKey, existingPrivate), false)
        }

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            try {
                val kp = generateKeyPair(alias, useStrongBox = true)
                return Pair(kp, true)
            } catch (_: StrongBoxUnavailableException) {
                // Hardware StrongBox absent on this handset; fall back to ARM TrustZone / TEE AndroidKeyStore
            }
        }
        return Pair(generateKeyPair(alias, useStrongBox = false), false)
    }

    private fun generateKeyPair(alias: String, useStrongBox: Boolean): KeyPair {
        val kpg = KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, ANDROID_KEYSTORE)
        val builder = KeyGenParameterSpec.Builder(
            alias,
            KeyProperties.PURPOSE_SIGN or KeyProperties.PURPOSE_VERIFY
        )
            .setAlgorithmParameterSpec(ECGenParameterSpec("secp256r1"))
            .setDigests(KeyProperties.DIGEST_SHA256, KeyProperties.DIGEST_SHA512)

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P && useStrongBox) {
            builder.setIsStrongBoxBacked(true)
        }

        kpg.initialize(builder.build())
        return kpg.generateKeyPair()
    }
}
