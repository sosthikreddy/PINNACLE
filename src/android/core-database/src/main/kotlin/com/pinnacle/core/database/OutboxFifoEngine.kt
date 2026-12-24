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

import com.pinnacle.core.network.UuidV7
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.util.concurrent.atomic.AtomicLong

object OutboxStatus {
    const val PENDING = "PENDING"
    const val ACKED = "ACKED"
    const val CONFLICT_86 = "CONFLICT_86"
    const val FAILED = "FAILED"
}

sealed interface HubDispatchOutcome {
    data class Acked(val serverKotId: String) : HubDispatchOutcome
    data class Conflict86(val itemId: String, val itemTitle: String, val message: String) : HubDispatchOutcome
    data class TransientNetworkError(val reason: String) : HubDispatchOutcome
}

interface HubOutboxTransport {
    suspend fun submitMutation(mutation: OfflineOutboxEntity): HubDispatchOutcome
}

data class Conflict86Prompt(
    val idempotencyKey: String,
    val orderId: String,
    val tableLabel: String,
    val itemId: String,
    val itemTitle: String,
    val message: String
)

data class OfflineBannerState(
    val isOffline: Boolean,
    val pendingKotCount: Int,
    val bannerText: String
) {
    companion object {
        fun compute(isOffline: Boolean, pendingCount: Int): OfflineBannerState =
            if (isOffline || pendingCount > 0) {
                OfflineBannerState(true, pendingCount, "Offline — $pendingCount pending KOTs")
            } else {
                OfflineBannerState(false, 0, "Connected to Local Outlet Hub (mTLS)")
            }
    }
}

data class OutboxFlushReport(
    val ackedCount: Int,
    val conflict86Alerts: List<Conflict86Prompt>,
    val remainingPendingCount: Int
)

interface OutboxStore {
    suspend fun enqueue(entry: OfflineOutboxEntity)
    suspend fun getFlushableFifo(): List<OfflineOutboxEntity>
    suspend fun updateStatus(idempotencyKey: String, status: String, conflictReason: String?)
    suspend fun countUnresolved(): Int
}

class RoomOutboxStore(private val dao: OutboxDao) : OutboxStore {
    private val inMemoryPending = MutableStateFlow(0)

    override suspend fun enqueue(entry: OfflineOutboxEntity) {
        dao.enqueue(entry)
    }

    override suspend fun getFlushableFifo(): List<OfflineOutboxEntity> = dao.getFlushableFifo()

    override suspend fun updateStatus(idempotencyKey: String, status: String, conflictReason: String?) {
        dao.updateStatus(idempotencyKey, status, conflictReason)
    }

    override suspend fun countUnresolved(): Int = dao.getFlushableFifo().size
}

class InMemoryEncryptedOutboxStore : OutboxStore {
    private val lock = Any()
    private val entries = LinkedHashMap<String, OfflineOutboxEntity>()

    override suspend fun enqueue(entry: OfflineOutboxEntity) {
        OfflineCachePiiSanitizer.assertZeroTier1Pii(entry.payloadJson)
        synchronized(lock) {
            entries[entry.idempotencyKey] = entry
        }
    }

    override suspend fun getFlushableFifo(): List<OfflineOutboxEntity> =
        synchronized(lock) {
            entries.values
                .filter { it.status == OutboxStatus.PENDING || it.status == OutboxStatus.FAILED }
                .sortedBy { it.sequenceNo }
        }

    override suspend fun updateStatus(idempotencyKey: String, status: String, conflictReason: String?) {
        synchronized(lock) {
            val current = entries[idempotencyKey] ?: return
            entries[idempotencyKey] = current.copy(
                status = status,
                conflictReason = conflictReason,
                attemptCount = current.attemptCount + 1
            )
        }
    }

    override suspend fun countUnresolved(): Int =
        synchronized(lock) {
            entries.values.count { it.status != OutboxStatus.ACKED }
        }

    fun snapshotAll(): List<OfflineOutboxEntity> =
        synchronized(lock) {
            entries.values.sortedBy { it.sequenceNo }
        }
}

/**
 * Coordinates strict FIFO ordered replay of offline Captain KOT/order mutations with idempotency and 86-conflict prompting.
 */
class OutboxSyncCoordinator(
    private val store: OutboxStore,
    private val transport: HubOutboxTransport
) {
    private val sequenceGen = AtomicLong(0L)
    private val _bannerState = MutableStateFlow(OfflineBannerState.compute(isOffline = false, pendingCount = 0))
    val bannerState: StateFlow<OfflineBannerState> = _bannerState.asStateFlow()

    private val _conflicts = MutableStateFlow<List<Conflict86Prompt>>(emptyList())
    val conflicts: StateFlow<List<Conflict86Prompt>> = _conflicts.asStateFlow()

    fun setHubReachable(isReachable: Boolean) {
        val pending = _bannerState.value.pendingKotCount
        _bannerState.value = OfflineBannerState.compute(isOffline = !isReachable, pendingCount = pending)
    }

    suspend fun enqueueOfflineMutation(
        outletId: String,
        orderId: String,
        tableLabel: String,
        operationType: String,
        itemId: String,
        itemTitle: String,
        quantity: Int,
        payloadJson: String,
        hubOfflineNow: Boolean = true
    ): OfflineOutboxEntity {
        OfflineCachePiiSanitizer.assertZeroTier1Pii(payloadJson)
        val seq = sequenceGen.incrementAndGet()
        val entity = OfflineOutboxEntity(
            sequenceNo = seq,
            idempotencyKey = UuidV7.generate().toString(),
            outletId = outletId,
            orderId = orderId,
            tableLabel = tableLabel,
            operationType = operationType,
            itemId = itemId,
            itemTitle = itemTitle,
            quantity = quantity,
            payloadJson = payloadJson,
            status = OutboxStatus.PENDING,
            createdAtEpochMs = System.currentTimeMillis()
        )
        store.enqueue(entity)
        val count = store.countUnresolved()
        _bannerState.value = OfflineBannerState.compute(isOffline = hubOfflineNow, pendingCount = count)
        return entity
    }

    suspend fun flushFifo(): OutboxFlushReport {
        val pending = store.getFlushableFifo().sortedBy { it.sequenceNo }
        var acked = 0
        val newConflicts = mutableListOf<Conflict86Prompt>()

        for (item in pending) {
            when (val outcome = transport.submitMutation(item)) {
                is HubDispatchOutcome.Acked -> {
                    store.updateStatus(item.idempotencyKey, OutboxStatus.ACKED, null)
                    acked++
                }
                is HubDispatchOutcome.Conflict86 -> {
                    store.updateStatus(item.idempotencyKey, OutboxStatus.CONFLICT_86, outcome.message)
                    newConflicts.add(
                        Conflict86Prompt(
                            idempotencyKey = item.idempotencyKey,
                            orderId = item.orderId,
                            tableLabel = item.tableLabel,
                            itemId = outcome.itemId,
                            itemTitle = outcome.itemTitle,
                            message = outcome.message
                        )
                    )
                }
                is HubDispatchOutcome.TransientNetworkError -> {
                    store.updateStatus(item.idempotencyKey, OutboxStatus.FAILED, outcome.reason)
                    val remaining = store.countUnresolved()
                    _bannerState.value = OfflineBannerState.compute(isOffline = true, pendingCount = remaining)
                    if (newConflicts.isNotEmpty()) {
                        _conflicts.value = (_conflicts.value + newConflicts).distinctBy { it.idempotencyKey }
                    }
                    return OutboxFlushReport(acked, _conflicts.value, remaining)
                }
            }
        }

        if (newConflicts.isNotEmpty()) {
            _conflicts.value = (_conflicts.value + newConflicts).distinctBy { it.idempotencyKey }
        }
        val remaining = store.countUnresolved()
        _bannerState.value = OfflineBannerState.compute(isOffline = remaining > 0, pendingCount = remaining)
        return OutboxFlushReport(acked, _conflicts.value, remaining)
    }

    suspend fun dismissOrResolveConflict(idempotencyKey: String) {
        store.updateStatus(idempotencyKey, OutboxStatus.ACKED, "RESOLVED_BY_CAPTAIN")
        _conflicts.value = _conflicts.value.filterNot { it.idempotencyKey == idempotencyKey }
        val remaining = store.countUnresolved()
        _bannerState.value = OfflineBannerState.compute(isOffline = remaining > 0, pendingCount = remaining)
    }
}
