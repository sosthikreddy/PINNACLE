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

import com.pinnacle.core.network.AndroidStaffRole
import com.pinnacle.core.network.RbacAppRoleGuard
import com.pinnacle.core.network.StaffSessionIdentity
import com.pinnacle.core.ui.SlaShape
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.UUID

class KdsAppVerificationTest {
    private val tenantId = UUID.randomUUID()
    private val outletA = UUID.randomUUID()

    @Test
    fun kds_enforces_kitchen_role_zero_pricing_pii_and_accessible_sla_all_day_prep() {
        val board = KdsBoardController()
        assertFalse(board.hasPricingOrCustomerPii)

        val cashier = StaffSessionIdentity(RbacAppRoleGuard.STAFF_AUDIENCE, UUID.randomUUID(), tenantId, AndroidStaffRole.CASHIER, setOf(outletA))
        assertEquals(403, board.signIn(cashier, outletA).httpStatus)

        val chef = cashier.copy(role = AndroidStaffRole.KITCHEN_STAFF)
        assertTrue(board.signIn(chef, outletA).allowed)

        // Reflection confirms KdsTicketUiCard exposes zero pricing or customer PII fields
        val forbidden = listOf("price", "total", "tax", "amount", "customer", "phone", "email")
        for (f in KdsTicketUiCard::class.java.declaredFields) {
            val n = f.name.lowercase()
            for (bad in forbidden) {
                assertFalse("KdsTicketUiCard leaked forbidden field '${f.name}'", n.contains(bad))
            }
        }

        val t1 = KdsTicketUiCard("k1", "ORD-1", "T-1", "HOT_GRILL", listOf(KdsLineItem("Tikka", 2, listOf("Spicy"))), 200, 600, false)
        val t2 = KdsTicketUiCard("k2", "ORD-2", "T-2", "HOT_GRILL", listOf(KdsLineItem("Tikka", 3, emptyList())), 500, 600, true)
        val t3 = KdsTicketUiCard("k3", "ORD-3", "T-3", "HOT_GRILL", listOf(KdsLineItem("Naan", 4, emptyList())), 650, 600, false)
        board.loadStationTickets(listOf(t1, t2, t3))

        assertEquals(SlaShape.CIRCLE, t1.slaBadge().shape)
        assertEquals(SlaShape.TRIANGLE, t2.slaBadge().shape)
        assertEquals(SlaShape.DIAMOND, t3.slaBadge().shape)

        val allDay = board.computeAllDayPrepCounts("HOT_GRILL")
        assertEquals(5, allDay["Tikka"])
        assertEquals(4, allDay["Naan"])

        board.bumpTicket("k2")
        assertEquals(2, board.computeAllDayPrepCounts("HOT_GRILL")["Tikka"])
        assertTrue(board.recallLastBumped())
        assertEquals(5, board.computeAllDayPrepCounts("HOT_GRILL")["Tikka"])

        // Station overload & Expo course pacing release
        assertTrue(board.isStationOverloaded("HOT_GRILL", maxPendingKots = 2))
        assertFalse(board.isStationOverloaded("HOT_GRILL", maxPendingKots = 5))
        board.markTrayReadyForWaiter("k1")
        assertEquals("READY_FOR_PICKUP", board.tickets.value.first { it.kotId == "k1" }.expoPacingStatus)
    }
}
