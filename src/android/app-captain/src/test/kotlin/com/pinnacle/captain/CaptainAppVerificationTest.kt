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

import com.pinnacle.core.database.HubDispatchOutcome
import com.pinnacle.core.database.HubOutboxTransport
import com.pinnacle.core.database.InMemoryEncryptedOutboxStore
import com.pinnacle.core.database.OfflineOutboxEntity
import com.pinnacle.core.database.OutboxSyncCoordinator
import com.pinnacle.core.network.AndroidStaffRole
import com.pinnacle.core.network.RbacAppRoleGuard
import com.pinnacle.core.network.StaffSessionIdentity
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.UUID

class CaptainAppVerificationTest {
    private val tenantId = UUID.randomUUID()
    private val outletA = UUID.randomUUID()

    @Test
    fun captain_app_enforces_role_lock_no_billing_and_resolves_86_conflict_prompt() = runTest {
        val store = InMemoryEncryptedOutboxStore()
        var isHubOnline = false
        val sku86Set = mutableSetOf<String>()
        val seenKeys = mutableSetOf<String>()
        val deliveredOrder = mutableListOf<Long>()

        val transport = object : HubOutboxTransport {
            override suspend fun submitMutation(mutation: OfflineOutboxEntity): HubDispatchOutcome {
                if (!isHubOnline) return HubDispatchOutcome.TransientNetworkError("OFFLINE")
                if (mutation.itemId in sku86Set) {
                    return HubDispatchOutcome.Conflict86(mutation.itemId, mutation.itemTitle, "Item 86'd by Kitchen")
                }
                if (seenKeys.add(mutation.idempotencyKey)) {
                    deliveredOrder.add(mutation.sequenceNo)
                }
                return HubDispatchOutcome.Acked("kot-${mutation.sequenceNo}")
            }
        }

        val controller = CaptainOrderController(OutboxSyncCoordinator(store, transport))
        assertFalse(controller.hasBillingSettlementAccess)
        assertFalse(controller.hasRefundAccess)
        assertFalse(controller.hasAdminAccess)
        assertFalse(controller.hasPiiRevealAccess)

        val kitchenStaff = StaffSessionIdentity(RbacAppRoleGuard.STAFF_AUDIENCE, UUID.randomUUID(), tenantId, AndroidStaffRole.KITCHEN_STAFF, setOf(outletA))
        assertEquals(403, controller.signIn(kitchenStaff, outletA).httpStatus)

        val captain = kitchenStaff.copy(role = AndroidStaffRole.CAPTAIN)
        assertTrue(controller.signIn(captain, outletA).allowed)

        val orderId = UUID.randomUUID()
        controller.fireCourseKot(outletA, orderId, "T-05", "sku-ok", "Dal Makhani", 2, 1, hubOfflineNow = true)
        controller.fireCourseKot(outletA, orderId, "T-05", "sku-gone", "Burrata Pizza", 1, 2, hubOfflineNow = true)
        assertEquals("Offline — 2 pending KOTs", controller.bannerState.value.bannerText)

        sku86Set.add("sku-gone")
        isHubOnline = true
        val report = controller.syncOnReconnect()
        assertEquals(1, report.ackedCount)
        assertEquals(1, controller.conflictPrompts.value.size)
        assertEquals("Burrata Pizza", controller.conflictPrompts.value.first().itemTitle)

        controller.resolve86Conflict(controller.conflictPrompts.value.first().idempotencyKey)
        assertEquals(0, controller.conflictPrompts.value.size)
        assertEquals(0, controller.bannerState.value.pendingKotCount)
        assertEquals(listOf(1L), deliveredOrder)

        // Expo tray-ready waiter alert flow
        controller.receiveExpoTrayReadyAlert(orderId.toString(), "T-05", 2, 1700000000000L)
        assertEquals(1, controller.readyTrays.value.size)
        assertEquals("T-05", controller.readyTrays.value.first().tableLabel)
        controller.acknowledgeTrayServed(orderId.toString())
        assertEquals(0, controller.readyTrays.value.size)
    }
}
