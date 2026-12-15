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

package com.pinnacle.attendance

import com.pinnacle.core.network.AndroidAppProfile
import com.pinnacle.core.network.AndroidStaffRole
import com.pinnacle.core.network.RbacAppRoleGuard
import com.pinnacle.core.network.StaffSessionIdentity
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.UUID

class AttendanceAppVerificationTest {
    @Test
    fun `employee attendance app isolates roles, rejects customer tokens and blocks proxy device`() = runTest {
        val outletId = UUID.randomUUID()
        val empId = UUID.randomUUID()
        val otherEmpId = UUID.randomUUID()
        val tenantId = UUID.randomUUID()

        val employeeIdentity = StaffSessionIdentity(
            audience = RbacAppRoleGuard.STAFF_AUDIENCE,
            userId = empId,
            tenantId = tenantId,
            role = AndroidStaffRole.EMPLOYEE,
            assignedOutletIds = setOf(outletId)
        )
        assertTrue(RbacAppRoleGuard.authorizeAppEntry(AndroidAppProfile.EMPLOYEE_ATTENDANCE, employeeIdentity, outletId).allowed)
        assertEquals(403, RbacAppRoleGuard.authorizeAppEntry(AndroidAppProfile.OWNER_EXECUTIVE, employeeIdentity, outletId).httpStatus)
        assertEquals(403, RbacAppRoleGuard.authorizeAppEntry(AndroidAppProfile.CAPTAIN_FLOOR, employeeIdentity, outletId).httpStatus)

        val customerToken = employeeIdentity.copy(audience = RbacAppRoleGuard.CUSTOMER_AUDIENCE)
        assertEquals(403, RbacAppRoleGuard.authorizeAppEntry(AndroidAppProfile.EMPLOYEE_ATTENDANCE, customerToken, outletId).httpStatus)

        val proxyDeviceBinding = StrongBoxDeviceBindingState(
            boundEmployeeUserId = otherEmpId,
            deviceId = UUID.randomUUID(),
            isStrongBoxBacked = true,
            publicKeyFingerprint = "OTHER-EMP-KEY"
        )
        val gateway = object : AttendanceHubGateway {
            override suspend fun submitQrPunch(
                employeeUserId: UUID,
                deviceBinding: StrongBoxDeviceBindingState,
                punchType: AttendancePunchType,
                scannedQrPayload: String,
                idempotencyKey: UUID
            ): AttendanceHubPunchReceipt = AttendanceHubPunchReceipt(true, "OK", "2026-01-01T10:00:00Z", "Accepted")
        }

        val controller = EmployeeAttendanceController(employeeIdentity, outletId, proxyDeviceBinding, gateway)
        assertFalse(controller.hasPosBillingSalesOrCustomerPiiAccess)

        val proxyResult = controller.scanQrAndSubmitPunch(
            AttendancePunchType.CLOCK_IN,
            "PINNACLE-ATT|v1|$outletId|${UUID.randomUUID()}|1|1700000000|SIG"
        )
        assertFalse(proxyResult.accepted)
        assertEquals("DEVICE_OWNER_MISMATCH", proxyResult.code)
    }
}
