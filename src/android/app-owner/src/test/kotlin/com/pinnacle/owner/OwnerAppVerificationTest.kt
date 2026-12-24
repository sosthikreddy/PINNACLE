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

package com.pinnacle.owner

import com.pinnacle.core.network.AndroidStaffRole
import com.pinnacle.core.network.RbacAppRoleGuard
import com.pinnacle.core.network.StaffSessionIdentity
import com.pinnacle.core.network.SyncBoundaryMode
import com.pinnacle.core.ui.WindowSecurityEnforcer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.net.URI
import java.util.UUID

class OwnerAppVerificationTest {
    private val tenantId = UUID.randomUUID()
    private val outletA = UUID.randomUUID()

    @Test
    fun owner_app_enforces_mode_a_lan_only_biometric_stepup_flag_secure_and_zero_pii() {
        val controller = OwnerManagementController()
        assertTrue(controller.requiresFlagSecure)
        assertTrue(WindowSecurityEnforcer.hasFlagSecure(0x00002000)) // WindowManager.LayoutParams.FLAG_SECURE == 0x2000

        val manager = StaffSessionIdentity(RbacAppRoleGuard.STAFF_AUDIENCE, UUID.randomUUID(), tenantId, AndroidStaffRole.MANAGER, setOf(outletA))
        assertEquals(403, controller.signIn(manager, outletA).httpStatus)

        val owner = manager.copy(role = AndroidStaffRole.OWNER)
        assertTrue(controller.signIn(owner, outletA).allowed)

        // Mode A works with LAN Hub and blocks public cloud endpoints (zero internet operation)
        assertTrue(controller.connectLanMtls(URI("https://192.168.1.10:5051")))
        var cloudBlocked = false
        try {
            controller.connectLanMtls(URI("https://api.pinnacle-cloud.example:443"))
        } catch (_: SecurityException) {
            cloudBlocked = true
        }
        assertTrue(cloudBlocked)

        // Remote device revocation requires Biometric step-up before executing
        controller.seedDevices(listOf(PairedDeviceInfo("dev-1", "Captain 1", "Captain")))
        assertEquals(403, controller.revokeDevice("dev-1").httpStatus)
        controller.markBiometricStepUpVerified(true)
        assertEquals(200, controller.revokeDevice("dev-1").httpStatus)
        assertTrue(controller.devices.value.first().isRevoked)

        // Food photo upload validates magic bytes (rejects SVG script payloads)
        assertTrue(controller.validatePhotoUploadBytes(byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47)))
        assertFalse(controller.validatePhotoUploadBytes("<svg".toByteArray()))

        // Feedback alert refuses unmasked customer PII
        var piiBlocked = false
        try {
            controller.pushServiceRecoveryAlert(
                FeedbackRecoveryAlert("fb-bad", 1, "ORD-9", "customer_phone:+919999999999 complained")
            )
        } catch (_: SecurityException) {
            piiBlocked = true
        }
        assertTrue(piiBlocked)
        assertEquals(SyncBoundaryMode.MODE_A_LOCAL_ONLY, controller.syncMode.value)

        // Bulk Menu Upload, Download, Edit, Remove
        val csv = "sku,name,price_minor,dietary_tag,category\nPAN-01,Paneer Tikka,34500,VEG,Starters\nBIR-02,Veg Biryani,38000,VEG,Mains"
        assertEquals(200, controller.bulkUploadMenuCsv(csv).httpStatus)
        assertEquals(2, controller.bulkMenu.value.size)
        assertTrue(controller.bulkDownloadMenuCsv().contains("PAN-01,Paneer Tikka,34500"))
        assertEquals(200, controller.bulkEditMenuItems(setOf("PAN-01"), pricePercentDelta = 10.0, setCategory = "Grill").httpStatus)
        assertEquals(37950L, controller.bulkMenu.value.first { it.sku == "PAN-01" }.priceMinor)
        assertEquals(200, controller.bulkRemoveMenuSkus(setOf("BIR-02")).httpStatus)
        assertEquals(1, controller.bulkMenu.value.size)

        // Owner Mobile Pulse & One-Tap Remote Approvals
        controller.updateLivePulseSummary(OwnerPulseSummary(250_000L, 0L, 1, 2))
        assertEquals(250_000L, controller.pulseSummary.value?.todayGrossSalesMinor)
        controller.enqueuePendingRemoteApproval(PendingRemoteApproval("apr-01", "POST_KOT_VOID", "Cashier", 45_000L, "Dropped dessert"))
        assertEquals(403, controller.resolveRemoteOverrideOneTap("apr-01", true, stepUpVerified = false).httpStatus)
        assertEquals(200, controller.resolveRemoteOverrideOneTap("apr-01", true, stepUpVerified = true).httpStatus)
        assertEquals("APPROVED", controller.remoteApprovals.value.first().status)
    }
}
