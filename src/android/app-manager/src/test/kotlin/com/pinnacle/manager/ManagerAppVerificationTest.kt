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

package com.pinnacle.manager

import com.pinnacle.core.network.AndroidStaffRole
import com.pinnacle.core.network.RbacAppRoleGuard
import com.pinnacle.core.network.SingleUseOverrideTokenManager
import com.pinnacle.core.network.StaffSessionIdentity
import com.pinnacle.core.ui.WindowSecurityEnforcer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.UUID
import java.util.concurrent.atomic.AtomicLong

class ManagerAppVerificationTest {
    private val tenantId = UUID.randomUUID()
    private val outletA = UUID.randomUUID()
    private val outletB = UUID.randomUUID()

    @Test
    fun manager_app_blocks_unassigned_outlets_owner_rpcs_and_enforces_60s_single_use_override_and_qr() {
        val nowMs = AtomicLong(1_700_000_000_000L)
        val tokenMgr = SingleUseOverrideTokenManager { nowMs.get() }
        val controller = ManagerOperationsController(tokenMgr) { nowMs.get() }

        assertTrue(controller.requiresFlagSecure)
        assertTrue(WindowSecurityEnforcer.hasFlagSecure(0x00002000))

        val managerOnlyOutletA = StaffSessionIdentity(
            RbacAppRoleGuard.STAFF_AUDIENCE, UUID.randomUUID(), tenantId, AndroidStaffRole.MANAGER, setOf(outletA)
        )

        // Unassigned outlet -> 403
        assertEquals(403, controller.signIn(managerOnlyOutletA, outletB).httpStatus)
        // Assigned outlet -> 200
        assertTrue(controller.signIn(managerOnlyOutletA, outletA).allowed)
        // Owner-only RPC -> 403
        assertEquals(403, controller.attemptOwnerOnlyDeviceRevoke().httpStatus)

        // 60s Single-Use Override Token: valid once, replay blocked (409), expiry > 60s blocked (403)
        val t1 = controller.issue60sOverrideToken("pos.void.post_kot")
        assertTrue(controller.redeemOverrideTokenForPos(t1.tokenId, outletA, "pos.void.post_kot").allowed)
        assertEquals(409, controller.redeemOverrideTokenForPos(t1.tokenId, outletA, "pos.void.post_kot").httpStatus)

        val t2 = controller.issue60sOverrideToken("pos.discount.high")
        nowMs.addAndGet(61_000L)
        assertEquals(403, controller.redeemOverrideTokenForPos(t2.tokenId, outletA, "pos.discount.high").httpStatus)

        // Rotating 30s Attendance QR HMAC + Biller Delegation revoke
        val secret = "pinnacle-outlet-attendance-hmac-32b".toByteArray()
        val qr = controller.generateRotatingAttendanceQr(secret)
        assertTrue(controller.verifyAttendanceQrConstantTime(qr, secret))
        nowMs.addAndGet(90_000L)
        assertFalse(controller.verifyAttendanceQrConstantTime(qr, secret))

        val grant = controller.grantBillerAttendanceDelegation(UUID.randomUUID(), UUID.randomUUID(), 60L)
        assertFalse(grant.isRevoked)
        controller.revokeBillerDelegation(grant.grantId)
        assertTrue(controller.delegations.value.first().isRevoked)
    }
}
