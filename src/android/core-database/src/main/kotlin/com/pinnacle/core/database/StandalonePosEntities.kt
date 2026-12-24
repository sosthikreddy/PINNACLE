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

import androidx.room.Dao
import androidx.room.Entity
import androidx.room.Index
import androidx.room.Insert
import androidx.room.OnConflictStrategy
import androidx.room.PrimaryKey
import androidx.room.Query
import kotlinx.coroutines.flow.Flow

@Entity(tableName = "items")
data class LocalPosItemEntity(
    @PrimaryKey val itemId: String,
    val sku: String,
    val title: String,
    val categoryName: String,
    val unitPriceMinor: Long,
    val taxRateBps: Int,
    val hsnSacCode: String,
    val tileColorHex: Long,
    val isAvailable86: Boolean,
    val updatedAtEpochMs: Long
)

@Entity(
    tableName = "invoices",
    indices = [
        Index(value = ["sequenceNumber"], unique = true),
        Index(value = ["invoiceNumber"], unique = true),
        Index(value = ["idempotencyKey"], unique = true)
    ]
)
data class LocalInvoiceEntity(
    @PrimaryKey val invoiceId: String,
    val sequenceNumber: Long,
    val invoiceNumber: String,
    val tenantId: String,
    val outletId: String,
    val shiftId: String,
    val subtotalMinor: Long,
    val taxTotalMinor: Long,
    val discountMinor: Long,
    val grandTotalMinor: Long,
    val previousHashSha256: String,
    val invoiceHashSha256: String,
    val status: String,
    val isImmutable: Boolean,
    val idempotencyKey: String,
    val issuedAtEpochMs: Long
)

@Entity(
    tableName = "invoice_items",
    indices = [Index(value = ["invoiceId"])]
)
data class LocalInvoiceItemEntity(
    @PrimaryKey val lineId: String,
    val invoiceId: String,
    val itemId: String,
    val itemTitle: String,
    val quantity: Int,
    val unitPriceMinor: Long,
    val taxableMinor: Long,
    val taxMinor: Long,
    val lineTotalMinor: Long
)

@Entity(
    tableName = "payments",
    indices = [Index(value = ["invoiceId"]), Index(value = ["shiftId"])]
)
data class LocalPaymentEntity(
    @PrimaryKey val paymentId: String,
    val invoiceId: String,
    val shiftId: String,
    val tenderMode: String,
    val amountMinor: Long,
    val gatewayRef: String,
    val paidAtEpochMs: Long
)

@Entity(
    tableName = "credit_notes",
    indices = [
        Index(value = ["sequenceNumber"], unique = true),
        Index(value = ["creditNoteNumber"], unique = true),
        Index(value = ["idempotencyKey"], unique = true)
    ]
)
data class LocalCreditNoteEntity(
    @PrimaryKey val creditNoteId: String,
    val sequenceNumber: Long,
    val creditNoteNumber: String,
    val originalInvoiceId: String,
    val shiftId: String,
    val refundMode: String,
    val refundTotalMinor: Long,
    val reason: String,
    val idempotencyKey: String,
    val issuedAtEpochMs: Long
)

@Entity(tableName = "khata_accounts")
data class LocalKhataAccountEntity(
    @PrimaryKey val khataAccountId: String,
    val holderLabel: String,
    val maskedContact: String,
    val creditLimitMinor: Long,
    val currentBalanceMinor: Long,
    val updatedAtEpochMs: Long
)

@Entity(
    tableName = "khata_ledger",
    indices = [
        Index(value = ["khataAccountId"]),
        Index(value = ["receiptNumber"], unique = true),
        Index(value = ["idempotencyKey"], unique = true)
    ]
)
data class LocalKhataLedgerEntity(
    @PrimaryKey val entryId: String,
    val khataAccountId: String,
    val invoiceId: String?,
    val shiftId: String,
    val receiptNumber: String,
    val entryType: String,
    val deltaMinor: Long,
    val balanceAfterMinor: Long,
    val tenderMode: String,
    val idempotencyKey: String,
    val occurredAtEpochMs: Long
)

@Entity(
    tableName = "petty_cash",
    indices = [
        Index(value = ["voucherNumber"], unique = true),
        Index(value = ["idempotencyKey"], unique = true)
    ]
)
data class LocalPettyCashEntity(
    @PrimaryKey val voucherId: String,
    val sequenceNumber: Long,
    val voucherNumber: String,
    val shiftId: String,
    val expenseCategory: String,
    val amountMinor: Long,
    val reason: String,
    val actorUserId: String,
    val idempotencyKey: String,
    val occurredAtEpochMs: Long
)

@Entity(tableName = "audit_log")
data class LocalAuditLogEntity(
    @PrimaryKey val auditId: String,
    val actorUserId: String,
    val deviceId: String,
    val actionType: String,
    val resourceId: String,
    val beforeJson: String,
    val afterJson: String,
    val reason: String,
    val trustedTimestampEpochMs: Long
)

@Entity(
    tableName = "outbox_events",
    indices = [
        Index(value = ["sequenceNo"], unique = true),
        Index(value = ["idempotencyKey"], unique = true)
    ]
)
data class LocalOutboxEventEntity(
    @PrimaryKey val eventId: String,
    val sequenceNo: Long,
    val tenantId: String,
    val outletId: String,
    val aggregateType: String,
    val aggregateId: String,
    val eventType: String,
    val payloadJson: String,
    val idempotencyKey: String,
    val status: String,
    val attemptCount: Int,
    val createdAtEpochMs: Long
)

@Entity(tableName = "local_shifts")
data class LocalShiftEntity(
    @PrimaryKey val shiftId: String,
    val outletId: String,
    val operatorUserId: String,
    val openingFloatMinor: Long,
    val status: String,
    val expectedCashMinor: Long,
    val countedCashMinor: Long,
    val varianceMinor: Long,
    val openedAtEpochMs: Long,
    val closedAtEpochMs: Long?
)

@Entity(tableName = "sequence_state")
data class LocalSequenceEntity(
    @PrimaryKey val scopeKey: String,
    val lastSeq: Long
)

@Dao
interface StandalonePosDao {
    @Insert(onConflict = OnConflictStrategy.REPLACE)
    suspend fun upsertItems(items: List<LocalPosItemEntity>)

    @Query("SELECT * FROM items ORDER BY categoryName, title")
    fun observeItems(): Flow<List<LocalPosItemEntity>>

    @Query("SELECT * FROM items ORDER BY categoryName, title")
    suspend fun listItems(): List<LocalPosItemEntity>

    @Query("SELECT * FROM sequence_state WHERE scopeKey = :scope")
    suspend fun getSequence(scope: String): LocalSequenceEntity?

    @Insert(onConflict = OnConflictStrategy.REPLACE)
    suspend fun saveSequence(seq: LocalSequenceEntity)

    @Insert(onConflict = OnConflictStrategy.ABORT)
    suspend fun insertInvoice(invoice: LocalInvoiceEntity)

    @Query("SELECT * FROM invoices WHERE idempotencyKey = :key LIMIT 1")
    suspend fun findInvoiceByIdempotency(key: String): LocalInvoiceEntity?

    @Query("SELECT * FROM invoices WHERE invoiceId = :invoiceId LIMIT 1")
    suspend fun findInvoiceById(invoiceId: String): LocalInvoiceEntity?

    @Query("SELECT * FROM invoices ORDER BY sequenceNumber DESC LIMIT 1")
    suspend fun getLatestInvoice(): LocalInvoiceEntity?

    @Query("SELECT * FROM invoices ORDER BY sequenceNumber ASC")
    suspend fun listInvoicesAscending(): List<LocalInvoiceEntity>

    @Insert(onConflict = OnConflictStrategy.ABORT)
    suspend fun insertInvoiceItems(lines: List<LocalInvoiceItemEntity>)

    @Query("SELECT * FROM invoice_items WHERE invoiceId = :invoiceId")
    suspend fun listInvoiceItems(invoiceId: String): List<LocalInvoiceItemEntity>

    @Insert(onConflict = OnConflictStrategy.ABORT)
    suspend fun insertPayments(payments: List<LocalPaymentEntity>)

    @Query("SELECT * FROM payments WHERE shiftId = :shiftId")
    suspend fun listPaymentsForShift(shiftId: String): List<LocalPaymentEntity>

    @Query("SELECT * FROM payments WHERE invoiceId = :invoiceId")
    suspend fun listPaymentsForInvoice(invoiceId: String): List<LocalPaymentEntity>

    @Insert(onConflict = OnConflictStrategy.ABORT)
    suspend fun insertCreditNote(cn: LocalCreditNoteEntity)

    @Query("SELECT * FROM credit_notes WHERE idempotencyKey = :key LIMIT 1")
    suspend fun findCreditNoteByIdempotency(key: String): LocalCreditNoteEntity?

    @Query("SELECT COALESCE(SUM(refundTotalMinor), 0) FROM credit_notes WHERE originalInvoiceId = :invoiceId")
    suspend fun sumCreditNotesForInvoice(invoiceId: String): Long

    @Query("SELECT * FROM credit_notes WHERE shiftId = :shiftId")
    suspend fun listCreditNotesForShift(shiftId: String): List<LocalCreditNoteEntity>

    @Insert(onConflict = OnConflictStrategy.REPLACE)
    suspend fun upsertKhataAccount(account: LocalKhataAccountEntity)

    @Query("SELECT * FROM khata_accounts WHERE khataAccountId = :id LIMIT 1")
    suspend fun findKhataAccount(id: String): LocalKhataAccountEntity?

    @Query("SELECT * FROM khata_accounts ORDER BY holderLabel ASC")
    suspend fun listKhataAccounts(): List<LocalKhataAccountEntity>

    @Insert(onConflict = OnConflictStrategy.ABORT)
    suspend fun insertKhataLedger(entry: LocalKhataLedgerEntity)

    @Query("SELECT * FROM khata_ledger WHERE idempotencyKey = :key LIMIT 1")
    suspend fun findKhataLedgerByIdempotency(key: String): LocalKhataLedgerEntity?

    @Query("SELECT * FROM khata_ledger WHERE shiftId = :shiftId")
    suspend fun listKhataLedgerForShift(shiftId: String): List<LocalKhataLedgerEntity>

    @Insert(onConflict = OnConflictStrategy.ABORT)
    suspend fun insertPettyCash(voucher: LocalPettyCashEntity)

    @Query("SELECT * FROM petty_cash WHERE idempotencyKey = :key LIMIT 1")
    suspend fun findPettyCashByIdempotency(key: String): LocalPettyCashEntity?

    @Query("SELECT * FROM petty_cash WHERE shiftId = :shiftId")
    suspend fun listPettyCashForShift(shiftId: String): List<LocalPettyCashEntity>

    @Insert(onConflict = OnConflictStrategy.ABORT)
    suspend fun insertAuditLog(entry: LocalAuditLogEntity)

    @Query("SELECT * FROM audit_log ORDER BY trustedTimestampEpochMs ASC")
    suspend fun listAuditLogs(): List<LocalAuditLogEntity>

    @Insert(onConflict = OnConflictStrategy.ABORT)
    suspend fun enqueueOutboxEvent(event: LocalOutboxEventEntity)

    @Query("SELECT * FROM outbox_events WHERE status != 'ACKED' ORDER BY sequenceNo ASC")
    suspend fun listPendingOutboxEvents(): List<LocalOutboxEventEntity>

    @Query("UPDATE outbox_events SET status = :status, attemptCount = attemptCount + 1 WHERE eventId = :eventId")
    suspend fun updateOutboxEventStatus(eventId: String, status: String)

    @Insert(onConflict = OnConflictStrategy.REPLACE)
    suspend fun saveShift(shift: LocalShiftEntity)

    @Query("SELECT * FROM local_shifts WHERE outletId = :outletId AND status = 'OPEN' ORDER BY openedAtEpochMs DESC LIMIT 1")
    suspend fun getOpenShift(outletId: String): LocalShiftEntity?

    @Query("SELECT * FROM local_shifts WHERE shiftId = :shiftId LIMIT 1")
    suspend fun findShift(shiftId: String): LocalShiftEntity?
}
