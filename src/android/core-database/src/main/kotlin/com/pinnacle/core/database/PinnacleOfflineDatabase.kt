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
        CachedKdsTicketEntity::class
    ],
    version = 1,
    exportSchema = false
)
abstract class PinnacleOfflineDatabase : RoomDatabase() {
    abstract fun outboxDao(): OutboxDao
    abstract fun menuCacheDao(): MenuCacheDao
    abstract fun kdsTicketCacheDao(): KdsTicketCacheDao

    companion object {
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
                .build()
        }
    }
}
