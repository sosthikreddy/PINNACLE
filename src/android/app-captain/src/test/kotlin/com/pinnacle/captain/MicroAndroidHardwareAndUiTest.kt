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
import com.pinnacle.core.database.InMemoryStandalonePosStore
import com.pinnacle.core.database.LocalOutboxEventEntity
import com.pinnacle.core.database.PosDeploymentMode
import com.pinnacle.core.database.PosEngineFactory
import com.pinnacle.core.ui.hardware.EscPosByteTransport
import com.pinnacle.core.ui.hardware.EscPosPaperWidth
import com.pinnacle.core.ui.hardware.EscPosPrinterProfile
import com.pinnacle.core.ui.hardware.EscPosPrinterService
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class MicroAndroidHardwareAndUiTest {
    @Test
    fun micro_android_one_tap_flow_bt_escpos_58_80mm_upi_qr_whatsapp_and_offline_sync() = runTest {
        val store = InMemoryStandalonePosStore()
        val repo = PosEngineFactory.create(
            deploymentMode = PosDeploymentMode.STANDALONE_MOBILE,
            store = store,
            tenantId = "ten-micro",
            outletId = "out-micro",
            deviceId = "pixel-micro"
        )
        val printedSlips = mutableListOf<Pair<EscPosPaperWidth, ByteArray>>()
        val printerSvc = EscPosPrinterService(object : EscPosByteTransport {
            override suspend fun sendBytes(profile: EscPosPrinterProfile, payload: ByteArray): Result<Unit> {
                printedSlips.add(profile.paperWidth to payload)
                return Result.success(Unit)
            }
        })

        val controller = MicroAndroidPosController(repo, printerSvc, "Chaiwala Express", "chai@okaxis", "owner-1")
        controller.bootstrapDefaultCatalogIfEmpty(openingFloatMinor = 50_000L)
        assertEquals(4, controller.state.value.items.size)

        // 1. 1-Tap tile additions & long-press decrement + 58mm CASH settle
        controller.incrementItem("item-chai")
        controller.incrementItem("item-chai")
        controller.incrementItem("item-bun")
        controller.decrementItem("item-chai") // 1 Chai (2_000) + 1 Bun (3_500 + 88 CGST + 88 SGST = 3_676) = 5_676
        assertEquals(5_676L, controller.state.value.totalPayableMinor)

        val inv1 = controller.settleCashOneTap()
        assertNotNull(inv1)
        assertEquals("INV-M01-000001", inv1!!.invoice.invoiceNumber)
        assertEquals(1, printedSlips.size)
        assertEquals(EscPosPaperWidth.PAPER_58MM, printedSlips[0].first)
        assertTrue(controller.state.value.lastWhatsAppText!!.contains("INV-M01-000001"))

        // 2. Switch paper width to 80mm, generate On-Screen UPI QR, confirm manual UTR!
        controller.setPaperWidth(EscPosPaperWidth.PAPER_80MM)
        controller.incrementItem("item-coffee")
        controller.incrementItem("item-coffee") // 2 * 3_000 = 6_000 + 300 GST = 6_300
        val qrPrompt = controller.beginUpiQrCollection()
        assertNotNull(qrPrompt)
        assertTrue(qrPrompt!!.upiUri.contains("am=63.00"))
        assertTrue(qrPrompt.upiUri.contains("pa=chai%40okaxis"))

        val inv2 = controller.confirmUpiSettlement("UTR55667788", qrPrompt.idempotencyKey)
        assertNotNull(inv2)
        assertEquals("INV-M01-000002", inv2!!.invoice.invoiceNumber)
        assertNull(controller.state.value.activeUpiQr)
        assertEquals(2, printedSlips.size)
        assertEquals(EscPosPaperWidth.PAPER_80MM, printedSlips[1].first)

        // 3. Offline Khata & Petty Cash + Shift Close -> Outbox flush to Cloud when online
        controller.addKhataAccountAndRepayOrDebit("Shopkeeper", "+9199xxxx1234", 50_000L, 2_000L, "DEBIT")
        controller.recordPettyCash("ICE", 500L, "Daily ice")
        val shiftReport = controller.closeActiveShiftAndReopen(55_176L) // 50_000 + 5_676 CASH - 500 PettyCash = 55_176!
        assertNotNull(shiftReport)
        assertEquals(0L, shiftReport!!.varianceMinor)

        val uploaded = mutableListOf<String>()
        val flush = controller.syncOutboxToCloud(object : CloudOutboxBatchTransport {
            override suspend fun pushOutboxEvent(event: LocalOutboxEventEntity): Boolean {
                uploaded.add(event.eventType)
                return true
            }
        })
        assertEquals(0, flush.remainingPendingCount)
        assertTrue(uploaded.contains("INVOICE_ISSUED"))
        assertTrue(uploaded.contains("KHATA_DEBIT"))
        assertTrue(uploaded.contains("PETTY_CASH_VOUCHER"))
        assertTrue(uploaded.contains("SHIFT_CLOSED"))
    }
}
