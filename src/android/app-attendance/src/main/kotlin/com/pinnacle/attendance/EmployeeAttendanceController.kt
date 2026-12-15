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
import com.pinnacle.core.network.RbacAppRoleGuard
import com.pinnacle.core.network.RoleCheckResult
import com.pinnacle.core.network.StaffSessionIdentity
import com.pinnacle.core.network.UuidV7
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.util.UUID

enum class AttendancePunchType {
    CLOCK_IN,
    BREAK_START,
    BREAK_END,
    CLOCK_OUT
}

data class ShiftRosterSlot(
    val rosterId: UUID,
    val shiftLabel: String,
    val timeWindow: String,
    val crossesMidnight: Boolean,
    val isSplitShift: Boolean,
    val splitBreakMinutes: Int
)

data class StrongBoxDeviceBindingState(
    val boundEmployeeUserId: UUID,
    val deviceId: UUID,
    val isStrongBoxBacked: Boolean,
    val publicKeyFingerprint: String
)

data class AttendanceHubPunchReceipt(
    val accepted: Boolean,
    val code: String,
    val authoritativeHubTimestampUtc: String?,
    val message: String
)

interface AttendanceHubGateway {
    suspend fun submitQrPunch(
        employeeUserId: UUID,
        deviceBinding: StrongBoxDeviceBindingState,
        punchType: AttendancePunchType,
        scannedQrPayload: String,
        idempotencyKey: UUID
    ): AttendanceHubPunchReceipt
}

/**
 * Controller for com.pinnacle.attendance — Staff Shift Roster & Anti-Proxy QR Punch.
 * Explicitly isolates staff from POS billing, invoices, sales dashboards, and customer PII.
 */
class EmployeeAttendanceController(
    private val identity: StaffSessionIdentity,
    private val targetOutletId: UUID,
    private val deviceBinding: StrongBoxDeviceBindingState,
    private val hubGateway: AttendanceHubGateway
) {
    val hasPosBillingSalesOrCustomerPiiAccess: Boolean = false

    private val _statusBanner = MutableStateFlow("Ready to scan 30s rotating terminal QR")
    val statusBanner: StateFlow<String> = _statusBanner.asStateFlow()

    private val _rosterSlots = MutableStateFlow(
        listOf(
            ShiftRosterSlot(
                rosterId = UuidV7.generate(),
                shiftLabel = "Split Morning / Evening",
                timeWindow = "10:00–14:30 & 18:00–22:30 (210m split break)",
                crossesMidnight = false,
                isSplitShift = true,
                splitBreakMinutes = 210
            ),
            ShiftRosterSlot(
                rosterId = UuidV7.generate(),
                shiftLabel = "Overnight Kitchen Prep",
                timeWindow = "22:00–06:00 (+1 day rollover)",
                crossesMidnight = true,
                isSplitShift = false,
                splitBreakMinutes = 0
            )
        )
    )
    val rosterSlots: StateFlow<List<ShiftRosterSlot>> = _rosterSlots.asStateFlow()

    private val _lastReceipt = MutableStateFlow<AttendanceHubPunchReceipt?>(null)
    val lastReceipt: StateFlow<AttendanceHubPunchReceipt?> = _lastReceipt.asStateFlow()

    fun checkEntryAccess(): RoleCheckResult =
        RbacAppRoleGuard.authorizeAppEntry(AndroidAppProfile.EMPLOYEE_ATTENDANCE, identity, targetOutletId)

    suspend fun scanQrAndSubmitPunch(
        punchType: AttendancePunchType,
        scannedQrPayload: String
    ): AttendanceHubPunchReceipt {
        val roleCheck = checkEntryAccess()
        if (!roleCheck.allowed) {
            val denied = AttendanceHubPunchReceipt(false, roleCheck.code, null, roleCheck.reason)
            _lastReceipt.value = denied
            _statusBanner.value = denied.message
            return denied
        }

        if (deviceBinding.boundEmployeeUserId != identity.userId) {
            val proxyBlocked = AttendanceHubPunchReceipt(
                accepted = false,
                code = "DEVICE_OWNER_MISMATCH",
                authoritativeHubTimestampUtc = null,
                message = "Proxy punch blocked: StrongBox key belongs to another employee."
            )
            _lastReceipt.value = proxyBlocked
            _statusBanner.value = proxyBlocked.message
            return proxyBlocked
        }

        val parts = scannedQrPayload.split('|')
        if (parts.size != 7 || parts[0] != "PINNACLE-ATT" || parts[1] != "v1") {
            val malformed = AttendanceHubPunchReceipt(false, "INVALID_QR_PAYLOAD", null, "Unrecognized PINNACLE attendance QR.")
            _lastReceipt.value = malformed
            _statusBanner.value = malformed.message
            return malformed
        }

        val receipt = hubGateway.submitQrPunch(
            employeeUserId = identity.userId,
            deviceBinding = deviceBinding,
            punchType = punchType,
            scannedQrPayload = scannedQrPayload,
            idempotencyKey = UuidV7.generate()
        )
        _lastReceipt.value = receipt
        _statusBanner.value = receipt.message
        return receipt
    }
}
