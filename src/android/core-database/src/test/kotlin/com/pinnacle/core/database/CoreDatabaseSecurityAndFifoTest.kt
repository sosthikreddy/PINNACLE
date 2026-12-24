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

import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.util.UUID

class CoreDatabaseSecurityAndFifoTest {
    @get:Rule
    val tempFolder = TemporaryFolder()

    @Test
    fun offline_room_entities_contain_zero_tier1_pii_and_kds_excludes_pricing() {
        val forbiddenPiiColumns = listOf("customer", "phone", "mobile", "email", "address", "loyalty", "dob")
        val forbiddenKdsPriceColumns = listOf("price", "tax", "total", "amount", "discount")

        val entities = listOf(
            OfflineOutboxEntity::class.java,
            CachedMenuItemEntity::class.java,
            CachedKdsTicketEntity::class.java
        )

        for (clazz in entities) {
            for (field in clazz.declaredFields) {
                val name = field.name.lowercase()
                for (pii in forbiddenPiiColumns) {
                    assertFalse("Entity ${clazz.simpleName} must never store PII field '${field.name}'", name.contains(pii))
                }
            }
        }

        for (field in CachedKdsTicketEntity::class.java.declaredFields) {
            val name = field.name.lowercase()
            for (fin in forbiddenKdsPriceColumns) {
                assertFalse("CachedKdsTicketEntity must never include pricing field '${field.name}'", name.contains(fin))
            }
        }
    }

    @Test
    fun offline_encrypted_storage_rejects_customer_pii_and_never_writes_plaintext() {
        var blocked = false
        try {
            OfflineCachePiiSanitizer.assertZeroTier1Pii("""{"customer_phone":"+919876543210"}""")
        } catch (_: SecurityException) {
            blocked = true
        }
        assertTrue(blocked)

        val key = AesGcmPayloadCipher.generateKeyBytes()
        val snapshotFile = File(tempFolder.root, "offline-snapshot.enc")
        val payload = """{"orderId":"ORD-201","table":"T-08","qty":2}"""
        SqlCipherKeyVault.writeEncryptedOfflineSnapshot(snapshotFile, key, payload)

        val rawBytes = snapshotFile.readBytes()
        val text = String(rawBytes, Charsets.UTF_8)
        assertFalse(text.contains("ORD-201"))
        assertFalse(text.contains("SQLite format 3"))
        val decrypted = AesGcmPayloadCipher.decrypt(key, rawBytes, "pinnacle-offline-cache".toByteArray())
        assertEquals(payload, String(decrypted, Charsets.UTF_8))
    }

    @Test
    fun fifty_offline_mutations_flush_strict_fifo_with_zero_duplicate_kots_and_86_conflict_prompt() = runTest {
        val store = InMemoryEncryptedOutboxStore()
        val hubLedger = SimulatedStatefulHubTransport()
        val coordinator = OutboxSyncCoordinator(store, hubLedger)

        val outletId = UUID.randomUUID().toString()
        val orderId = UUID.randomUUID().toString()

        // 1. Hub disconnects; record 50 offline Captain mutations
        hubLedger.isOnline = false
        for (i in 1..50) {
            coordinator.enqueueOfflineMutation(
                outletId = outletId,
                orderId = orderId,
                tableLabel = "T-12",
                operationType = "FIRE_KOT",
                itemId = "item-${((i - 1) % 5) + 1}",
                itemTitle = "Dish ${((i - 1) % 5) + 1}",
                quantity = 1,
                payloadJson = """{"course":1,"seq":$i}""",
                hubOfflineNow = true
            )
        }

        assertEquals("Offline — 50 pending KOTs", coordinator.bannerState.value.bannerText)
        assertEquals(50, coordinator.bannerState.value.pendingKotCount)

        // 2. Reconnect with simulated intermittent drop on attempt #7 (forcing replay & deduplication)
        hubLedger.isOnline = true
        hubLedger.dropResponseOnceAfterDeliveryForSequence = 7L

        val firstPass = coordinator.flushFifo()
        assertEquals(6, firstPass.ackedCount)
        assertTrue(coordinator.bannerState.value.isOffline)

        // Second pass flushes remaining including idempotent retry of #7 without duplicating KOT #7!
        hubLedger.dropResponseOnceAfterDeliveryForSequence = null
        val secondPass = coordinator.flushFifo()
        assertEquals(44, secondPass.ackedCount)
        assertEquals(0, secondPass.remainingPendingCount)
        assertFalse(coordinator.bannerState.value.isOffline)

        assertEquals(50, hubLedger.acceptedKotsInOrder.size)
        assertEquals((1L..50L).toList(), hubLedger.acceptedKotsInOrder.map { it.sequenceNo })
        assertEquals(50, hubLedger.acceptedKotsInOrder.map { it.idempotencyKey }.toSet().size)

        // 3. Offline mutation referencing an 86'd SKU triggers UX conflict prompt
        hubLedger.isOnline = false
        coordinator.enqueueOfflineMutation(
            outletId = outletId,
            orderId = orderId,
            tableLabel = "T-14",
            operationType = "FIRE_KOT",
            itemId = "sku-86-burrata",
            itemTitle = "Truffle Burrata",
            quantity = 1,
            payloadJson = """{"course":1,"item":"sku-86-burrata"}""",
            hubOfflineNow = true
        )
        hubLedger.itemsMarked86.add("sku-86-burrata")
        hubLedger.isOnline = true

        val conflictReport = coordinator.flushFifo()
        assertEquals(1, conflictReport.conflict86Alerts.size)
        assertEquals("sku-86-burrata", conflictReport.conflict86Alerts.first().itemId)
        assertEquals("Truffle Burrata", conflictReport.conflict86Alerts.first().itemTitle)
    }

    private class SimulatedStatefulHubTransport : HubOutboxTransport {
        var isOnline: Boolean = true
        var dropResponseOnceAfterDeliveryForSequence: Long? = null
        val itemsMarked86 = mutableSetOf<String>()
        private val seenIdempotencyKeys = mutableSetOf<String>()
        val acceptedKotsInOrder = mutableListOf<OfflineOutboxEntity>()

        override suspend fun submitMutation(mutation: OfflineOutboxEntity): HubDispatchOutcome {
            if (!isOnline) {
                return HubDispatchOutcome.TransientNetworkError("HUB_UNREACHABLE")
            }
            if (mutation.itemId in itemsMarked86) {
                return HubDispatchOutcome.Conflict86(
                    itemId = mutation.itemId,
                    itemTitle = mutation.itemTitle,
                    message = "'${mutation.itemTitle}' is marked 86'd (out of stock). Replace or remove before re-firing."
                )
            }
            // Server idempotency check prevents duplicate KOT even when client retries after lost ACK!
            if (seenIdempotencyKeys.add(mutation.idempotencyKey)) {
                acceptedKotsInOrder.add(mutation)
            }
            if (dropResponseOnceAfterDeliveryForSequence == mutation.sequenceNo) {
                dropResponseOnceAfterDeliveryForSequence = null
                return HubDispatchOutcome.TransientNetworkError("ACK_LOST_IN_FLIGHT")
            }
            return HubDispatchOutcome.Acked("kot-${mutation.sequenceNo}")
        }
    }
}
