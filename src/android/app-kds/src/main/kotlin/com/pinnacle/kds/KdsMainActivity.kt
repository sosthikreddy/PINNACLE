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
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.pinnacle.core.ui.MIN_TOUCH_TARGET_DP
import com.pinnacle.core.ui.PinnacleBrandHeader
import com.pinnacle.core.ui.PinnacleColors
import com.pinnacle.core.ui.PinnacleSlaBadge
import com.pinnacle.core.ui.PinnacleTheme

class KdsMainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContent {
            val controller = remember {
                KdsBoardController().apply {
                    loadStationTickets(
                        listOf(
                            KdsTicketUiCard(
                                kotId = "kot-1",
                                orderNumber = "ORD-108",
                                tableLabel = "T-04",
                                stationId = "HOT_GRILL",
                                lines = listOf(KdsLineItem("Smoked Paneer Tikka", 2, listOf("Extra Char"))),
                                elapsedSeconds = 540,
                                slaTargetSeconds = 600,
                                isRush = true
                            )
                        )
                    )
                }
            }
            val tickets by controller.tickets.collectAsState()

            PinnacleTheme {
                Column(
                    modifier = Modifier
                        .fillMaxSize()
                        .background(PinnacleColors.ObsidianSlate)
                        .padding(16.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    PinnacleBrandHeader(
                        appTitle = "PINNACLE KITCHEN DISPLAY (KDS)",
                        subtitle = "Dark-Mode Station Board | All-Day Prep | Color + Shape + Text SLA | Zero Pricing/PII"
                    )

                    Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        Button(
                            onClick = { controller.recallLastBumped() },
                            modifier = Modifier.heightIn(min = MIN_TOUCH_TARGET_DP.dp)
                        ) {
                            Text("Recall Last Bump")
                        }
                        Button(
                            onClick = { controller.toggle86Item("Smoked Paneer Tikka") },
                            modifier = Modifier.heightIn(min = MIN_TOUCH_TARGET_DP.dp)
                        ) {
                            Text("Toggle 86")
                        }
                    }

                    tickets.filterNot { it.isBumped }.forEach { card ->
                        Surface(
                            color = PinnacleColors.MidnightNavy,
                            shape = RoundedCornerShape(12.dp),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Column(
                                modifier = Modifier.padding(14.dp),
                                verticalArrangement = Arrangement.spacedBy(8.dp)
                            ) {
                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    horizontalArrangement = Arrangement.SpaceBetween
                                ) {
                                    Text(
                                        text = "${card.orderNumber} (${card.tableLabel})",
                                        color = PinnacleColors.WarmGold,
                                        fontWeight = FontWeight.Bold
                                    )
                                    PinnacleSlaBadge(status = card.slaBadge())
                                }
                                card.lines.forEach { line ->
                                    Text(
                                        text = "${line.quantity}x ${line.kitchenItemName} [${line.modifiers.joinToString()}]",
                                        color = PinnacleColors.CrispIvory
                                    )
                                }
                                Button(
                                    onClick = { controller.bumpTicket(card.kotId) },
                                    modifier = Modifier.heightIn(min = MIN_TOUCH_TARGET_DP.dp)
                                ) {
                                    Text("Bump Ticket")
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}
