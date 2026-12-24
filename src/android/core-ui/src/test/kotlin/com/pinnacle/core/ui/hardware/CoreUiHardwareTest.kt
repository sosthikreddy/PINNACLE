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

package com.pinnacle.core.ui.hardware

import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class CoreUiHardwareTest {
    @Test
    fun escpos_formatter_enforces_exact_58mm_and_80mm_column_widths_and_auto_reconnects() = runTest {
        val receipt = PrintableReceiptData(
            outletName = "Chai & Bun Express Counter",
            invoiceNumber = "INV-M01-000001",
            issuedAtLabel = "17-Dec 01:40",
            lines = listOf(
                ReceiptPrintLine("Special Irani Masala Cutting Chai Deluxe", 2, 4_000),
                ReceiptPrintLine("Cream Bun Maska", 1, 3_500)
            ),
            subtotalMinor = 7_143,
            taxTotalMinor = 357,
            grandTotalMinor = 7_500,
            tenderSummary = "UPI"
        )

        val lines58 = EscPosReceiptFormatter.formatReceiptTextLines(receipt, EscPosPaperWidth.PAPER_58MM)
        assertTrue(lines58.all { it.length <= 32 })
        val lines80 = EscPosReceiptFormatter.formatReceiptTextLines(receipt, EscPosPaperWidth.PAPER_80MM)
        assertTrue(lines80.all { it.length <= 48 })

        var attempt = 0
        val simulatedTransport = object : EscPosByteTransport {
            override suspend fun sendBytes(profile: EscPosPrinterProfile, payload: ByteArray): Result<Unit> {
                attempt++
                return if (attempt == 1) Result.failure(IllegalStateException("BT_SOCKET_DROPPED")) else Result.success(Unit)
            }
        }

        val service = EscPosPrinterService(simulatedTransport, maxReconnectAttempts = 3)
        val profile = EscPosPrinterProfile("00:11:22:33:44:55", "RPP02N-58mm", EscPosPaperWidth.PAPER_58MM)
        val outcome = service.runTestPrint(profile)
        assertTrue(outcome.succeeded)
        assertEquals(2, outcome.attempts)
        assertTrue(outcome.bytesWritten > 60)
    }

    @Test
    fun upi_qr_builder_matrix_encoder_and_whatsapp_ebill_work_deterministically() {
        val uri = UpiQrPayloadBuilder.buildUri(
            payeeVpa = "chaiwala@okaxis",
            payeeName = "Chai Wala",
            amountMinor = 4_205, // 42.05 exact minor -> major
            invoiceNumber = "INV-M01-000001"
        )
        assertTrue(uri.startsWith("upi://pay?pa=chaiwala%40okaxis"))
        assertTrue(uri.contains("&am=42.05"))
        assertTrue(uri.contains("&tn=INV-M01-000001"))

        val qr = QrMatrixEncoder.encode(uri)
        assertTrue(qr.dimension >= 25)
        // Top-left finder corner (0,0) and inner 3x3 center (3,3) are always black
        assertTrue(qr.get(0, 0))
        assertTrue(qr.get(3, 3))
        assertFalse(qr.get(1, 1))

        val ebillText = DigitalEBillShareFormatter.formatWhatsAppReceiptText(
            PrintableReceiptData(
                "Chai Wala", "INV-M01-000001", "17-Dec",
                listOf(ReceiptPrintLine("Cutting Chai", 2, 4_205)), 4_005, 200, 4_205, "UPI"
            ),
            "abcdef1234567890"
        )
        assertTrue(ebillText.contains("INV-M01-000001"))
        assertTrue(ebillText.contains("INR 42.05"))
        assertTrue(ebillText.contains("abcdef123456"))
    }
}
