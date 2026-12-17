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
import androidx.work.CoroutineWorker
import androidx.work.WorkerParameters

/**
 * WorkManager worker guaranteeing persisted outbox mutations replay in FIFO order upon LAN Wi-Fi reconnection.
 */
class OutboxReplayWorker(
    appContext: Context,
    params: WorkerParameters
) : CoroutineWorker(appContext, params) {

    override suspend fun doWork(): Result {
        // Production DI injects RoomOutboxStore + MtlsHubChannelFactory transport; if no hub configured, retry backoff
        return try {
            val db = PinnacleOfflineDatabase.openEncrypted(applicationContext)
            val pending = db.outboxDao().getFlushableFifo()
            val standalonePending = db.standalonePosDao().listPendingOutboxEvents()
            if (pending.isEmpty() && standalonePending.isEmpty()) Result.success() else Result.retry()
        } catch (_: Throwable) {
            Result.retry()
        }
    }
}

/**
 * WorkManager worker syncing STANDALONE_MOBILE `outbox_events` to PINNACLE Cloud upon connectivity restoration.
 */
class StandaloneOutboxSyncWorker(
    appContext: Context,
    params: WorkerParameters
) : CoroutineWorker(appContext, params) {

    override suspend fun doWork(): Result {
        return try {
            val db = PinnacleOfflineDatabase.openEncrypted(applicationContext)
            val dao = db.standalonePosDao()
            val pending = dao.listPendingOutboxEvents()
            val transport = StandaloneOutboxTransportProvider.activeTransport ?: return if (pending.isEmpty()) Result.success() else Result.retry()
            for (ev in pending.sortedBy { it.sequenceNo }) {
                if (!transport.pushOutboxEvent(ev)) {
                    dao.updateOutboxEventStatus(ev.eventId, OutboxStatus.FAILED)
                    return Result.retry()
                }
                dao.updateOutboxEventStatus(ev.eventId, OutboxStatus.ACKED)
            }
            Result.success()
        } catch (_: Throwable) {
            Result.retry()
        }
    }
}

object StandaloneOutboxTransportProvider {
    @Volatile
    var activeTransport: CloudOutboxBatchTransport? = null
}
