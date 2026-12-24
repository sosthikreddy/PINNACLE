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

import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.pinnacle.core.database.CloudOutboxBatchTransport
import com.pinnacle.core.database.LocalOutboxEventEntity
import com.pinnacle.core.ui.MIN_TOUCH_TARGET_DP
import com.pinnacle.core.ui.PinnacleColors
import com.pinnacle.core.ui.hardware.DigitalEBillShareFormatter
import com.pinnacle.core.ui.hardware.EscPosPaperWidth
import com.pinnacle.core.ui.hardware.EscPosReceiptFormatter
import com.pinnacle.core.ui.hardware.QrCodeCanvas
import kotlinx.coroutines.launch

@OptIn(ExperimentalFoundationApi::class)
@Composable
fun MicroAndroidPosScreen(
    controller: MicroAndroidPosController,
    onSwitchToLanMode: () -> Unit,
    darkTheme: Boolean,
    onToggleTheme: () -> Unit
) {
    val state by controller.state.collectAsState()
    val scope = rememberCoroutineScope()
    val context = LocalContext.current
    var utrInput by remember { mutableStateOf("") }
    var showShiftTools by remember { mutableStateOf(false) }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .padding(12.dp),
        verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        // Header + Outbox / Mode strip
        Surface(
            color = MaterialTheme.colorScheme.surface,
            shape = RoundedCornerShape(14.dp),
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(modifier = Modifier.padding(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Column {
                        Text(state.outletName, fontWeight = FontWeight.Bold, fontSize = 17.sp)
                        Text(
                            "MICRO_ANDROID Offline SQLite • Outbox Pending: ${state.pendingOutboxCount}",
                            fontSize = 11.5.sp,
                            color = PinnacleColors.MutedSlate
                        )
                    }
                    Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        OutlinedButton(onClick = onToggleTheme) {
                            Text(if (darkTheme) "Light" else "Dark", fontSize = 11.sp)
                        }
                        OutlinedButton(onClick = onSwitchToLanMode) {
                            Text("LAN Captain", fontSize = 11.sp)
                        }
                    }
                }

                // Hardware controls bar (Bluetooth 58mm/80mm + Test Print + Outbox Sync)
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        Switch(checked = state.autoPrintEnabled, onCheckedChange = { controller.toggleAutoPrint(it) })
                        Text("Print ${state.printerProfile.paperWidth.mm}mm", fontSize = 12.sp)
                        OutlinedButton(onClick = {
                            val next = if (state.printerProfile.paperWidth == EscPosPaperWidth.PAPER_58MM) {
                                EscPosPaperWidth.PAPER_80MM
                            } else {
                                EscPosPaperWidth.PAPER_58MM
                            }
                            controller.setPaperWidth(next)
                        }) {
                            Text("${state.printerProfile.paperWidth.mm}mm", fontSize = 11.sp)
                        }
                    }
                    Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        OutlinedButton(onClick = { scope.launch { controller.runTestPrint() } }) {
                            Text("Test Print", fontSize = 11.sp)
                        }
                        OutlinedButton(onClick = { showShiftTools = !showShiftTools }) {
                            Text("Khata/Shift", fontSize = 11.sp)
                        }
                        OutlinedButton(onClick = {
                            scope.launch {
                                controller.syncOutboxToCloud(object : CloudOutboxBatchTransport {
                                    override suspend fun pushOutboxEvent(event: LocalOutboxEventEntity): Boolean = true
                                })
                            }
                        }) {
                            Text("Sync", fontSize = 11.sp)
                        }
                    }
                }
            }
        }

        if (state.errorBanner.isNotBlank()) {
            Surface(color = PinnacleColors.BreachRed.copy(alpha = 0.2f), shape = RoundedCornerShape(10.dp), modifier = Modifier.fillMaxWidth()) {
                Text(state.errorBanner, color = PinnacleColors.BreachRed, modifier = Modifier.padding(10.dp), fontWeight = FontWeight.SemiBold)
            }
        } else if (state.statusBanner.isNotBlank()) {
            Surface(color = PinnacleColors.OnTimeGreen.copy(alpha = 0.16f), shape = RoundedCornerShape(10.dp), modifier = Modifier.fillMaxWidth()) {
                Text(state.statusBanner, color = PinnacleColors.OnTimeGreen, modifier = Modifier.padding(10.dp), fontSize = 12.5.sp)
            }
        }

        // EXPRESS_ONE_TAP Grid (Tap = +1, Long press = -1)
        LazyVerticalGrid(
            columns = GridCells.Adaptive(minSize = 148.dp),
            modifier = Modifier.weight(1f),
            verticalArrangement = Arrangement.spacedBy(10.dp),
            horizontalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            items(state.items, key = { it.itemId }) { item ->
                val qty = state.cartQtyById[item.itemId] ?: 0
                Surface(
                    color = Color(item.tileColorHex).copy(alpha = if (qty > 0) 0.34f else 0.18f),
                    shape = RoundedCornerShape(16.dp),
                    modifier = Modifier
                        .fillMaxWidth()
                        .heightIn(min = 108.dp)
                        .combinedClickable(
                            onClick = { controller.incrementItem(item.itemId) },
                            onLongClick = { controller.decrementItem(item.itemId) }
                        )
                ) {
                    Column(
                        modifier = Modifier
                            .fillMaxSize()
                            .padding(12.dp),
                        verticalArrangement = Arrangement.SpaceBetween
                    ) {
                        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                            Text(item.title, fontWeight = FontWeight.Bold, fontSize = 15.sp, modifier = Modifier.weight(1f))
                            if (qty > 0) {
                                Surface(color = MaterialTheme.colorScheme.primary, shape = RoundedCornerShape(8.dp)) {
                                    Text(
                                        "x$qty",
                                        color = MaterialTheme.colorScheme.onPrimary,
                                        fontWeight = FontWeight.ExtraBold,
                                        fontSize = 12.sp,
                                        modifier = Modifier.padding(horizontal = 8.dp, vertical = 3.dp)
                                    )
                                }
                            }
                        }
                        Text(
                            "INR ${EscPosReceiptFormatter.formatAmountMajor(item.unitPriceMinor)} • Tap + / Hold -",
                            fontSize = 12.sp,
                            fontWeight = FontWeight.SemiBold,
                            color = MaterialTheme.colorScheme.primary
                        )
                    }
                }
            }
        }

        // Last Invoice WhatsApp Share + Reprint strip
        state.lastInvoice?.let { inv ->
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                Text("${inv.invoice.invoiceNumber}", fontWeight = FontWeight.Bold, fontSize = 13.sp, modifier = Modifier.weight(1f))
                OutlinedButton(onClick = {
                    state.lastWhatsAppText?.let { txt -> DigitalEBillShareFormatter.launchShareIntent(context, txt, true) }
                }) {
                    Text("WhatsApp E-Bill")
                }
                OutlinedButton(onClick = { scope.launch { controller.reprintLastReceipt() } }) {
                    Text("Reprint")
                }
            }
        }

        // Sticky 1-Tap CASH & UPI Settle Footer
        Surface(
            color = MaterialTheme.colorScheme.surface,
            shape = RoundedCornerShape(16.dp),
            modifier = Modifier.fillMaxWidth()
        ) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(12.dp),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Column {
                    Text("Tax INR ${EscPosReceiptFormatter.formatAmountMajor(state.totalTaxMinor)}", fontSize = 11.5.sp, color = PinnacleColors.MutedSlate)
                    Text("INR ${EscPosReceiptFormatter.formatAmountMajor(state.totalPayableMinor)}", fontSize = 21.sp, fontWeight = FontWeight.ExtraBold)
                }
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedButton(
                        onClick = { controller.clearCart() },
                        enabled = state.totalPayableMinor > 0L,
                        modifier = Modifier.heightIn(min = MIN_TOUCH_TARGET_DP.dp)
                    ) {
                        Text("Clear")
                    }
                    Button(
                        onClick = { scope.launch { controller.settleCashOneTap() } },
                        enabled = state.totalPayableMinor > 0L,
                        colors = ButtonDefaults.buttonColors(containerColor = PinnacleColors.OnTimeGreen),
                        modifier = Modifier.heightIn(min = MIN_TOUCH_TARGET_DP.dp)
                    ) {
                        Text("1-Tap CASH", color = Color.White, fontWeight = FontWeight.Bold)
                    }
                    Button(
                        onClick = { controller.beginUpiQrCollection() },
                        enabled = state.totalPayableMinor > 0L,
                        modifier = Modifier.heightIn(min = MIN_TOUCH_TARGET_DP.dp)
                    ) {
                        Text("UPI QR", fontWeight = FontWeight.Bold)
                    }
                }
            }
        }
    }

    // Full-Screen On-Screen UPI QR Dialog
    state.activeUpiQr?.let { qrPrompt ->
        AlertDialog(
            onDismissRequest = { controller.dismissUpiPrompt() },
            title = { Text("Scan UPI QR • INR ${EscPosReceiptFormatter.formatAmountMajor(qrPrompt.payableMinor)}") },
            text = {
                Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Box(modifier = Modifier.size(210.dp)) {
                        QrCodeCanvas(payload = qrPrompt.upiUri, modifier = Modifier.fillMaxSize())
                    }
                    Text(qrPrompt.upiUri, fontSize = 11.sp, color = PinnacleColors.MutedSlate)
                    OutlinedTextField(
                        value = utrInput,
                        onValueChange = { utrInput = it },
                        label = { Text("Manual UTR / Ref (4+ chars)") },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth()
                    )
                }
            },
            confirmButton = {
                Button(onClick = {
                    val utr = if (utrInput.isBlank()) "WH-${qrPrompt.referenceNumber}" else utrInput
                    utrInput = ""
                    scope.launch { controller.confirmUpiSettlement(utr, qrPrompt.idempotencyKey) }
                }) {
                    Text(if (utrInput.isBlank()) "Webhook Paid" else "Confirm UTR")
                }
            },
            dismissButton = {
                OutlinedButton(onClick = { controller.dismissUpiPrompt() }) { Text("Cancel") }
            }
        )
    }

    // Quick Khata / Petty Cash / Blind Shift Close sheet dialog
    if (showShiftTools) {
        AlertDialog(
            onDismissRequest = { showShiftTools = false },
            title = { Text("Standalone Store Backoffice") },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("Khata Accounts (${state.khataAccounts.size}):")
                    Button(onClick = {
                        scope.launch { controller.addKhataAccountAndRepayOrDebit("Regular Stall Buyer", "+9198xxxx0001", 20_000L, 1_500L, "DEBIT") }
                    }, modifier = Modifier.fillMaxWidth()) {
                        Text("Post Demo Credit Debit (INR 15)")
                    }
                    Button(onClick = {
                        scope.launch { controller.recordPettyCash("ICE", 500L, "Counter ice bag") }
                    }, modifier = Modifier.fillMaxWidth()) {
                        Text("Record Petty Cash (INR 5.00 Ice)")
                    }
                    Button(onClick = {
                        scope.launch {
                            controller.closeActiveShiftAndReopen(50_000L)
                            showShiftTools = false
                        }
                    }, modifier = Modifier.fillMaxWidth()) {
                        Text("Blind Shift Close (INR 500 Count)")
                    }
                }
            },
            confirmButton = {
                Spacer(modifier = Modifier.height(1.dp))
                OutlinedButton(onClick = { showShiftTools = false }) { Text("Close") }
            }
        )
    }
}
