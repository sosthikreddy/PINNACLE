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

import android.os.Bundle
import androidx.activity.compose.setContent
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.fragment.app.FragmentActivity
import com.pinnacle.core.network.SyncBoundaryMode
import com.pinnacle.core.ui.BiometricStepUpHelper
import com.pinnacle.core.ui.MIN_TOUCH_TARGET_DP
import com.pinnacle.core.ui.PinnacleBrandHeader
import com.pinnacle.core.ui.PinnacleColors
import com.pinnacle.core.ui.PinnacleTheme
import com.pinnacle.core.ui.WindowSecurityEnforcer

class OwnerMainActivity : FragmentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        WindowSecurityEnforcer.enforceFlagSecure(this)

        setContent {
            val controller = remember {
                OwnerManagementController().apply {
                    seedDevices(
                        listOf(
                            PairedDeviceInfo("dev-pos-1", "Front Counter POS #1", "Cashier"),
                            PairedDeviceInfo("dev-cap-2", "Captain Handset #2", "Captain")
                        )
                    )
                    pushServiceRecoveryAlert(
                        FeedbackRecoveryAlert("fb-101", 2, "ORD-402", "2-star prep delay on Table T-07")
                    )
                }
            }
            val syncMode by controller.syncMode.collectAsState()
                    val devices by controller.devices.collectAsState()
                    val alerts by controller.alerts.collectAsState()
                    val bulkMenu by controller.bulkMenu.collectAsState()
                    var biometricStatus by remember { mutableStateOf("Biometric Step-Up: Locked") }
                    var menuStatus by remember { mutableStateOf("Bulk Menu: ${bulkMenu.size} item(s) loaded") }

            PinnacleTheme {
                Column(
                    modifier = Modifier
                        .fillMaxSize()
                        .background(PinnacleColors.ObsidianSlate)
                        .padding(16.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    PinnacleBrandHeader(
                        appTitle = "PINNACLE OWNER EXECUTIVE",
                        subtitle = "FLAG_SECURE Active | BiometricPrompt | Mode: ${syncMode.name} | mTLS LAN"
                    )

                    Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        Button(
                            onClick = {
                                if (BiometricStepUpHelper.canAuthenticate(this@OwnerMainActivity)) {
                                    BiometricStepUpHelper.promptStepUp(
                                        activity = this@OwnerMainActivity,
                                        title = "PINNACLE Owner Step-Up",
                                        subtitle = "Authorize device CRL revocation & sync consent changes",
                                        onVerified = {
                                            controller.markBiometricStepUpVerified(true)
                                            biometricStatus = "Biometric Step-Up: Verified"
                                        },
                                        onRejected = { err -> biometricStatus = "Rejected: $err" }
                                    )
                                } else {
                                    biometricStatus = "Configure device biometrics in OS settings"
                                }
                            },
                            modifier = Modifier.heightIn(min = MIN_TOUCH_TARGET_DP.dp)
                        ) {
                            Text("Verify Biometrics")
                        }
                        Button(
                            onClick = { controller.updateSyncBoundaryMode(SyncBoundaryMode.MODE_A_LOCAL_ONLY) },
                            modifier = Modifier.heightIn(min = MIN_TOUCH_TARGET_DP.dp)
                        ) {
                            Text("Enforce Mode A LAN")
                        }
                    }

                    Text(text = biometricStatus, color = PinnacleColors.ChampagneGold)
                    Text(
                        text = "$menuStatus | Live Menu Count: ${bulkMenu.size} (Use Web Menu Studio for Excel CSV)",
                        color = PinnacleColors.CrispIvory
                    )

                    alerts.forEach { alert ->
                        Surface(
                            color = PinnacleColors.BreachRed.copy(alpha = 0.16f),
                            shape = RoundedCornerShape(10.dp),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Text(
                                text = "Recovery Alert (${alert.ratingOutOf5}/5) ${alert.orderNumber}: ${alert.summaryWithoutPii}",
                                color = PinnacleColors.CrispIvory,
                                fontWeight = FontWeight.Medium,
                                modifier = Modifier.padding(12.dp)
                            )
                        }
                    }

                    devices.forEach { dev ->
                        Surface(
                            color = PinnacleColors.MidnightNavy,
                            shape = RoundedCornerShape(10.dp),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Row(
                                modifier = Modifier.padding(12.dp),
                                horizontalArrangement = Arrangement.SpaceBetween
                            ) {
                                Text(
                                    text = "${dev.label} (${dev.roleLabel}) ${if (dev.isRevoked) "[REVOKED]" else "[ACTIVE]"}",
                                    color = PinnacleColors.CrispIvory
                                )
                            }
                        }
                    }
                }
            }
        }
    }
}
