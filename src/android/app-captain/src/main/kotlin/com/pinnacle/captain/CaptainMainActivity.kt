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
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.pinnacle.core.database.HubDispatchOutcome
import com.pinnacle.core.database.HubOutboxTransport
import com.pinnacle.core.database.InMemoryEncryptedOutboxStore
import com.pinnacle.core.database.OfflineOutboxEntity
import com.pinnacle.core.database.OutboxSyncCoordinator
import com.pinnacle.core.database.PinnacleOfflineDatabase
import com.pinnacle.core.database.PosDeploymentMode
import com.pinnacle.core.database.PosEngineFactory
import com.pinnacle.core.database.RoomStandalonePosStore
import com.pinnacle.core.ui.MIN_TOUCH_TARGET_DP
import com.pinnacle.core.ui.PinnacleBrandHeader
import com.pinnacle.core.ui.PinnacleColors
import com.pinnacle.core.ui.PinnacleTheme
import com.pinnacle.core.ui.hardware.AndroidBluetoothEscPosTransport
import com.pinnacle.core.ui.hardware.EscPosPrinterService
import androidx.compose.material3.OutlinedButton
import kotlinx.coroutines.launch
import java.util.UUID

class CaptainMainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val initialMode = if (intent?.getStringExtra("deployment_mode") == PosDeploymentMode.STANDALONE_MOBILE.name) {
            PosDeploymentMode.STANDALONE_MOBILE
        } else {
            PosDeploymentMode.STANDALONE_MOBILE
        }

        setContent {
            var deploymentMode by remember { mutableStateOf(initialMode) }
            var darkTheme by remember { mutableStateOf(true) }

            val controller = remember {
                val transport = object : HubOutboxTransport {
                    override suspend fun submitMutation(mutation: OfflineOutboxEntity): HubDispatchOutcome =
                        HubDispatchOutcome.TransientNetworkError("AWAITING_LAN_HUB_PAIRING")
                }
                CaptainOrderController(OutboxSyncCoordinator(InMemoryEncryptedOutboxStore(), transport))
            }

            val standaloneController = remember {
                val db = PinnacleOfflineDatabase.openEncrypted(applicationContext)
                val store = RoomStandalonePosStore(db, db.standalonePosDao())
                val repo = PosEngineFactory.create(
                    deploymentMode = PosDeploymentMode.STANDALONE_MOBILE,
                    store = store,
                    tenantId = "default-tenant",
                    outletId = "default-outlet",
                    deviceId = "android-standalone-1"
                )
                val printer = EscPosPrinterService(AndroidBluetoothEscPosTransport(applicationContext))
                MicroAndroidPosController(repo, printer)
            }

            LaunchedEffect(deploymentMode) {
                if (deploymentMode == PosDeploymentMode.STANDALONE_MOBILE) {
                    standaloneController.bootstrapDefaultCatalogIfEmpty()
                }
            }

            val banner by controller.bannerState.collectAsState()
            val conflicts by controller.conflictPrompts.collectAsState()
            val scope = rememberCoroutineScope()

            PinnacleTheme(darkTheme = darkTheme) {
                if (deploymentMode == PosDeploymentMode.STANDALONE_MOBILE) {
                    MicroAndroidPosScreen(
                        controller = standaloneController,
                        onSwitchToLanMode = { deploymentMode = PosDeploymentMode.STORE_HUB_LAN },
                        darkTheme = darkTheme,
                        onToggleTheme = { darkTheme = !darkTheme }
                    )
                } else {
                Column(
                    modifier = Modifier
                        .fillMaxSize()
                        .background(PinnacleColors.ObsidianSlate)
                        .padding(16.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    PinnacleBrandHeader(
                        appTitle = "PINNACLE CAPTAIN",
                        subtitle = "SQLCipher FIFO Outbox | Floor Tables & Course KOTs | Zero Billing/PII"
                    )

                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        OutlinedButton(onClick = { deploymentMode = PosDeploymentMode.STANDALONE_MOBILE }) {
                            Text("Switch to MICRO_ANDROID 1-Tap")
                        }
                    }

                    Surface(
                        color = if (banner.isOffline) PinnacleColors.WarningAmber.copy(alpha = 0.2f) else PinnacleColors.OnTimeGreen.copy(alpha = 0.2f),
                        shape = RoundedCornerShape(10.dp),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Text(
                            text = banner.bannerText,
                            color = if (banner.isOffline) PinnacleColors.WarningAmber else PinnacleColors.OnTimeGreen,
                            fontWeight = FontWeight.Bold,
                            modifier = Modifier.padding(12.dp)
                        )
                    }

                    Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        Button(
                            onClick = {
                                scope.launch {
                                    controller.fireCourseKot(
                                        outletId = UUID.randomUUID(),
                                        orderId = UUID.randomUUID(),
                                        tableLabel = "T-04",
                                        itemId = "item-paneer-tikka",
                                        itemTitle = "Smoked Paneer Tikka",
                                        quantity = 1,
                                        courseNumber = 1,
                                        hubOfflineNow = true
                                    )
                                }
                            },
                            modifier = Modifier.heightIn(min = MIN_TOUCH_TARGET_DP.dp)
                        ) {
                            Text("Fire Course KOT")
                        }

                        Button(
                            onClick = { scope.launch { controller.syncOnReconnect() } },
                            modifier = Modifier.heightIn(min = MIN_TOUCH_TARGET_DP.dp)
                        ) {
                            Text("Flush Outbox FIFO")
                        }
                    }

                    conflicts.firstOrNull()?.let { activeConflict ->
                        AlertDialog(
                            onDismissRequest = {},
                            title = { Text("86'd Item Conflict — ${activeConflict.tableLabel}") },
                            text = { Text(activeConflict.message) },
                            confirmButton = {
                                Button(
                                    onClick = { scope.launch { controller.resolve86Conflict(activeConflict.idempotencyKey) } },
                                    modifier = Modifier.heightIn(min = MIN_TOUCH_TARGET_DP.dp)
                                ) {
                                    Text("Remove & Acknowledge")
                                }
                            }
                        )
                    }
                }
                }
            }
        }
    }
}
