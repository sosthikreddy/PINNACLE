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

import androidx.room.withTransaction
import com.pinnacle.core.network.UuidV7
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.nio.charset.StandardCharsets
import java.security.MessageDigest
import kotlin.math.roundToLong

enum class PosDeploymentMode {
    STORE_HUB_LAN,
    STANDALONE_MOBILE
}

data class StandaloneLineInput(
    val itemId: String,
    val itemTitle: String,
    val quantity: Int,
    val unitPriceMinor: Long,
    val taxRateBps: Int = 500
)

data class StandaloneTenderInput(
    val tenderMode: String,
    val amountMinor: Long,
    val gatewayRef: String = ""
)

data class StandaloneCheckoutRequest(
    val idempotencyKey: String,
    val shiftId: String,
    val actorUserId: String,
    val lines: List<StandaloneLineInput>,
    val tenders: List<StandaloneTenderInput>,
    val discountBps: Int = 0
)

data class StandaloneInvoiceResult(
    val invoice: LocalInvoiceEntity,
    val items: List<LocalInvoiceItemEntity>,
    val payments: List<LocalPaymentEntity>,
    val replayedFromIdempotency: Boolean
)

data class StandaloneCreditNoteRequest(
    val idempotencyKey: String,
    val originalInvoiceId: String,
    val shiftId: String,
    val refundMinor: Long,
    val refundMode: String,
    val reason: String,
    val actorUserId: String
)

data class KhataTransactionRequest(
    val idempotencyKey: String,
    val khataAccountId: String,
    val invoiceId: String?,
    val shiftId: String,
    val entryType: String, // DEBIT | REPAYMENT
    val amountMinor: Long,
    val tenderMode: String,
    val actorUserId: String
)

data class StandalonePettyCashRequest(
    val idempotencyKey: String,
    val shiftId: String,
    val expenseCategory: String,
    val amountMinor: Long,
    val reason: String,
    val actorUserId: String
)

data class StandaloneShiftCloseReport(
    val shiftId: String,
    val openingFloatMinor: Long,
    val todaySalesRevenueMinor: Long,
    val cashSalesMinor: Long,
    val khataCashCollectionsMinor: Long,
    val cashRefundsMinor: Long,
    val pettyCashPayoutsMinor: Long,
    val expectedCashDrawerMinor: Long,
    val countedCashMinor: Long,
    val varianceMinor: Long
)

data class CloudOutboxFlushSummary(
    val ackedCount: Int,
    val remainingPendingCount: Int
)

data class MigrationReadinessReport(
    val hashChainValid: Boolean,
    val sequenceGapFree: Boolean,
    val invoiceCount: Int,
    val pendingOutboxCount: Int,
    val outboxEventsForCloud: List<LocalOutboxEventEntity>
)

interface CloudOutboxBatchTransport {
    suspend fun pushOutboxEvent(event: LocalOutboxEventEntity): Boolean
}

interface StandalonePosStore {
    suspend fun <R> runInTransaction(block: suspend () -> R): R
    fun observeItems(): Flow<List<LocalPosItemEntity>>
    suspend fun upsertItems(items: List<LocalPosItemEntity>)
    suspend fun listItems(): List<LocalPosItemEntity>
    suspend fun nextSequence(scopeKey: String): Long
    suspend fun peekSequence(scopeKey: String): Long
    suspend fun findInvoiceByIdempotency(key: String): LocalInvoiceEntity?
    suspend fun findInvoiceById(invoiceId: String): LocalInvoiceEntity?
    suspend fun getLatestInvoice(): LocalInvoiceEntity?
    suspend fun listInvoicesAscending(): List<LocalInvoiceEntity>
    suspend fun insertInvoice(invoice: LocalInvoiceEntity)
    suspend fun insertInvoiceItems(lines: List<LocalInvoiceItemEntity>)
    suspend fun listInvoiceItems(invoiceId: String): List<LocalInvoiceItemEntity>
    suspend fun insertPayments(payments: List<LocalPaymentEntity>)
    suspend fun listPaymentsForShift(shiftId: String): List<LocalPaymentEntity>
    suspend fun listPaymentsForInvoice(invoiceId: String): List<LocalPaymentEntity>
    suspend fun findCreditNoteByIdempotency(key: String): LocalCreditNoteEntity?
    suspend fun sumCreditNotesForInvoice(invoiceId: String): Long
    suspend fun listCreditNotesForShift(shiftId: String): List<LocalCreditNoteEntity>
    suspend fun insertCreditNote(cn: LocalCreditNoteEntity)
    suspend fun upsertKhataAccount(account: LocalKhataAccountEntity)
    suspend fun findKhataAccount(id: String): LocalKhataAccountEntity?
    suspend fun listKhataAccounts(): List<LocalKhataAccountEntity>
    suspend fun findKhataLedgerByIdempotency(key: String): LocalKhataLedgerEntity?
    suspend fun listKhataLedgerForShift(shiftId: String): List<LocalKhataLedgerEntity>
    suspend fun insertKhataLedger(entry: LocalKhataLedgerEntity)
    suspend fun findPettyCashByIdempotency(key: String): LocalPettyCashEntity?
    suspend fun listPettyCashForShift(shiftId: String): List<LocalPettyCashEntity>
    suspend fun insertPettyCash(voucher: LocalPettyCashEntity)
    suspend fun insertAuditLog(entry: LocalAuditLogEntity)
    suspend fun listAuditLogs(): List<LocalAuditLogEntity>
    suspend fun enqueueOutboxEvent(event: LocalOutboxEventEntity)
    suspend fun listPendingOutboxEvents(): List<LocalOutboxEventEntity>
    suspend fun updateOutboxEventStatus(eventId: String, status: String)
    suspend fun saveShift(shift: LocalShiftEntity)
    suspend fun getOpenShift(outletId: String): LocalShiftEntity?
    suspend fun findShift(shiftId: String): LocalShiftEntity?
}

class RoomStandalonePosStore(
    private val db: PinnacleOfflineDatabase,
    private val dao: StandalonePosDao
) : StandalonePosStore {
    override suspend fun <R> runInTransaction(block: suspend () -> R): R = db.withTransaction(block)
    override fun observeItems(): Flow<List<LocalPosItemEntity>> = dao.observeItems()
    override suspend fun upsertItems(items: List<LocalPosItemEntity>) = dao.upsertItems(items)
    override suspend fun listItems(): List<LocalPosItemEntity> = dao.listItems()
    override suspend fun peekSequence(scopeKey: String): Long = dao.getSequence(scopeKey)?.lastSeq ?: 0L
    override suspend fun nextSequence(scopeKey: String): Long {
        val next = (dao.getSequence(scopeKey)?.lastSeq ?: 0L) + 1L
        dao.saveSequence(LocalSequenceEntity(scopeKey, next))
        return next
    }
    override suspend fun findInvoiceByIdempotency(key: String) = dao.findInvoiceByIdempotency(key)
    override suspend fun findInvoiceById(invoiceId: String) = dao.findInvoiceById(invoiceId)
    override suspend fun getLatestInvoice() = dao.getLatestInvoice()
    override suspend fun listInvoicesAscending() = dao.listInvoicesAscending()
    override suspend fun insertInvoice(invoice: LocalInvoiceEntity) = dao.insertInvoice(invoice)
    override suspend fun insertInvoiceItems(lines: List<LocalInvoiceItemEntity>) = dao.insertInvoiceItems(lines)
    override suspend fun listInvoiceItems(invoiceId: String) = dao.listInvoiceItems(invoiceId)
    override suspend fun insertPayments(payments: List<LocalPaymentEntity>) = dao.insertPayments(payments)
    override suspend fun listPaymentsForShift(shiftId: String) = dao.listPaymentsForShift(shiftId)
    override suspend fun listPaymentsForInvoice(invoiceId: String) = dao.listPaymentsForInvoice(invoiceId)
    override suspend fun findCreditNoteByIdempotency(key: String) = dao.findCreditNoteByIdempotency(key)
    override suspend fun sumCreditNotesForInvoice(invoiceId: String) = dao.sumCreditNotesForInvoice(invoiceId)
    override suspend fun listCreditNotesForShift(shiftId: String) = dao.listCreditNotesForShift(shiftId)
    override suspend fun insertCreditNote(cn: LocalCreditNoteEntity) = dao.insertCreditNote(cn)
    override suspend fun upsertKhataAccount(account: LocalKhataAccountEntity) = dao.upsertKhataAccount(account)
    override suspend fun findKhataAccount(id: String) = dao.findKhataAccount(id)
    override suspend fun listKhataAccounts() = dao.listKhataAccounts()
    override suspend fun findKhataLedgerByIdempotency(key: String) = dao.findKhataLedgerByIdempotency(key)
    override suspend fun listKhataLedgerForShift(shiftId: String) = dao.listKhataLedgerForShift(shiftId)
    override suspend fun insertKhataLedger(entry: LocalKhataLedgerEntity) = dao.insertKhataLedger(entry)
    override suspend fun findPettyCashByIdempotency(key: String) = dao.findPettyCashByIdempotency(key)
    override suspend fun listPettyCashForShift(shiftId: String) = dao.listPettyCashForShift(shiftId)
    override suspend fun insertPettyCash(voucher: LocalPettyCashEntity) = dao.insertPettyCash(voucher)
    override suspend fun insertAuditLog(entry: LocalAuditLogEntity) = dao.insertAuditLog(entry)
    override suspend fun listAuditLogs() = dao.listAuditLogs()
    override suspend fun enqueueOutboxEvent(event: LocalOutboxEventEntity) = dao.enqueueOutboxEvent(event)
    override suspend fun listPendingOutboxEvents() = dao.listPendingOutboxEvents()
    override suspend fun updateOutboxEventStatus(eventId: String, status: String) = dao.updateOutboxEventStatus(eventId, status)
    override suspend fun saveShift(shift: LocalShiftEntity) = dao.saveShift(shift)
    override suspend fun getOpenShift(outletId: String) = dao.getOpenShift(outletId)
    override suspend fun findShift(shiftId: String) = dao.findShift(shiftId)
}

/**
 * In-memory atomic transactional store enforcing identical immutability, unique constraints, and FIFO order for JVM verification.
 */
class InMemoryStandalonePosStore : StandalonePosStore {
    private val mutex = Mutex()
    private val itemsFlow = MutableStateFlow<List<LocalPosItemEntity>>(emptyList())
    private val itemsMap = LinkedHashMap<String, LocalPosItemEntity>()
    private val seqs = HashMap<String, Long>()
    private val invoices = mutableListOf<LocalInvoiceEntity>()
    private val invoiceItems = mutableListOf<LocalInvoiceItemEntity>()
    private val payments = mutableListOf<LocalPaymentEntity>()
    private val creditNotes = mutableListOf<LocalCreditNoteEntity>()
    private val khataAccounts = LinkedHashMap<String, LocalKhataAccountEntity>()
    private val khataLedger = mutableListOf<LocalKhataLedgerEntity>()
    private val pettyCash = mutableListOf<LocalPettyCashEntity>()
    private val auditLogs = mutableListOf<LocalAuditLogEntity>()
    private val outboxEvents = mutableListOf<LocalOutboxEventEntity>()
    private val shifts = LinkedHashMap<String, LocalShiftEntity>()

    override suspend fun <R> runInTransaction(block: suspend () -> R): R = mutex.withLock {
        val snapSeq = HashMap(seqs)
        val snapInv = invoices.toList()
        val snapInvItems = invoiceItems.toList()
        val snapPay = payments.toList()
        val snapCn = creditNotes.toList()
        val snapKhAcc = HashMap(khataAccounts)
        val snapKhLed = khataLedger.toList()
        val snapPc = pettyCash.toList()
        val snapAud = auditLogs.toList()
        val snapOut = outboxEvents.toList()
        val snapShifts = HashMap(shifts)
        try {
            block()
        } catch (t: Throwable) {
            seqs.clear(); seqs.putAll(snapSeq)
            invoices.clear(); invoices.addAll(snapInv)
            invoiceItems.clear(); invoiceItems.addAll(snapInvItems)
            payments.clear(); payments.addAll(snapPay)
            creditNotes.clear(); creditNotes.addAll(snapCn)
            khataAccounts.clear(); khataAccounts.putAll(snapKhAcc)
            khataLedger.clear(); khataLedger.addAll(snapKhLed)
            pettyCash.clear(); pettyCash.addAll(snapPc)
            auditLogs.clear(); auditLogs.addAll(snapAud)
            outboxEvents.clear(); outboxEvents.addAll(snapOut)
            shifts.clear(); shifts.putAll(snapShifts)
            throw t
        }
    }

    override fun observeItems(): Flow<List<LocalPosItemEntity>> = itemsFlow.asStateFlow()
    override suspend fun upsertItems(items: List<LocalPosItemEntity>) {
        items.forEach { itemsMap[it.itemId] = it }
        itemsFlow.value = itemsMap.values.sortedWith(compareBy({ it.categoryName }, { it.title }))
    }
    override suspend fun listItems(): List<LocalPosItemEntity> = itemsFlow.value
    override suspend fun peekSequence(scopeKey: String): Long = seqs[scopeKey] ?: 0L
    override suspend fun nextSequence(scopeKey: String): Long {
        val n = (seqs[scopeKey] ?: 0L) + 1L
        seqs[scopeKey] = n
        return n
    }
    override suspend fun findInvoiceByIdempotency(key: String) = invoices.firstOrNull { it.idempotencyKey == key }
    override suspend fun findInvoiceById(invoiceId: String) = invoices.firstOrNull { it.invoiceId == invoiceId }
    override suspend fun getLatestInvoice() = invoices.maxByOrNull { it.sequenceNumber }
    override suspend fun listInvoicesAscending() = invoices.sortedBy { it.sequenceNumber }
    override suspend fun insertInvoice(invoice: LocalInvoiceEntity) {
        if (invoices.any { it.invoiceId == invoice.invoiceId || it.invoiceNumber == invoice.invoiceNumber }) {
            throw IllegalStateException("INVOICE_DUPLICATE_OR_IMMUTABLE")
        }
        invoices.add(invoice)
    }
    override suspend fun insertInvoiceItems(lines: List<LocalInvoiceItemEntity>) { invoiceItems.addAll(lines) }
    override suspend fun listInvoiceItems(invoiceId: String) = invoiceItems.filter { it.invoiceId == invoiceId }
    override suspend fun insertPayments(payments: List<LocalPaymentEntity>) { this.payments.addAll(payments) }
    override suspend fun listPaymentsForShift(shiftId: String) = payments.filter { it.shiftId == shiftId }
    override suspend fun listPaymentsForInvoice(invoiceId: String) = payments.filter { it.invoiceId == invoiceId }
    override suspend fun findCreditNoteByIdempotency(key: String) = creditNotes.firstOrNull { it.idempotencyKey == key }
    override suspend fun sumCreditNotesForInvoice(invoiceId: String) = creditNotes.filter { it.originalInvoiceId == invoiceId }.sumOf { it.refundTotalMinor }
    override suspend fun listCreditNotesForShift(shiftId: String) = creditNotes.filter { it.shiftId == shiftId }
    override suspend fun insertCreditNote(cn: LocalCreditNoteEntity) { creditNotes.add(cn) }
    override suspend fun upsertKhataAccount(account: LocalKhataAccountEntity) { khataAccounts[account.khataAccountId] = account }
    override suspend fun findKhataAccount(id: String) = khataAccounts[id]
    override suspend fun listKhataAccounts() = khataAccounts.values.sortedBy { it.holderLabel }
    override suspend fun findKhataLedgerByIdempotency(key: String) = khataLedger.firstOrNull { it.idempotencyKey == key }
    override suspend fun listKhataLedgerForShift(shiftId: String) = khataLedger.filter { it.shiftId == shiftId }
    override suspend fun insertKhataLedger(entry: LocalKhataLedgerEntity) { khataLedger.add(entry) }
    override suspend fun findPettyCashByIdempotency(key: String) = pettyCash.firstOrNull { it.idempotencyKey == key }
    override suspend fun listPettyCashForShift(shiftId: String) = pettyCash.filter { it.shiftId == shiftId }
    override suspend fun insertPettyCash(voucher: LocalPettyCashEntity) { pettyCash.add(voucher) }
    override suspend fun insertAuditLog(entry: LocalAuditLogEntity) { auditLogs.add(entry) }
    override suspend fun listAuditLogs() = auditLogs.sortedBy { it.trustedTimestampEpochMs }
    override suspend fun enqueueOutboxEvent(event: LocalOutboxEventEntity) {
        OfflineCachePiiSanitizer.assertZeroTier1Pii(event.payloadJson)
        outboxEvents.add(event)
    }
    override suspend fun listPendingOutboxEvents() = outboxEvents.filter { it.status != OutboxStatus.ACKED }.sortedBy { it.sequenceNo }
    override suspend fun updateOutboxEventStatus(eventId: String, status: String) {
        val idx = outboxEvents.indexOfFirst { it.eventId == eventId }
        if (idx >= 0) {
            val cur = outboxEvents[idx]
            outboxEvents[idx] = cur.copy(status = status, attemptCount = cur.attemptCount + 1)
        }
    }
    override suspend fun saveShift(shift: LocalShiftEntity) { shifts[shift.shiftId] = shift }
    override suspend fun getOpenShift(outletId: String) = shifts.values.lastOrNull { it.outletId == outletId && it.status == "OPEN" }
    override suspend fun findShift(shiftId: String) = shifts[shiftId]
}

interface PosEngineRepository {
    val deploymentMode: PosDeploymentMode
    fun observeItems(): Flow<List<LocalPosItemEntity>>
    suspend fun upsertItems(items: List<LocalPosItemEntity>)
    suspend fun openShift(openingFloatMinor: Long, operatorUserId: String): LocalShiftEntity
    suspend fun getActiveShift(): LocalShiftEntity?
    suspend fun checkoutPayFirst(req: StandaloneCheckoutRequest): StandaloneInvoiceResult
    suspend fun issueCreditNoteRefund(req: StandaloneCreditNoteRequest): LocalCreditNoteEntity
    suspend fun openOrUpdateKhataAccount(holderLabel: String, maskedContact: String, creditLimitMinor: Long, accountId: String? = null): LocalKhataAccountEntity
    suspend fun postKhataEntry(req: KhataTransactionRequest): LocalKhataLedgerEntity
    suspend fun listKhataAccounts(): List<LocalKhataAccountEntity>
    suspend fun issuePettyCash(req: StandalonePettyCashRequest): LocalPettyCashEntity
    suspend fun closeShiftBlind(shiftId: String, countedCashMinor: Long, operatorUserId: String): StandaloneShiftCloseReport
    suspend fun listInvoices(): List<LocalInvoiceEntity>
    suspend fun listAuditLogs(): List<LocalAuditLogEntity>
    suspend fun flushOutboxToCloud(transport: CloudOutboxBatchTransport): CloudOutboxFlushSummary
    suspend fun verifyLocalIntegrityAndExportMigrationBundle(): MigrationReadinessReport
}

object PosEngineFactory {
    fun create(
        deploymentMode: PosDeploymentMode,
        store: StandalonePosStore,
        lanOutboxCoordinator: OutboxSyncCoordinator? = null,
        tenantId: String,
        outletId: String,
        deviceId: String
    ): PosEngineRepository = when (deploymentMode) {
        PosDeploymentMode.STANDALONE_MOBILE ->
            LocalSqlitePosEngineRepository(store, tenantId, outletId, deviceId)
        PosDeploymentMode.STORE_HUB_LAN ->
            LanHubPosEngineRepository(
                lanOutboxCoordinator
                    ?: throw IllegalArgumentException("OutboxSyncCoordinator is required for STORE_HUB_LAN mode."),
                store,
                outletId
            )
    }
}

/**
 * Multi-device store implementation delegating mutations to Local Hub Outbox / LAN Hub.
 */
class LanHubPosEngineRepository(
    private val coordinator: OutboxSyncCoordinator,
    private val itemCacheStore: StandalonePosStore,
    private val outletId: String
) : PosEngineRepository {
    override val deploymentMode: PosDeploymentMode = PosDeploymentMode.STORE_HUB_LAN

    override fun observeItems(): Flow<List<LocalPosItemEntity>> = itemCacheStore.observeItems()
    override suspend fun upsertItems(items: List<LocalPosItemEntity>) = itemCacheStore.upsertItems(items)

    override suspend fun openShift(openingFloatMinor: Long, operatorUserId: String): LocalShiftEntity =
        throw UnsupportedOperationException("LAN_HUB_OWNED: Shift management executes on the Store LAN Hub.")

    override suspend fun getActiveShift(): LocalShiftEntity? = null

    override suspend fun checkoutPayFirst(req: StandaloneCheckoutRequest): StandaloneInvoiceResult {
        val lineSummary = req.lines.firstOrNull() ?: throw IllegalArgumentException("Order requires at least one line.")
        coordinator.enqueueOfflineMutation(
            outletId = outletId,
            orderId = UuidV7.generate().toString(),
            tableLabel = "COUNTER",
            operationType = "LAN_HUB_ORDER_INTENT",
            itemId = lineSummary.itemId,
            itemTitle = lineSummary.itemTitle,
            quantity = req.lines.sumOf { it.quantity },
            payloadJson = """{"lineCount":${req.lines.size}}""",
            hubOfflineNow = false
        )
        throw UnsupportedOperationException("LAN_HUB_QUEUED_INTENT: Tax invoice issuance executes atomically on the Store LAN Hub.")
    }

    override suspend fun issueCreditNoteRefund(req: StandaloneCreditNoteRequest): LocalCreditNoteEntity =
        throw UnsupportedOperationException("LAN_HUB_OWNED: Refunds execute on the Store LAN Hub.")

    override suspend fun openOrUpdateKhataAccount(holderLabel: String, maskedContact: String, creditLimitMinor: Long, accountId: String?): LocalKhataAccountEntity =
        throw UnsupportedOperationException("LAN_HUB_OWNED: Khata accounts execute on the Store LAN Hub.")

    override suspend fun postKhataEntry(req: KhataTransactionRequest): LocalKhataLedgerEntity =
        throw UnsupportedOperationException("LAN_HUB_OWNED: Khata entries execute on the Store LAN Hub.")

    override suspend fun listKhataAccounts(): List<LocalKhataAccountEntity> = emptyList()

    override suspend fun issuePettyCash(req: StandalonePettyCashRequest): LocalPettyCashEntity =
        throw UnsupportedOperationException("LAN_HUB_OWNED: Petty cash executes on the Store LAN Hub.")

    override suspend fun closeShiftBlind(shiftId: String, countedCashMinor: Long, operatorUserId: String): StandaloneShiftCloseReport =
        throw UnsupportedOperationException("LAN_HUB_OWNED: Shift close executes on the Store LAN Hub.")

    override suspend fun listInvoices(): List<LocalInvoiceEntity> = emptyList()
    override suspend fun listAuditLogs(): List<LocalAuditLogEntity> = emptyList()

    override suspend fun flushOutboxToCloud(transport: CloudOutboxBatchTransport): CloudOutboxFlushSummary {
        val report = coordinator.flushFifo()
        return CloudOutboxFlushSummary(report.ackedCount, report.remainingPendingCount)
    }

    override suspend fun verifyLocalIntegrityAndExportMigrationBundle(): MigrationReadinessReport =
        MigrationReadinessReport(hashChainValid = true, sequenceGapFree = true, invoiceCount = 0, pendingOutboxCount = coordinator.bannerState.value.pendingKotCount, outboxEventsForCloud = emptyList())
}

/**
 * Full offline standalone mobile SQLite POS engine mirroring core PINNACLE financial & audit invariants.
 */
class LocalSqlitePosEngineRepository(
    private val store: StandalonePosStore,
    private val tenantId: String,
    private val outletId: String,
    private val deviceId: String
) : PosEngineRepository {
    override val deploymentMode: PosDeploymentMode = PosDeploymentMode.STANDALONE_MOBILE

    override fun observeItems(): Flow<List<LocalPosItemEntity>> = store.observeItems()
    override suspend fun upsertItems(items: List<LocalPosItemEntity>) = store.upsertItems(items)

    override suspend fun openShift(openingFloatMinor: Long, operatorUserId: String): LocalShiftEntity = store.runInTransaction {
        require(openingFloatMinor >= 0) { "Opening float cannot be negative." }
        store.getOpenShift(outletId)?.let { return@runInTransaction it }
        val now = System.currentTimeMillis()
        val shift = LocalShiftEntity(
            shiftId = UuidV7.generate().toString(),
            outletId = outletId,
            operatorUserId = operatorUserId,
            openingFloatMinor = openingFloatMinor,
            status = "OPEN",
            expectedCashMinor = openingFloatMinor,
            countedCashMinor = 0L,
            varianceMinor = 0L,
            openedAtEpochMs = now,
            closedAtEpochMs = null
        )
        store.saveShift(shift)
        appendAudit(operatorUserId, "SHIFT_OPENED", shift.shiftId, "{}", """{"openingFloatMinor":$openingFloatMinor}""", "Open register shift", now)
        shift
    }

    override suspend fun getActiveShift(): LocalShiftEntity? = store.getOpenShift(outletId)

    override suspend fun checkoutPayFirst(req: StandaloneCheckoutRequest): StandaloneInvoiceResult = store.runInTransaction {
        require(req.lines.isNotEmpty()) { "Order requires at least one item." }
        require(req.tenders.isNotEmpty()) { "At least one payment tender is required." }
        require(req.discountBps in 0..10_000) { "Discount basis points must be 0..10000." }

        store.findInvoiceByIdempotency(req.idempotencyKey)?.let { cachedInv ->
            return@runInTransaction StandaloneInvoiceResult(
                cachedInv,
                store.listInvoiceItems(cachedInv.invoiceId),
                store.listPaymentsForInvoice(cachedInv.invoiceId),
                replayedFromIdempotency = true
            )
        }

        val shift = store.findShift(req.shiftId)
            ?: throw IllegalStateException("OPEN_SHIFT_REQUIRED: Shift ${req.shiftId} not found.")
        check(shift.status == "OPEN") { "OPEN_SHIFT_REQUIRED: Shift is closed." }

        val invoiceId = UuidV7.generate().toString()
        val itemEntities = mutableListOf<LocalInvoiceItemEntity>()
        var subtotalSum = 0L
        var taxSum = 0L
        var discountSum = 0L
        var grandSum = 0L

        for (line in req.lines) {
            require(line.quantity > 0 && line.unitPriceMinor >= 0 && line.taxRateBps >= 0) { "Invalid line values." }
            val raw = line.quantity.toLong() * line.unitPriceMinor
            val disc = if (req.discountBps == 0) 0L else (raw * req.discountBps / 10_000.0).roundToLong()
            val taxable = raw - disc
            val halfRate = line.taxRateBps / 2
            val remRate = line.taxRateBps - halfRate
            val t1 = (taxable * halfRate / 10_000.0).roundToLong()
            val t2 = (taxable * remRate / 10_000.0).roundToLong()
            val lineTax = t1 + t2
            val lineTotal = taxable + lineTax

            subtotalSum += taxable
            taxSum += lineTax
            discountSum += disc
            grandSum += lineTotal

            itemEntities.add(
                LocalInvoiceItemEntity(
                    lineId = UuidV7.generate().toString(),
                    invoiceId = invoiceId,
                    itemId = line.itemId,
                    itemTitle = line.itemTitle,
                    quantity = line.quantity,
                    unitPriceMinor = line.unitPriceMinor,
                    taxableMinor = taxable,
                    taxMinor = lineTax,
                    lineTotalMinor = lineTotal
                )
            )
        }

        val tenderSum = req.tenders.sumOf { t ->
            require(t.amountMinor > 0) { "Tender amount must be positive." }
            t.amountMinor
        }
        check(tenderSum == grandSum) { "TENDER_MISMATCH: Invoice grand total $grandSum != tenders sum $tenderSum." }

        val seq = store.nextSequence("INVOICE")
        val invoiceNumber = "INV-M01-${seq.toString().padStart(6, '0')}"
        val prevHash = store.getLatestInvoice()?.invoiceHashSha256 ?: "GENESIS-00000000"
        val now = System.currentTimeMillis()
        val invoiceHash = computeInvoiceHash(prevHash, seq, invoiceNumber, grandSum, now)

        val invoiceEntity = LocalInvoiceEntity(
            invoiceId = invoiceId,
            sequenceNumber = seq,
            invoiceNumber = invoiceNumber,
            tenantId = tenantId,
            outletId = outletId,
            shiftId = req.shiftId,
            subtotalMinor = subtotalSum,
            taxTotalMinor = taxSum,
            discountMinor = discountSum,
            grandTotalMinor = grandSum,
            previousHashSha256 = prevHash,
            invoiceHashSha256 = invoiceHash,
            status = "CLOSED",
            isImmutable = true,
            idempotencyKey = req.idempotencyKey,
            issuedAtEpochMs = now
        )

        val paymentEntities = req.tenders.map { t ->
            LocalPaymentEntity(
                paymentId = UuidV7.generate().toString(),
                invoiceId = invoiceId,
                shiftId = req.shiftId,
                tenderMode = t.tenderMode.trim().uppercase(),
                amountMinor = t.amountMinor,
                gatewayRef = t.gatewayRef,
                paidAtEpochMs = now
            )
        }

        store.insertInvoice(invoiceEntity)
        store.insertInvoiceItems(itemEntities)
        store.insertPayments(paymentEntities)

        val payloadJson = """{"invoiceNumber":"$invoiceNumber","sequenceNumber":$seq,"grandTotalMinor":$grandSum,"taxTotalMinor":$taxSum,"invoiceHashSha256":"$invoiceHash"}"""
        enqueueOutbox("INVOICE", invoiceId, "INVOICE_ISSUED", req.idempotencyKey, payloadJson, now)

        StandaloneInvoiceResult(invoiceEntity, itemEntities, paymentEntities, replayedFromIdempotency = false)
    }

    override suspend fun issueCreditNoteRefund(req: StandaloneCreditNoteRequest): LocalCreditNoteEntity = store.runInTransaction {
        require(req.refundMinor > 0 && req.reason.isNotBlank()) { "Positive refund and reason required." }
        store.findCreditNoteByIdempotency(req.idempotencyKey)?.let { return@runInTransaction it }

        val orig = store.findInvoiceById(req.originalInvoiceId)
            ?: throw IllegalStateException("INVOICE_NOT_FOUND")
        val priorRefunds = store.sumCreditNotesForInvoice(orig.invoiceId)
        check(priorRefunds + req.refundMinor <= orig.grandTotalMinor) {
            "REFUND_EXCEEDS_INVOICE: Already refunded $priorRefunds + ${req.refundMinor} > ${orig.grandTotalMinor}."
        }

        val seq = store.nextSequence("CREDIT_NOTE")
        val cnNumber = "CN-${seq.toString().padStart(6, '0')}"
        val now = System.currentTimeMillis()
        val cn = LocalCreditNoteEntity(
            creditNoteId = UuidV7.generate().toString(),
            sequenceNumber = seq,
            creditNoteNumber = cnNumber,
            originalInvoiceId = orig.invoiceId,
            shiftId = req.shiftId,
            refundMode = req.refundMode.trim().uppercase(),
            refundTotalMinor = req.refundMinor,
            reason = req.reason.trim(),
            idempotencyKey = req.idempotencyKey,
            issuedAtEpochMs = now
        )
        store.insertCreditNote(cn)
        appendAudit(req.actorUserId, "CREDIT_NOTE_ISSUED", cn.creditNoteId, """{"invoiceId":"${orig.invoiceId}"}""", """{"creditNoteNumber":"$cnNumber","refundMinor":${req.refundMinor}}""", req.reason, now)
        enqueueOutbox("CREDIT_NOTE", cn.creditNoteId, "CREDIT_NOTE_ISSUED", req.idempotencyKey, """{"creditNoteNumber":"$cnNumber","originalInvoiceId":"${orig.invoiceId}","refundTotalMinor":${req.refundMinor},"refundMode":"${cn.refundMode}"}""", now)
        cn
    }

    override suspend fun openOrUpdateKhataAccount(holderLabel: String, maskedContact: String, creditLimitMinor: Long, accountId: String?): LocalKhataAccountEntity = store.runInTransaction {
        require(creditLimitMinor >= 0 && holderLabel.isNotBlank())
        val existing = accountId?.let { store.findKhataAccount(it) }
        val entity = LocalKhataAccountEntity(
            khataAccountId = existing?.khataAccountId ?: (accountId ?: UuidV7.generate().toString()),
            holderLabel = holderLabel.trim(),
            maskedContact = maskedContact.trim(),
            creditLimitMinor = creditLimitMinor,
            currentBalanceMinor = existing?.currentBalanceMinor ?: 0L,
            updatedAtEpochMs = System.currentTimeMillis()
        )
        store.upsertKhataAccount(entity)
        entity
    }

    override suspend fun postKhataEntry(req: KhataTransactionRequest): LocalKhataLedgerEntity = store.runInTransaction {
        require(req.amountMinor > 0) { "Amount must be positive." }
        store.findKhataLedgerByIdempotency(req.idempotencyKey)?.let { return@runInTransaction it }

        val acc = store.findKhataAccount(req.khataAccountId)
            ?: throw IllegalStateException("KHATA_ACCOUNT_NOT_FOUND")
        val type = req.entryType.trim().uppercase()
        val delta = when (type) {
            "DEBIT" -> {
                check(acc.currentBalanceMinor + req.amountMinor <= acc.creditLimitMinor) {
                    "KHATA_LIMIT_EXCEEDED: ${acc.currentBalanceMinor + req.amountMinor} > ${acc.creditLimitMinor}."
                }
                req.amountMinor
            }
            "REPAYMENT" -> {
                check(acc.currentBalanceMinor - req.amountMinor >= 0L) {
                    "KHATA_OVERPAYMENT: Balance ${acc.currentBalanceMinor} < repayment ${req.amountMinor}."
                }
                -req.amountMinor
            }
            else -> throw IllegalArgumentException("Unsupported Khata entry type '$type'.")
        }

        val nextBal = acc.currentBalanceMinor + delta
        val seq = store.nextSequence("KHATA")
        val receipt = "KH-${seq.toString().padStart(6, '0')}"
        val now = System.currentTimeMillis()
        val ledger = LocalKhataLedgerEntity(
            entryId = UuidV7.generate().toString(),
            khataAccountId = acc.khataAccountId,
            invoiceId = req.invoiceId,
            shiftId = req.shiftId,
            receiptNumber = receipt,
            entryType = type,
            deltaMinor = delta,
            balanceAfterMinor = nextBal,
            tenderMode = req.tenderMode.trim().uppercase(),
            idempotencyKey = req.idempotencyKey,
            occurredAtEpochMs = now
        )

        store.upsertKhataAccount(acc.copy(currentBalanceMinor = nextBal, updatedAtEpochMs = now))
        store.insertKhataLedger(ledger)
        enqueueOutbox("KHATA", ledger.entryId, "KHATA_$type", req.idempotencyKey, """{"receiptNumber":"$receipt","entryType":"$type","deltaMinor":$delta,"balanceAfterMinor":$nextBal,"tenderMode":"${ledger.tenderMode}"}""", now)
        ledger
    }

    override suspend fun listKhataAccounts(): List<LocalKhataAccountEntity> = store.listKhataAccounts()

    override suspend fun issuePettyCash(req: StandalonePettyCashRequest): LocalPettyCashEntity = store.runInTransaction {
        require(req.amountMinor > 0 && req.reason.isNotBlank()) { "Positive petty cash amount and reason required." }
        store.findPettyCashByIdempotency(req.idempotencyKey)?.let { return@runInTransaction it }

        val seq = store.nextSequence("PETTY_CASH")
        val voucherNum = "PCV-${seq.toString().padStart(6, '0')}"
        val now = System.currentTimeMillis()
        val voucher = LocalPettyCashEntity(
            voucherId = UuidV7.generate().toString(),
            sequenceNumber = seq,
            voucherNumber = voucherNum,
            shiftId = req.shiftId,
            expenseCategory = req.expenseCategory.trim().uppercase(),
            amountMinor = req.amountMinor,
            reason = req.reason.trim(),
            actorUserId = req.actorUserId,
            idempotencyKey = req.idempotencyKey,
            occurredAtEpochMs = now
        )
        store.insertPettyCash(voucher)
        appendAudit(req.actorUserId, "PETTY_CASH_ISSUED", voucher.voucherId, "{}", """{"voucherNumber":"$voucherNum","amountMinor":${req.amountMinor}}""", req.reason, now)
        enqueueOutbox("PETTY_CASH", voucher.voucherId, "PETTY_CASH_VOUCHER", req.idempotencyKey, """{"voucherNumber":"$voucherNum","category":"${voucher.expenseCategory}","amountMinor":${req.amountMinor}}""", now)
        voucher
    }

    override suspend fun closeShiftBlind(shiftId: String, countedCashMinor: Long, operatorUserId: String): StandaloneShiftCloseReport = store.runInTransaction {
        val shift = store.findShift(shiftId) ?: throw IllegalStateException("SHIFT_NOT_FOUND")
        check(shift.status == "OPEN") { "SHIFT_ALREADY_CLOSED" }

        val payments = store.listPaymentsForShift(shiftId)
        val cashSales = payments.filter { it.tenderMode == "CASH" }.sumOf { it.amountMinor }
        val allShiftInvoices = store.listInvoicesAscending().filter { it.shiftId == shiftId }
        val grossSales = allShiftInvoices.sumOf { it.grandTotalMinor }

        val khataEntries = store.listKhataLedgerForShift(shiftId)
        val khataCash = khataEntries
            .filter { it.entryType == "REPAYMENT" && it.tenderMode == "CASH" }
            .sumOf { kotlin.math.abs(it.deltaMinor) }

        val creditNotes = store.listCreditNotesForShift(shiftId)
        val totalRefunds = creditNotes.sumOf { it.refundTotalMinor }
        val cashRefunds = creditNotes.filter { it.refundMode == "CASH" }.sumOf { it.refundTotalMinor }

        val pettyPayouts = store.listPettyCashForShift(shiftId).sumOf { it.amountMinor }

        val expectedCash = shift.openingFloatMinor + cashSales + khataCash - cashRefunds - pettyPayouts
        val variance = countedCashMinor - expectedCash
        val todaySalesRevenue = grossSales - totalRefunds
        val now = System.currentTimeMillis()

        store.saveShift(shift.copy(status = "CLOSED", expectedCashMinor = expectedCash, countedCashMinor = countedCashMinor, varianceMinor = variance, closedAtEpochMs = now))
        appendAudit(operatorUserId, "SHIFT_BLIND_CLOSED", shiftId, """{"openingFloatMinor":${shift.openingFloatMinor}}""", """{"expectedCashMinor":$expectedCash,"countedCashMinor":$countedCashMinor,"varianceMinor":$variance}""", "Blind shift close", now)
        enqueueOutbox("SHIFT", shiftId, "SHIFT_CLOSED", UuidV7.generate().toString(), """{"shiftId":"$shiftId","expectedCashMinor":$expectedCash,"countedCashMinor":$countedCashMinor,"varianceMinor":$variance,"todaySalesRevenueMinor":$todaySalesRevenue}""", now)

        StandaloneShiftCloseReport(
            shiftId = shiftId,
            openingFloatMinor = shift.openingFloatMinor,
            todaySalesRevenueMinor = todaySalesRevenue,
            cashSalesMinor = cashSales,
            khataCashCollectionsMinor = khataCash,
            cashRefundsMinor = cashRefunds,
            pettyCashPayoutsMinor = pettyPayouts,
            expectedCashDrawerMinor = expectedCash,
            countedCashMinor = countedCashMinor,
            varianceMinor = variance
        )
    }

    override suspend fun listInvoices(): List<LocalInvoiceEntity> = store.listInvoicesAscending()
    override suspend fun listAuditLogs(): List<LocalAuditLogEntity> = store.listAuditLogs()

    override suspend fun flushOutboxToCloud(transport: CloudOutboxBatchTransport): CloudOutboxFlushSummary {
        val pending = store.listPendingOutboxEvents().sortedBy { it.sequenceNo }
        var acked = 0
        for (ev in pending) {
            val ok = try {
                transport.pushOutboxEvent(ev)
            } catch (_: Throwable) {
                false
            }
            if (!ok) {
                store.updateOutboxEventStatus(ev.eventId, OutboxStatus.FAILED)
                val remaining = store.listPendingOutboxEvents().size
                return CloudOutboxFlushSummary(acked, remaining)
            }
            store.updateOutboxEventStatus(ev.eventId, OutboxStatus.ACKED)
            acked++
        }
        return CloudOutboxFlushSummary(acked, store.listPendingOutboxEvents().size)
    }

    override suspend fun verifyLocalIntegrityAndExportMigrationBundle(): MigrationReadinessReport {
        val allInvoices = store.listInvoicesAscending()
        var expectedPrev = "GENESIS-00000000"
        var hashValid = true
        var gapFree = true

        allInvoices.forEachIndexed { idx, inv ->
            if (inv.sequenceNumber != (idx + 1).toLong()) gapFree = false
            val recomputed = computeInvoiceHash(expectedPrev, inv.sequenceNumber, inv.invoiceNumber, inv.grandTotalMinor, inv.issuedAtEpochMs)
            if (inv.previousHashSha256 != expectedPrev || inv.invoiceHashSha256 != recomputed) hashValid = false
            expectedPrev = inv.invoiceHashSha256
        }

        val pending = store.listPendingOutboxEvents()
        return MigrationReadinessReport(hashValid, gapFree, allInvoices.size, pending.size, pending)
    }

    private suspend fun appendAudit(actorUserId: String, actionType: String, resourceId: String, beforeJson: String, afterJson: String, reason: String, now: Long) {
        store.insertAuditLog(
            LocalAuditLogEntity(
                auditId = UuidV7.generate().toString(),
                actorUserId = actorUserId,
                deviceId = deviceId,
                actionType = actionType,
                resourceId = resourceId,
                beforeJson = beforeJson,
                afterJson = afterJson,
                reason = reason,
                trustedTimestampEpochMs = now
            )
        )
    }

    private suspend fun enqueueOutbox(aggregateType: String, aggregateId: String, eventType: String, idempotencyKey: String, payloadJson: String, now: Long) {
        OfflineCachePiiSanitizer.assertZeroTier1Pii(payloadJson)
        val seq = store.nextSequence("OUTBOX_EVENT")
        store.enqueueOutboxEvent(
            LocalOutboxEventEntity(
                eventId = UuidV7.generate().toString(),
                sequenceNo = seq,
                tenantId = tenantId,
                outletId = outletId,
                aggregateType = aggregateType,
                aggregateId = aggregateId,
                eventType = eventType,
                payloadJson = payloadJson,
                idempotencyKey = idempotencyKey,
                status = OutboxStatus.PENDING,
                attemptCount = 0,
                createdAtEpochMs = now
            )
        )
    }

    companion object {
        fun computeInvoiceHash(
            previousHash: String,
            sequenceNumber: Long,
            invoiceNumber: String,
            grandTotalMinor: Long,
            issuedAtEpochMs: Long
        ): String {
            val raw = "$previousHash|$sequenceNumber|$invoiceNumber|$grandTotalMinor|$issuedAtEpochMs"
            val digest = MessageDigest.getInstance("SHA-256").digest(raw.toByteArray(StandardCharsets.UTF_8))
            return digest.joinToString("") { "%02x".format(it) }
        }
    }
}
