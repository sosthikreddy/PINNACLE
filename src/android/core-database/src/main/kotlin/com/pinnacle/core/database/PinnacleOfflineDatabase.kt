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
import androidx.room.Dao
import androidx.room.Database
import androidx.room.Entity
import androidx.room.Index
import androidx.room.Insert
import androidx.room.OnConflictStrategy
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.Room
import androidx.room.RoomDatabase
import androidx.room.migration.Migration
import androidx.sqlite.db.SupportSQLiteDatabase
import kotlinx.coroutines.flow.Flow
import net.zetetic.database.sqlcipher.SupportOpenHelperFactory

@Entity(
    tableName = "offline_outbox",
    indices = [
        Index(value = ["sequenceNo"], unique = true),
        Index(value = ["idempotencyKey"], unique = true)
    ]
)
data class OfflineOutboxEntity(
    @PrimaryKey(autoGenerate = true) val id: Long = 0,
    val sequenceNo: Long,
    val idempotencyKey: String,
    val outletId: String,
    val orderId: String,
    val tableLabel: String,
    val operationType: String,
    val itemId: String,
    val itemTitle: String,
    val quantity: Int,
    val payloadJson: String,
    val status: String,
    val conflictReason: String? = null,
    val createdAtEpochMs: Long,
    val attemptCount: Int = 0
)

@Entity(tableName = "cached_menu_items")
data class CachedMenuItemEntity(
    @PrimaryKey val itemId: String,
    val categoryName: String,
    val title: String,
    val priceMinor: Long,
    val currencyCode: String,
    val taxGroupCode: String,
    val isAvailable86: Boolean,
    val thumbEtagSha256: String
)

/**
 * Strictly omits pricing, currency totals, and customer PII from KDS storage.
 */
@Entity(tableName = "cached_kds_tickets")
data class CachedKdsTicketEntity(
    @PrimaryKey val kotId: String,
    val orderNumber: String,
    val tableLabel: String,
    val stationId: String,
    val itemsSummaryJson: String,
    val firedUnixUtc: Long,
    val slaTargetSeconds: Int,
    val isRush: Boolean,
    val status: String
)

@Dao
interface OutboxDao {
    @Insert(onConflict = OnConflictStrategy.ABORT)
    suspend fun enqueue(entry: OfflineOutboxEntity): Long

    @Query("SELECT * FROM offline_outbox WHERE status IN ('PENDING', 'FAILED') ORDER BY sequenceNo ASC")
    suspend fun getFlushableFifo(): List<OfflineOutboxEntity>

    @Query("SELECT * FROM offline_outbox WHERE status != 'ACKED' ORDER BY sequenceNo ASC")
    fun observePending(): Flow<List<OfflineOutboxEntity>>

    @Query("UPDATE offline_outbox SET status = :status, conflictReason = :conflictReason, attemptCount = attemptCount + 1 WHERE idempotencyKey = :idempotencyKey")
    suspend fun updateStatus(idempotencyKey: String, status: String, conflictReason: String?)

    @Query("DELETE FROM offline_outbox WHERE status = 'ACKED' AND createdAtEpochMs < :cutoffEpochMs")
    suspend fun pruneAcked(cutoffEpochMs: Long)
}

@Dao
interface MenuCacheDao {
    @Insert(onConflict = OnConflictStrategy.REPLACE)
    suspend fun upsertAll(items: List<CachedMenuItemEntity>)

    @Query("SELECT * FROM cached_menu_items ORDER BY categoryName, title")
    fun observeAll(): Flow<List<CachedMenuItemEntity>>

    @Query("UPDATE cached_menu_items SET isAvailable86 = :is86 WHERE itemId = :itemId")
    suspend fun update86Flag(itemId: String, is86: Boolean)
}

@Dao
interface KdsTicketCacheDao {
    @Insert(onConflict = OnConflictStrategy.REPLACE)
    suspend fun upsertAll(tickets: List<CachedKdsTicketEntity>)

    @Query("SELECT * FROM cached_kds_tickets WHERE stationId = :stationId ORDER BY firedUnixUtc ASC")
    fun observeByStation(stationId: String): Flow<List<CachedKdsTicketEntity>>
}

@Database(
    entities = [
        OfflineOutboxEntity::class,
        CachedMenuItemEntity::class,
        CachedKdsTicketEntity::class,
        LocalPosItemEntity::class,
        LocalInvoiceEntity::class,
        LocalInvoiceItemEntity::class,
        LocalPaymentEntity::class,
        LocalCreditNoteEntity::class,
        LocalKhataAccountEntity::class,
        LocalKhataLedgerEntity::class,
        LocalPettyCashEntity::class,
        LocalAuditLogEntity::class,
        LocalOutboxEventEntity::class,
        LocalShiftEntity::class,
        LocalSequenceEntity::class
    ],
    version = 2,
    exportSchema = false
)
abstract class PinnacleOfflineDatabase : RoomDatabase() {
    abstract fun outboxDao(): OutboxDao
    abstract fun menuCacheDao(): MenuCacheDao
    abstract fun kdsTicketCacheDao(): KdsTicketCacheDao
    abstract fun standalonePosDao(): StandalonePosDao

    companion object {
        val MIGRATION_1_2: Migration = object : Migration(1, 2) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL("""CREATE TABLE IF NOT EXISTS `items` (`itemId` TEXT NOT NULL PRIMARY KEY, `sku` TEXT NOT NULL, `title` TEXT NOT NULL, `categoryName` TEXT NOT NULL, `unitPriceMinor` INTEGER NOT NULL, `taxRateBps` INTEGER NOT NULL, `hsnSacCode` TEXT NOT NULL, `tileColorHex` INTEGER NOT NULL, `isAvailable86` INTEGER NOT NULL, `updatedAtEpochMs` INTEGER NOT NULL)""")
                db.execSQL("""CREATE TABLE IF NOT EXISTS `invoices` (`invoiceId` TEXT NOT NULL PRIMARY KEY, `sequenceNumber` INTEGER NOT NULL, `invoiceNumber` TEXT NOT NULL, `tenantId` TEXT NOT NULL, `outletId` TEXT NOT NULL, `shiftId` TEXT NOT NULL, `subtotalMinor` INTEGER NOT NULL, `taxTotalMinor` INTEGER NOT NULL, `discountMinor` INTEGER NOT NULL, `grandTotalMinor` INTEGER NOT NULL, `previousHashSha256` TEXT NOT NULL, `invoiceHashSha256` TEXT NOT NULL, `status` TEXT NOT NULL, `isImmutable` INTEGER NOT NULL, `idempotencyKey` TEXT NOT NULL, `issuedAtEpochMs` INTEGER NOT NULL)""")
                db.execSQL("""CREATE UNIQUE INDEX IF NOT EXISTS `index_invoices_sequenceNumber` ON `invoices` (`sequenceNumber`)""")
                db.execSQL("""CREATE UNIQUE INDEX IF NOT EXISTS `index_invoices_invoiceNumber` ON `invoices` (`invoiceNumber`)""")
                db.execSQL("""CREATE UNIQUE INDEX IF NOT EXISTS `index_invoices_idempotencyKey` ON `invoices` (`idempotencyKey`)""")
                db.execSQL("""CREATE TABLE IF NOT EXISTS `invoice_items` (`lineId` TEXT NOT NULL PRIMARY KEY, `invoiceId` TEXT NOT NULL, `itemId` TEXT NOT NULL, `itemTitle` TEXT NOT NULL, `quantity` INTEGER NOT NULL, `unitPriceMinor` INTEGER NOT NULL, `taxableMinor` INTEGER NOT NULL, `taxMinor` INTEGER NOT NULL, `lineTotalMinor` INTEGER NOT NULL)""")
                db.execSQL("""CREATE INDEX IF NOT EXISTS `index_invoice_items_invoiceId` ON `invoice_items` (`invoiceId`)""")
                db.execSQL("""CREATE TABLE IF NOT EXISTS `payments` (`paymentId` TEXT NOT NULL PRIMARY KEY, `invoiceId` TEXT NOT NULL, `shiftId` TEXT NOT NULL, `tenderMode` TEXT NOT NULL, `amountMinor` INTEGER NOT NULL, `gatewayRef` TEXT NOT NULL, `paidAtEpochMs` INTEGER NOT NULL)""")
                db.execSQL("""CREATE INDEX IF NOT EXISTS `index_payments_invoiceId` ON `payments` (`invoiceId`)""")
                db.execSQL("""CREATE INDEX IF NOT EXISTS `index_payments_shiftId` ON `payments` (`shiftId`)""")
                db.execSQL("""CREATE TABLE IF NOT EXISTS `credit_notes` (`creditNoteId` TEXT NOT NULL PRIMARY KEY, `sequenceNumber` INTEGER NOT NULL, `creditNoteNumber` TEXT NOT NULL, `originalInvoiceId` TEXT NOT NULL, `shiftId` TEXT NOT NULL, `refundMode` TEXT NOT NULL, `refundTotalMinor` INTEGER NOT NULL, `reason` TEXT NOT NULL, `idempotencyKey` TEXT NOT NULL, `issuedAtEpochMs` INTEGER NOT NULL)""")
                db.execSQL("""CREATE UNIQUE INDEX IF NOT EXISTS `index_credit_notes_sequenceNumber` ON `credit_notes` (`sequenceNumber`)""")
                db.execSQL("""CREATE UNIQUE INDEX IF NOT EXISTS `index_credit_notes_creditNoteNumber` ON `credit_notes` (`creditNoteNumber`)""")
                db.execSQL("""CREATE UNIQUE INDEX IF NOT EXISTS `index_credit_notes_idempotencyKey` ON `credit_notes` (`idempotencyKey`)""")
                db.execSQL("""CREATE TABLE IF NOT EXISTS `khata_accounts` (`khataAccountId` TEXT NOT NULL PRIMARY KEY, `holderLabel` TEXT NOT NULL, `maskedContact` TEXT NOT NULL, `creditLimitMinor` INTEGER NOT NULL, `currentBalanceMinor` INTEGER NOT NULL, `updatedAtEpochMs` INTEGER NOT NULL)""")
                db.execSQL("""CREATE TABLE IF NOT EXISTS `khata_ledger` (`entryId` TEXT NOT NULL PRIMARY KEY, `khataAccountId` TEXT NOT NULL, `invoiceId` TEXT, `shiftId` TEXT NOT NULL, `receiptNumber` TEXT NOT NULL, `entryType` TEXT NOT NULL, `deltaMinor` INTEGER NOT NULL, `balanceAfterMinor` INTEGER NOT NULL, `tenderMode` TEXT NOT NULL, `idempotencyKey` TEXT NOT NULL, `occurredAtEpochMs` INTEGER NOT NULL)""")
                db.execSQL("""CREATE INDEX IF NOT EXISTS `index_khata_ledger_khataAccountId` ON `khata_ledger` (`khataAccountId`)""")
                db.execSQL("""CREATE UNIQUE INDEX IF NOT EXISTS `index_khata_ledger_receiptNumber` ON `khata_ledger` (`receiptNumber`)""")
                db.execSQL("""CREATE UNIQUE INDEX IF NOT EXISTS `index_khata_ledger_idempotencyKey` ON `khata_ledger` (`idempotencyKey`)""")
                db.execSQL("""CREATE TABLE IF NOT EXISTS `petty_cash` (`voucherId` TEXT NOT NULL PRIMARY KEY, `sequenceNumber` INTEGER NOT NULL, `voucherNumber` TEXT NOT NULL, `shiftId` TEXT NOT NULL, `expenseCategory` TEXT NOT NULL, `amountMinor` INTEGER NOT NULL, `reason` TEXT NOT NULL, `actorUserId` TEXT NOT NULL, `idempotencyKey` TEXT NOT NULL, `occurredAtEpochMs` INTEGER NOT NULL)""")
                db.execSQL("""CREATE UNIQUE INDEX IF NOT EXISTS `index_petty_cash_voucherNumber` ON `petty_cash` (`voucherNumber`)""")
                db.execSQL("""CREATE UNIQUE INDEX IF NOT EXISTS `index_petty_cash_idempotencyKey` ON `petty_cash` (`idempotencyKey`)""")
                db.execSQL("""CREATE TABLE IF NOT EXISTS `audit_log` (`auditId` TEXT NOT NULL PRIMARY KEY, `actorUserId` TEXT NOT NULL, `deviceId` TEXT NOT NULL, `actionType` TEXT NOT NULL, `resourceId` TEXT NOT NULL, `beforeJson` TEXT NOT NULL, `afterJson` TEXT NOT NULL, `reason` TEXT NOT NULL, `trustedTimestampEpochMs` INTEGER NOT NULL)""")
                db.execSQL("""CREATE TABLE IF NOT EXISTS `outbox_events` (`eventId` TEXT NOT NULL PRIMARY KEY, `sequenceNo` INTEGER NOT NULL, `tenantId` TEXT NOT NULL, `outletId` TEXT NOT NULL, `aggregateType` TEXT NOT NULL, `aggregateId` TEXT NOT NULL, `eventType` TEXT NOT NULL, `payloadJson` TEXT NOT NULL, `idempotencyKey` TEXT NOT NULL, `status` TEXT NOT NULL, `attemptCount` INTEGER NOT NULL, `createdAtEpochMs` INTEGER NOT NULL)""")
                db.execSQL("""CREATE UNIQUE INDEX IF NOT EXISTS `index_outbox_events_sequenceNo` ON `outbox_events` (`sequenceNo`)""")
                db.execSQL("""CREATE UNIQUE INDEX IF NOT EXISTS `index_outbox_events_idempotencyKey` ON `outbox_events` (`idempotencyKey`)""")
                db.execSQL("""CREATE TABLE IF NOT EXISTS `local_shifts` (`shiftId` TEXT NOT NULL PRIMARY KEY, `outletId` TEXT NOT NULL, `operatorUserId` TEXT NOT NULL, `openingFloatMinor` INTEGER NOT NULL, `status` TEXT NOT NULL, `expectedCashMinor` INTEGER NOT NULL, `countedCashMinor` INTEGER NOT NULL, `varianceMinor` INTEGER NOT NULL, `openedAtEpochMs` INTEGER NOT NULL, `closedAtEpochMs` INTEGER)""")
                db.execSQL("""CREATE TABLE IF NOT EXISTS `sequence_state` (`scopeKey` TEXT NOT NULL PRIMARY KEY, `lastSeq` INTEGER NOT NULL)""")
            }
        }

        private val immutableLedgerCallback = object : Callback() {
            override fun onOpen(db: SupportSQLiteDatabase) {
                super.onOpen(db)
                val immutableTables = listOf("invoices", "credit_notes", "khata_ledger", "petty_cash", "audit_log")
                for (tbl in immutableTables) {
                    db.execSQL("CREATE TRIGGER IF NOT EXISTS trg_${tbl}_no_update BEFORE UPDATE ON `$tbl` BEGIN SELECT RAISE(ABORT, 'IMMUTABLE_RECORD'); END;")
                    db.execSQL("CREATE TRIGGER IF NOT EXISTS trg_${tbl}_no_delete BEFORE DELETE ON `$tbl` BEGIN SELECT RAISE(ABORT, 'IMMUTABLE_RECORD'); END;")
                }
            }
        }

        fun openEncrypted(context: Context, dbName: String = "pinnacle_offline.db"): PinnacleOfflineDatabase {
            System.loadLibrary("sqlcipher")
            val passphrase = SqlCipherKeyVault.getOrCreateDatabasePassphrase(context.applicationContext)
            val factory = SupportOpenHelperFactory(passphrase)
            return Room.databaseBuilder(
                context.applicationContext,
                PinnacleOfflineDatabase::class.java,
                dbName
            )
                .openHelperFactory(factory)
                .addMigrations(MIGRATION_1_2)
                .addCallback(immutableLedgerCallback)
                .build()
        }
    }
}
