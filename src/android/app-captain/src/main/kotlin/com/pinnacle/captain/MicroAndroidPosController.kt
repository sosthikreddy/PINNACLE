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

import com.pinnacle.core.database.CloudOutboxBatchTransport
import com.pinnacle.core.database.CloudOutboxFlushSummary
import com.pinnacle.core.database.KhataTransactionRequest
import com.pinnacle.core.database.LocalKhataAccountEntity
import com.pinnacle.core.database.LocalPosItemEntity
import com.pinnacle.core.database.PosEngineRepository
import com.pinnacle.core.database.StandaloneCheckoutRequest
import com.pinnacle.core.database.StandaloneInvoiceResult
import com.pinnacle.core.database.StandaloneLineInput
import com.pinnacle.core.database.StandalonePettyCashRequest
import com.pinnacle.core.database.StandaloneShiftCloseReport
import com.pinnacle.core.database.StandaloneTenderInput
import com.pinnacle.core.network.UuidV7
import com.pinnacle.core.ui.hardware.DigitalEBillShareFormatter
import com.pinnacle.core.ui.hardware.EscPosPaperWidth
import com.pinnacle.core.ui.hardware.EscPosPrinterProfile
import com.pinnacle.core.ui.hardware.EscPosPrinterService
import com.pinnacle.core.ui.hardware.EscPosReceiptFormatter
import com.pinnacle.core.ui.hardware.PrintableReceiptData
import com.pinnacle.core.ui.hardware.PrinterPrintOutcome
import com.pinnacle.core.ui.hardware.ReceiptPrintLine
import com.pinnacle.core.ui.hardware.UpiQrPayloadBuilder
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlin.math.roundToLong

data class ActiveUpiQrPrompt(
    val idempotencyKey: String,
    val shiftId: String,
    val payableMinor: Long,
    val referenceNumber: String,
    val upiUri: String
)

data class MicroAndroidUiState(
    val outletName: String = "PINNACLE Express Counter",
    val payeeVpa: String = "merchant@okaxis",
    val items: List<LocalPosItemEntity> = emptyList(),
    val cartQtyById: Map<String, Int> = emptyMap(),
    val totalSubtotalMinor: Long = 0L,
    val totalTaxMinor: Long = 0L,
    val totalPayableMinor: Long = 0L,
    val autoPrintEnabled: Boolean = true,
    val printerProfile: EscPosPrinterProfile = EscPosPrinterProfile("00:11:22:33:44:55", "BT-Thermal-58mm", EscPosPaperWidth.PAPER_58MM),
    val activeShiftId: String? = null,
    val lastInvoice: StandaloneInvoiceResult? = null,
    val lastWhatsAppText: String? = null,
    val activeUpiQr: ActiveUpiQrPrompt? = null,
    val khataAccounts: List<LocalKhataAccountEntity> = emptyList(),
    val pendingOutboxCount: Int = 0,
    val statusBanner: String = "Ready — Offline SQLite Standalone Mode",
    val errorBanner: String = ""
)

class MicroAndroidPosController(
    private val repo: PosEngineRepository,
    private val printerService: EscPosPrinterService,
    private val outletName: String = "PINNACLE Express Counter",
    private val payeeVpa: String = "merchant@okaxis",
    private val operatorUserId: String = "owner-mobile-1"
) {
    private val _state = MutableStateFlow(MicroAndroidUiState(outletName = outletName, payeeVpa = payeeVpa))
    val state: StateFlow<MicroAndroidUiState> = _state.asStateFlow()

    suspend fun bootstrapDefaultCatalogIfEmpty(openingFloatMinor: Long = 50_000L) {
        val current = _state.value
        val existingShift = repo.getActiveShift() ?: repo.openShift(openingFloatMinor, operatorUserId)
        val defaults = listOf(
            LocalPosItemEntity("item-chai", "TEA-01", "Masala Chai", "Hot Drinks", 2_000L, 0, "996331", 0xFFD97706L, true, System.currentTimeMillis()),
            LocalPosItemEntity("item-bun", "BUN-01", "Bun Maska", "Bakery", 3_500L, 500, "1905", 0xFF059669L, true, System.currentTimeMillis()),
            LocalPosItemEntity("item-coffee", "COF-01", "Filter Coffee", "Hot Drinks", 3_000L, 500, "996331", 0xFF2563EBL, true, System.currentTimeMillis()),
            LocalPosItemEntity("item-samosa", "SAM-01", "Punjabi Samosa", "Snacks", 2_500L, 500, "2106", 0xFF9333EAL, true, System.currentTimeMillis())
        )
        repo.upsertItems(defaults)
        val accounts = repo.listKhataAccounts()
        val readiness = repo.verifyLocalIntegrityAndExportMigrationBundle()
        _state.value = current.copy(
            items = defaults,
            activeShiftId = existingShift.shiftId,
            khataAccounts = accounts,
            pendingOutboxCount = readiness.pendingOutboxCount
        )
    }

    fun incrementItem(itemId: String) {
        val current = _state.value
        val item = current.items.firstOrNull { it.itemId == itemId && it.isAvailable86 } ?: return
        val nextMap = current.cartQtyById.toMutableMap()
        nextMap[item.itemId] = (nextMap[item.itemId] ?: 0) + 1
        recomputeTotals(nextMap, error = "")
    }

    fun decrementItem(itemId: String) {
        val current = _state.value
        val nextMap = current.cartQtyById.toMutableMap()
        val cur = nextMap[itemId] ?: 0
        if (cur <= 1) nextMap.remove(itemId) else nextMap[itemId] = cur - 1
        recomputeTotals(nextMap, error = "")
    }

    fun clearCart() {
        recomputeTotals(emptyMap(), error = "")
    }

    fun toggleAutoPrint(enabled: Boolean) {
        _state.value = _state.value.copy(autoPrintEnabled = enabled)
    }

    fun setPaperWidth(width: EscPosPaperWidth) {
        val cur = _state.value
        _state.value = cur.copy(printerProfile = cur.printerProfile.copy(paperWidth = width))
    }

    suspend fun runTestPrint(): PrinterPrintOutcome {
        val res = printerService.runTestPrint(_state.value.printerProfile)
        _state.value = _state.value.copy(
            statusBanner = if (res.succeeded) res.message else _state.value.statusBanner,
            errorBanner = if (!res.succeeded) res.message else ""
        )
        return res
    }

    suspend fun settleCashOneTap(): StandaloneInvoiceResult? =
        settleWithTender("CASH", "CASH-MOBILE")

    fun beginUpiQrCollection(): ActiveUpiQrPrompt? {
        val cur = _state.value
        if (cur.totalPayableMinor <= 0L) {
            _state.value = cur.copy(errorBanner = "Tap at least 1 item before generating UPI QR.")
            return null
        }
        val shiftId = cur.activeShiftId ?: return null
        val ref = "M${System.currentTimeMillis() % 1_000_000}"
        val uri = UpiQrPayloadBuilder.buildUri(cur.payeeVpa, cur.outletName, cur.totalPayableMinor, ref)
        val prompt = ActiveUpiQrPrompt(UuidV7.generate().toString(), shiftId, cur.totalPayableMinor, ref, uri)
        _state.value = cur.copy(activeUpiQr = prompt, errorBanner = "")
        return prompt
    }

    fun dismissUpiPrompt() {
        _state.value = _state.value.copy(activeUpiQr = null)
    }

    suspend fun confirmUpiSettlement(utrReference: String, fixedIdempotencyKey: String? = null): StandaloneInvoiceResult? {
        val cleanUtr = utrReference.trim()
        if (cleanUtr.length < 4) {
            _state.value = _state.value.copy(errorBanner = "Enter UTR / payment ref (min 4 chars).")
            return null
        }
        val res = settleWithTender("UPI", cleanUtr, fixedIdempotencyKey)
        if (res != null) {
            _state.value = _state.value.copy(activeUpiQr = null)
        }
        return res
    }

    suspend fun addKhataAccountAndRepayOrDebit(
        holderLabel: String,
        maskedContact: String,
        creditLimitMinor: Long,
        amountMinor: Long,
        entryType: String
    ) {
        val cur = _state.value
        val shiftId = cur.activeShiftId ?: return
        try {
            val acc = cur.khataAccounts.firstOrNull { it.holderLabel.equals(holderLabel.trim(), ignoreCase = true) }
                ?: repo.openOrUpdateKhataAccount(holderLabel, maskedContact, creditLimitMinor)
            val ledger = repo.postKhataEntry(
                KhataTransactionRequest(UuidV7.generate().toString(), acc.khataAccountId, null, shiftId, entryType, amountMinor, "CASH", operatorUserId)
            )
            val accounts = repo.listKhataAccounts()
            val pending = repo.verifyLocalIntegrityAndExportMigrationBundle().pendingOutboxCount
            _state.value = _state.value.copy(
                khataAccounts = accounts,
                pendingOutboxCount = pending,
                statusBanner = "Khata ${ledger.entryType}: ${ledger.receiptNumber} (Bal: INR ${EscPosReceiptFormatter.formatAmountMajor(ledger.balanceAfterMinor)})",
                errorBanner = ""
            )
        } catch (t: Throwable) {
            _state.value = _state.value.copy(errorBanner = t.message ?: "Khata operation failed.")
        }
    }

    suspend fun recordPettyCash(category: String, amountMinor: Long, reason: String) {
        val shiftId = _state.value.activeShiftId ?: return
        try {
            val v = repo.issuePettyCash(
                StandalonePettyCashRequest(UuidV7.generate().toString(), shiftId, category, amountMinor, reason, operatorUserId)
            )
            val pending = repo.verifyLocalIntegrityAndExportMigrationBundle().pendingOutboxCount
            _state.value = _state.value.copy(
                pendingOutboxCount = pending,
                statusBanner = "Petty Cash ${v.voucherNumber} saved (-INR ${EscPosReceiptFormatter.formatAmountMajor(v.amountMinor)})",
                errorBanner = ""
            )
        } catch (t: Throwable) {
            _state.value = _state.value.copy(errorBanner = t.message ?: "Petty cash rejected.")
        }
    }

    suspend fun closeActiveShiftAndReopen(countedCashMinor: Long): StandaloneShiftCloseReport? {
        val shiftId = _state.value.activeShiftId ?: return null
        return try {
            val report = repo.closeShiftBlind(shiftId, countedCashMinor, operatorUserId)
            val nextShift = repo.openShift(countedCashMinor, operatorUserId)
            val pending = repo.verifyLocalIntegrityAndExportMigrationBundle().pendingOutboxCount
            _state.value = _state.value.copy(
                activeShiftId = nextShift.shiftId,
                pendingOutboxCount = pending,
                statusBanner = "Shift Closed • Expected INR ${EscPosReceiptFormatter.formatAmountMajor(report.expectedCashDrawerMinor)}, Var INR ${EscPosReceiptFormatter.formatAmountMajor(report.varianceMinor)}",
                errorBanner = ""
            )
            report
        } catch (t: Throwable) {
            _state.value = _state.value.copy(errorBanner = t.message ?: "Shift close failed.")
            null
        }
    }

    suspend fun syncOutboxToCloud(transport: CloudOutboxBatchTransport): CloudOutboxFlushSummary {
        val res = repo.flushOutboxToCloud(transport)
        _state.value = _state.value.copy(
            pendingOutboxCount = res.remainingPendingCount,
            statusBanner = if (res.remainingPendingCount == 0) {
                "Cloud Sync Complete (${res.ackedCount} synced)"
            } else {
                "Offline — ${res.remainingPendingCount} events queued"
            }
        )
        return res
    }

    suspend fun reprintLastReceipt(): PrinterPrintOutcome? {
        val last = _state.value.lastInvoice ?: return null
        val receipt = toPrintableReceipt(last)
        val escBytes = EscPosReceiptFormatter.encodeReceiptEscPos(receipt, _state.value.printerProfile.paperWidth)
        return printerService.printWithAutoReconnect(_state.value.printerProfile, escBytes)
    }

    private suspend fun settleWithTender(mode: String, gatewayRef: String, fixedIdempotencyKey: String? = null): StandaloneInvoiceResult? {
        val cur = _state.value
        val shiftId = cur.activeShiftId ?: run {
            _state.value = cur.copy(errorBanner = "Open a shift first.")
            return null
        }
        val selectedLines = cur.items.mapNotNull { item ->
            val q = cur.cartQtyById[item.itemId] ?: 0
            if (q > 0) StandaloneLineInput(item.itemId, item.title, q, item.unitPriceMinor, item.taxRateBps) else null
        }
        if (selectedLines.isEmpty()) {
            _state.value = cur.copy(errorBanner = "Cart is empty.")
            return null
        }

        return try {
            val idemKey = fixedIdempotencyKey ?: UuidV7.generate().toString()
            val result = repo.checkoutPayFirst(
                StandaloneCheckoutRequest(
                    idempotencyKey = idemKey,
                    shiftId = shiftId,
                    actorUserId = operatorUserId,
                    lines = selectedLines,
                    tenders = listOf(StandaloneTenderInput(mode, cur.totalPayableMinor, gatewayRef))
                )
            )
            val printable = toPrintableReceipt(result)
            val waText = DigitalEBillShareFormatter.formatWhatsAppReceiptText(printable, result.invoice.invoiceHashSha256)
            var printMsg = ""
            if (cur.autoPrintEnabled) {
                val esc = EscPosReceiptFormatter.encodeReceiptEscPos(printable, cur.printerProfile.paperWidth)
                val out = printerService.printWithAutoReconnect(cur.printerProfile, esc)
                printMsg = if (out.succeeded) " • Printed (${cur.printerProfile.paperWidth.mm}mm)" else " • Print deferred"
            }

            val pending = repo.verifyLocalIntegrityAndExportMigrationBundle().pendingOutboxCount
            _state.value = _state.value.copy(
                cartQtyById = emptyMap(),
                totalSubtotalMinor = 0L,
                totalTaxMinor = 0L,
                totalPayableMinor = 0L,
                lastInvoice = result,
                lastWhatsAppText = waText,
                pendingOutboxCount = pending,
                statusBanner = "Settled ${result.invoice.invoiceNumber} (INR ${EscPosReceiptFormatter.formatAmountMajor(result.invoice.grandTotalMinor)})$printMsg",
                errorBanner = ""
            )
            result
        } catch (t: Throwable) {
            _state.value = cur.copy(errorBanner = t.message ?: "Checkout failed.")
            null
        }
    }

    private fun toPrintableReceipt(res: StandaloneInvoiceResult): PrintableReceiptData {
        val paySummary = res.payments.joinToString("+") { it.tenderMode }
        return PrintableReceiptData(
            outletName = outletName,
            invoiceNumber = res.invoice.invoiceNumber,
            issuedAtLabel = "Standalone",
            lines = res.items.map { ReceiptPrintLine(it.itemTitle, it.quantity, it.lineTotalMinor) },
            subtotalMinor = res.invoice.subtotalMinor,
            taxTotalMinor = res.invoice.taxTotalMinor,
            grandTotalMinor = res.invoice.grandTotalMinor,
            tenderSummary = paySummary
        )
    }

    private fun recomputeTotals(cart: Map<String, Int>, error: String) {
        val cur = _state.value
        var sub = 0L
        var tax = 0L
        for (item in cur.items) {
            val q = cart[item.itemId] ?: 0
            if (q > 0) {
                val lineRaw = q.toLong() * item.unitPriceMinor
                val h = item.taxRateBps / 2
                val r = item.taxRateBps - h
                val lt = (lineRaw * h / 10_000.0).roundToLong() + (lineRaw * r / 10_000.0).roundToLong()
                sub += lineRaw
                tax += lt
            }
        }
        _state.value = cur.copy(
            cartQtyById = cart,
            totalSubtotalMinor = sub,
            totalTaxMinor = tax,
            totalPayableMinor = sub + tax,
            errorBanner = error
        )
    }
}
