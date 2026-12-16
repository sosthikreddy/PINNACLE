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

package com.pinnacle.captain

import com.pinnacle.core.database.Conflict86Prompt
import com.pinnacle.core.database.OfflineBannerState
import com.pinnacle.core.database.OutboxFlushReport
import com.pinnacle.core.database.OutboxSyncCoordinator
import com.pinnacle.core.network.AndroidAppProfile
import com.pinnacle.core.network.RbacAppRoleGuard
import com.pinnacle.core.network.RoleCheckResult
import com.pinnacle.core.network.StaffSessionIdentity
import kotlinx.coroutines.flow.StateFlow
import java.util.UUID

class CaptainOrderController(
    private val outbox: OutboxSyncCoordinator
) {
    val bannerState: StateFlow<OfflineBannerState> = outbox.bannerState
    val conflictPrompts: StateFlow<List<Conflict86Prompt>> = outbox.conflicts

    val hasBillingSettlementAccess: Boolean = false
    val hasRefundAccess: Boolean = false
    val hasPostKotVoidAccess: Boolean = false
    val hasPreKotVoidAccess: Boolean = true
    val hasAdminAccess: Boolean = false
    val hasPiiRevealAccess: Boolean = false

    var lastKotDisplayNumber: String? = null
        private set
    var activeOperatorDisplayName: String = "Captain"
        private set

    fun switchOperatorDisplay(fullName: String) {
        if (fullName.isNotBlank()) activeOperatorDisplayName = fullName.trim()
    }

    fun recordDailyKotIssued(kotDisplayNumber: String) {
        if (kotDisplayNumber.isNotBlank()) lastKotDisplayNumber = kotDisplayNumber.trim()
    }

    fun signIn(identity: StaffSessionIdentity, outletId: UUID): RoleCheckResult =
        RbacAppRoleGuard.authorizeAppEntry(AndroidAppProfile.CAPTAIN_FLOOR, identity, outletId)

    suspend fun fireCourseKot(
        outletId: UUID,
        orderId: UUID,
        tableLabel: String,
        itemId: String,
        itemTitle: String,
        quantity: Int,
        courseNumber: Int,
        hubOfflineNow: Boolean
    ) {
        outbox.enqueueOfflineMutation(
            outletId = outletId.toString(),
            orderId = orderId.toString(),
            tableLabel = tableLabel,
            operationType = "FIRE_KOT",
            itemId = itemId,
            itemTitle = itemTitle,
            quantity = quantity,
            payloadJson = """{"course":$courseNumber,"table":"$tableLabel"}""",
            hubOfflineNow = hubOfflineNow
        )
    }

    suspend fun syncOnReconnect(): OutboxFlushReport = outbox.flushFifo()

    suspend fun resolve86Conflict(idempotencyKey: String) {
        outbox.dismissOrResolveConflict(idempotencyKey)
    }
}
