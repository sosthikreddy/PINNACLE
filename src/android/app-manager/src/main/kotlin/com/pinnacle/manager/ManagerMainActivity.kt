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
import com.pinnacle.core.ui.MIN_TOUCH_TARGET_DP
import com.pinnacle.core.ui.PinnacleBrandHeader
import com.pinnacle.core.ui.PinnacleColors
import com.pinnacle.core.ui.PinnacleTheme
import com.pinnacle.core.ui.WindowSecurityEnforcer
import java.util.UUID

class ManagerMainActivity : FragmentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        WindowSecurityEnforcer.enforceFlagSecure(this)

        setContent {
            val controller = remember { ManagerOperationsController() }
            val delegations by controller.delegations.collectAsState()
            var statusBanner by remember { mutableStateOf("Supervisor Desk Ready (Assigned Outlet mTLS)") }

            PinnacleTheme {
                Column(
                    modifier = Modifier
                        .fillMaxSize()
                        .background(PinnacleColors.ObsidianSlate)
                        .padding(16.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    PinnacleBrandHeader(
                        appTitle = "PINNACLE FLOOR MANAGER",
                        subtitle = "FLAG_SECURE | 60s Override Tokens | 30s Attendance QR & Biller Delegation"
                    )

                    Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        Button(
                            onClick = {
                                statusBanner = try {
                                    val tok = controller.issue60sOverrideToken("pos.void.post_kot")
                                    "Issued 60s Override Token: ${tok.tokenId.take(10)}..."
                                } catch (ex: SecurityException) {
                                    "Sign in as assigned Manager first (${ex.message})"
                                }
                            },
                            modifier = Modifier.heightIn(min = MIN_TOUCH_TARGET_DP.dp)
                        ) {
                            Text("60s Override Token")
                        }
                        Button(
                            onClick = {
                                val grant = controller.grantBillerAttendanceDelegation(UUID.randomUUID(), UUID.randomUUID())
                                statusBanner = "Delegated Attendance QR to Biller (${grant.grantId.take(8)})"
                            },
                            modifier = Modifier.heightIn(min = MIN_TOUCH_TARGET_DP.dp)
                        ) {
                            Text("Delegate Biller QR")
                        }
                    }

                    Surface(
                        color = PinnacleColors.MidnightNavy,
                        shape = RoundedCornerShape(10.dp),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Text(
                            text = statusBanner,
                            color = PinnacleColors.WarmGold,
                            fontWeight = FontWeight.Bold,
                            modifier = Modifier.padding(12.dp)
                        )
                    }

                    delegations.forEach { d ->
                        Text(
                            text = "Delegation ${d.grantId.take(8)} | Revoked=${d.isRevoked}",
                            color = PinnacleColors.CrispIvory
                        )
                    }
                }
            }
        }
    }
}
