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

import java.nio.ByteBuffer
import java.security.SecureRandom
import java.util.UUID

/**
 * Generates RFC 9562 time-ordered UUIDv7 identifiers for Android offline outbox idempotency keys.
 */
object UuidV7 {
    private val random = SecureRandom()

    fun generate(unixEpochMillis: Long = System.currentTimeMillis()): UUID {
        val randomBytes = ByteArray(10)
        random.nextBytes(randomBytes)

        val msb = ((unixEpochMillis and 0x0000FFFFFFFFFFFFL) shl 16) or
            0x7000L or
            (((randomBytes[0].toInt() and 0x0F) shl 8) or (randomBytes[1].toInt() and 0xFF)).toLong()

        var lsb = ByteBuffer.wrap(randomBytes, 2, 8).long
        lsb = (lsb and 0x3FFFFFFFFFFFFFFFL) or Long.MIN_VALUE // RFC variant 10xx
        return UUID(msb, lsb)
    }

    fun isUuidV7(candidate: String): Boolean = try {
        val parsed = UUID.fromString(candidate)
        parsed.version() == 7 && parsed.variant() == 2
    } catch (_: IllegalArgumentException) {
        false
    }
}
