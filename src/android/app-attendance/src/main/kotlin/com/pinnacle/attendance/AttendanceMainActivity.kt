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

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.pinnacle.core.network.AndroidStaffRole
import com.pinnacle.core.network.RbacAppRoleGuard
import com.pinnacle.core.network.StaffSessionIdentity
import com.pinnacle.core.ui.MIN_TOUCH_TARGET_DP
import com.pinnacle.core.ui.PinnacleBrandHeader
import com.pinnacle.core.ui.PinnacleColors
import com.pinnacle.core.ui.PinnacleTheme
import kotlinx.coroutines.launch
import java.util.UUID

class AttendanceMainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContent {
            val outletId = remember { UUID.randomUUID() }
            val userId = remember { UUID.randomUUID() }
            val deviceId = remember { UUID.randomUUID() }

            val controller = remember {
                val gateway = object : AttendanceHubGateway {
                    override suspend fun submitQrPunch(
                        employeeUserId: UUID,
                        deviceBinding: StrongBoxDeviceBindingState,
                        punchType: AttendancePunchType,
                        scannedQrPayload: String,
                        idempotencyKey: UUID
                    ): AttendanceHubPunchReceipt = AttendanceHubPunchReceipt(
                        accepted = false,
                        code = "AWAITING_LAN_HUB_PAIRING",
                        authoritativeHubTimestampUtc = null,
                        message = "Requires paired Local Hub mTLS session to stamp authoritative UTC time."
                    )
                }
                EmployeeAttendanceController(
                    identity = StaffSessionIdentity(
                        audience = RbacAppRoleGuard.STAFF_AUDIENCE,
                        userId = userId,
                        tenantId = UUID.randomUUID(),
                        role = AndroidStaffRole.EMPLOYEE,
                        assignedOutletIds = setOf(outletId)
                    ),
                    targetOutletId = outletId,
                    deviceBinding = StrongBoxDeviceBindingState(
                        boundEmployeeUserId = userId,
                        deviceId = deviceId,
                        isStrongBoxBacked = true,
                        publicKeyFingerprint = "SBX-P256-BOUND"
                    ),
                    hubGateway = gateway
                )
            }

            val banner by controller.statusBanner.collectAsState()
            val roster by controller.rosterSlots.collectAsState()
            val scope = rememberCoroutineScope()

            PinnacleTheme {
                Column(
                    modifier = Modifier
                        .fillMaxSize()
                        .background(PinnacleColors.ObsidianSlate)
                        .padding(16.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    PinnacleBrandHeader(
                        appTitle = "PINNACLE ATTENDANCE",
                        subtitle = "CameraX 30s QR Punch | StrongBox Single-Device Bound | Zero POS/Sales/PII"
                    )

                    Surface(
                        color = PinnacleColors.MidnightNavy,
                        shape = RoundedCornerShape(10.dp),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Text(
                            text = banner,
                            color = PinnacleColors.CrispIvory,
                            fontWeight = FontWeight.Medium,
                            modifier = Modifier.padding(12.dp)
                        )
                    }

                    Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                        Button(
                            onClick = {
                                scope.launch {
                                    controller.scanQrAndSubmitPunch(
                                        AttendancePunchType.CLOCK_IN,
                                        "PINNACLE-ATT|v1|$outletId|${UUID.randomUUID()}|100|1700000000|DEMO"
                                    )
                                }
                            },
                            modifier = Modifier.heightIn(min = MIN_TOUCH_TARGET_DP.dp)
                        ) {
                            Text("CameraX Scan Clock-In")
                        }
                        Button(
                            onClick = {
                                scope.launch {
                                    controller.scanQrAndSubmitPunch(
                                        AttendancePunchType.CLOCK_OUT,
                                        "PINNACLE-ATT|v1|$outletId|${UUID.randomUUID()}|100|1700000000|DEMO"
                                    )
                                }
                            },
                            modifier = Modifier.heightIn(min = MIN_TOUCH_TARGET_DP.dp)
                        ) {
                            Text("CameraX Scan Clock-Out")
                        }
                    }

                    Text("Assigned Shift Roster (Hub Authoritative)", color = PinnacleColors.WarmGold, fontWeight = FontWeight.Bold)
                    LazyColumn(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        items(roster, key = { it.rosterId }) { slot ->
                            Surface(
                                color = PinnacleColors.MidnightNavy,
                                shape = RoundedCornerShape(8.dp),
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                Column(modifier = Modifier.padding(12.dp)) {
                                    Text(slot.shiftLabel, color = PinnacleColors.CrispIvory, fontWeight = FontWeight.Bold)
                                    Text(slot.timeWindow, color = PinnacleColors.OnTimeGreen)
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}
