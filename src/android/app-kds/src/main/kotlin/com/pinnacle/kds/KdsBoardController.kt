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

package com.pinnacle.kds

import com.pinnacle.core.network.AndroidAppProfile
import com.pinnacle.core.network.RbacAppRoleGuard
import com.pinnacle.core.network.RoleCheckResult
import com.pinnacle.core.network.StaffSessionIdentity
import com.pinnacle.core.ui.AccessibleSlaFormatter
import com.pinnacle.core.ui.AccessibleSlaStatus
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.util.UUID

data class KdsLineItem(
    val kitchenItemName: String,
    val quantity: Int,
    val modifiers: List<String>
)

/**
 * Kitchen ticket UI card strictly stripped of pricing, tax, and customer PII.
 */
data class KdsTicketUiCard(
    val kotId: String,
    val orderNumber: String,
    val tableLabel: String,
    val stationId: String,
    val lines: List<KdsLineItem>,
    val elapsedSeconds: Long,
    val slaTargetSeconds: Int,
    val isRush: Boolean,
    val isBumped: Boolean = false,
    val kotDisplayNumber: String = "",
    val expoPacingStatus: String = "RELEASED_TO_FIRE",
    val holdSecondsRemaining: Int = 0
) {
    fun slaBadge(): AccessibleSlaStatus = AccessibleSlaFormatter.format(elapsedSeconds, slaTargetSeconds)
}

class KdsBoardController {
    val hasPricingOrCustomerPii: Boolean = false

    private val _tickets = MutableStateFlow<List<KdsTicketUiCard>>(emptyList())
    val tickets: StateFlow<List<KdsTicketUiCard>> = _tickets.asStateFlow()

    private val _marked86Skus = MutableStateFlow<Set<String>>(emptySet())
    val marked86Skus: StateFlow<Set<String>> = _marked86Skus.asStateFlow()

    fun signIn(identity: StaffSessionIdentity, outletId: UUID): RoleCheckResult =
        RbacAppRoleGuard.authorizeAppEntry(AndroidAppProfile.KDS_KITCHEN, identity, outletId)

    fun loadStationTickets(items: List<KdsTicketUiCard>) {
        _tickets.value = items
    }

    fun bumpTicket(kotId: String) {
        _tickets.value = _tickets.value.map { if (it.kotId == kotId) it.copy(isBumped = true) else it }
    }

    fun recallLastBumped(): Boolean {
        val lastBumped = _tickets.value.lastOrNull { it.isBumped } ?: return false
        _tickets.value = _tickets.value.map { if (it.kotId == lastBumped.kotId) it.copy(isBumped = false) else it }
        return true
    }

    fun toggle86Item(skuKey: String) {
        val current = _marked86Skus.value.toMutableSet()
        if (!current.add(skuKey)) current.remove(skuKey)
        _marked86Skus.value = current
    }

    fun computeAllDayPrepCounts(stationId: String? = null): Map<String, Int> {
        val totals = linkedMapOf<String, Int>()
        _tickets.value
            .filter { !it.isBumped && (stationId == null || it.stationId == stationId) }
            .flatMap { it.lines }
            .forEach { line ->
                totals[line.kitchenItemName] = (totals[line.kitchenItemName] ?: 0) + line.quantity
            }
        return totals
    }

    fun isStationOverloaded(stationId: String, maxPendingKots: Int = 6): Boolean =
        _tickets.value.count { !it.isBumped && it.stationId.equals(stationId, ignoreCase = true) } > maxPendingKots

    fun releaseHeldCourseOnExpo(kotId: String) {
        _tickets.value = _tickets.value.map {
            if (it.kotId == kotId) it.copy(expoPacingStatus = "RELEASED_TO_FIRE", holdSecondsRemaining = 0) else it
        }
    }

    fun markTrayReadyForWaiter(kotId: String) {
        _tickets.value = _tickets.value.map {
            if (it.kotId == kotId) it.copy(expoPacingStatus = "READY_FOR_PICKUP", holdSecondsRemaining = 0) else it
        }
    }
}
