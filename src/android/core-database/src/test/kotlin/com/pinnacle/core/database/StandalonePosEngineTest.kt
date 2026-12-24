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

package com.pinnacle.core.database

import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.UUID

class StandalonePosEngineTest {
    @Test
    fun repository_factory_switches_cleanly_between_lan_hub_and_standalone_mobile() = runTest {
        val store = InMemoryStandalonePosStore()
        val coordinator = OutboxSyncCoordinator(
            InMemoryEncryptedOutboxStore(),
            object : HubOutboxTransport {
                override suspend fun submitMutation(mutation: OfflineOutboxEntity) = HubDispatchOutcome.Acked("OK")
            }
        )
        val tid = UUID.randomUUID().toString()
        val oid = UUID.randomUUID().toString()
        val did = UUID.randomUUID().toString()

        val standaloneRepo = PosEngineFactory.create(PosDeploymentMode.STANDALONE_MOBILE, store, coordinator, tid, oid, did)
        assertEquals(PosDeploymentMode.STANDALONE_MOBILE, standaloneRepo.deploymentMode)

        val lanRepo = PosEngineFactory.create(PosDeploymentMode.STORE_HUB_LAN, store, coordinator, tid, oid, did)
        assertEquals(PosDeploymentMode.STORE_HUB_LAN, lanRepo.deploymentMode)
    }

    @Test
    fun standalone_engine_enforces_monotonic_hashes_idempotency_khata_petty_cash_shift_math_and_outbox_migration() = runTest {
        val store = InMemoryStandalonePosStore()
        val repo = LocalSqlitePosEngineRepository(store, "ten-1", "out-1", "dev-moto-01")

        val shift = repo.openShift(openingFloatMinor = 100_000, operatorUserId = "cashier-1")

        // 1. Idempotent Pay-First checkout (2 Masala Tea @ 20_00 + 5% tax = 42_00 split CASH 30_00 + UPI 12_00)
        val idem1 = "k-inv-1"
        val res1 = repo.checkoutPayFirst(
            StandaloneCheckoutRequest(
                idempotencyKey = idem1,
                shiftId = shift.shiftId,
                actorUserId = "cashier-1",
                lines = listOf(StandaloneLineInput("i-tea", "Cutting Chai", 2, 2_000, taxRateBps = 500)),
                tenders = listOf(
                    StandaloneTenderInput("CASH", 3_000),
                    StandaloneTenderInput("UPI", 1_200, "UPI-TXN-1")
                )
            )
        )
        assertFalse(res1.replayedFromIdempotency)
        assertEquals("INV-M01-000001", res1.invoice.invoiceNumber)
        assertEquals(4_200L, res1.invoice.grandTotalMinor)

        // Exact replay returns cached invoice with zero duplicate sequences
        val replay1 = repo.checkoutPayFirst(
            StandaloneCheckoutRequest(
                idempotencyKey = idem1,
                shiftId = shift.shiftId,
                actorUserId = "cashier-1",
                lines = listOf(StandaloneLineInput("i-tea", "Cutting Chai", 2, 2_000, taxRateBps = 500)),
                tenders = listOf(
                    StandaloneTenderInput("CASH", 3_000),
                    StandaloneTenderInput("UPI", 1_200, "UPI-TXN-1")
                )
            )
        )
        assertTrue(replay1.replayedFromIdempotency)
        assertEquals(1, repo.listInvoices().size)

        // 2. Second sequential invoice + Tender mismatch rollback test
        var mismatchThrew = false
        try {
            repo.checkoutPayFirst(
                StandaloneCheckoutRequest(
                    idempotencyKey = "k-bad-tender",
                    shiftId = shift.shiftId,
                    actorUserId = "cashier-1",
                    lines = listOf(StandaloneLineInput("i-bun", "Bun Maska", 1, 5_000, taxRateBps = 500)),
                    tenders = listOf(StandaloneTenderInput("CASH", 5_000)) // Expected 5_250!
                )
            )
        } catch (_: IllegalStateException) {
            mismatchThrew = true
        }
        assertTrue(mismatchThrew)
        assertEquals(1, repo.listInvoices().size)

        val res2 = repo.checkoutPayFirst(
            StandaloneCheckoutRequest(
                idempotencyKey = "k-inv-2",
                shiftId = shift.shiftId,
                actorUserId = "cashier-1",
                lines = listOf(StandaloneLineInput("i-bun", "Bun Maska", 1, 5_000, taxRateBps = 500)),
                tenders = listOf(StandaloneTenderInput("CASH", 5_250))
            )
        )
        assertEquals("INV-M01-000002", res2.invoice.invoiceNumber)

        // 3. Audited Credit Note Refund (-1_000 CASH on INV-M01-000002) & over-refund guard
        val cn1 = repo.issueCreditNoteRefund(
            StandaloneCreditNoteRequest("k-cn-1", res2.invoice.invoiceId, shift.shiftId, 1_000, "CASH", "Damaged item", "cashier-1")
        )
        assertEquals("CN-000001", cn1.creditNoteNumber)

        var overRefundBlocked = false
        try {
            repo.issueCreditNoteRefund(
                StandaloneCreditNoteRequest("k-cn-over", res2.invoice.invoiceId, shift.shiftId, 5_000, "CASH", "Exceeds balance", "cashier-1")
            )
        } catch (_: IllegalStateException) {
            overRefundBlocked = true
        }
        assertTrue(overRefundBlocked)

        // 4. Double-entry Khata debit + Cash repayment (+1_500 CASH collected in shift!) + Petty cash (-500)
        val acc = repo.openOrUpdateKhataAccount("Ravi Hardware", "+9198xxxx1122", creditLimitMinor = 10_000)
        repo.postKhataEntry(KhataTransactionRequest("k-kh-1", acc.khataAccountId, null, shift.shiftId, "DEBIT", 3_000, "KHATA", "cashier-1"))
        val repay = repo.postKhataEntry(KhataTransactionRequest("k-kh-2", acc.khataAccountId, null, shift.shiftId, "REPAYMENT", 1_500, "CASH", "cashier-1"))
        assertEquals("KH-000002", repay.receiptNumber)
        assertEquals(1_500L, repo.listKhataAccounts().single().currentBalanceMinor)

        val pcv = repo.issuePettyCash(StandalonePettyCashRequest("k-pcv-1", shift.shiftId, "ICE", 500, "Tea stall ice bag", "cashier-1"))
        assertEquals("PCV-000001", pcv.voucherNumber)

        // 5. Blind Shift Close exact cash reconciliation:
        // Opening (100_000) + CashSales (3_000 + 5_250 = 8_250) + KhataCash (1_500) - CashRefund (1_000) - PettyCash (500) = 108_250
        // TodaySalesRevenue = (4_200 + 5_250) - 1_000 CN = 8_450 (excludes KhataCash!)
        val close = repo.closeShiftBlind(shift.shiftId, countedCashMinor = 108_250, operatorUserId = "cashier-1")
        assertEquals(8_250L, close.cashSalesMinor)
        assertEquals(1_500L, close.khataCashCollectionsMinor)
        assertEquals(1_000L, close.cashRefundsMinor)
        assertEquals(500L, close.pettyCashPayoutsMinor)
        assertEquals(8_450L, close.todaySalesRevenueMinor)
        assertEquals(108_250L, close.expectedCashDrawerMinor)
        assertEquals(0L, close.varianceMinor)

        // 6. Verify hash-chain continuity, migration readiness & Cloud Outbox FIFO sync with intermittent drop
        val report = repo.verifyLocalIntegrityAndExportMigrationBundle()
        assertTrue(report.hashChainValid)
        assertTrue(report.sequenceGapFree)
        assertEquals(2, report.invoiceCount)
        assertTrue(report.pendingOutboxCount >= 6)

        val syncedSequenceNos = mutableListOf<Long>()
        var failAfter = 3
        val pass1 = repo.flushOutboxToCloud(object : CloudOutboxBatchTransport {
            override suspend fun pushOutboxEvent(event: LocalOutboxEventEntity): Boolean {
                if (failAfter-- <= 0) return false
                syncedSequenceNos.add(event.sequenceNo)
                return true
            }
        })
        assertEquals(3, pass1.ackedCount)
        assertTrue(pass1.remainingPendingCount > 0)

        val pass2 = repo.flushOutboxToCloud(object : CloudOutboxBatchTransport {
            override suspend fun pushOutboxEvent(event: LocalOutboxEventEntity): Boolean {
                syncedSequenceNos.add(event.sequenceNo)
                return true
            }
        })
        assertEquals(0, pass2.remainingPendingCount)
        assertEquals((1L..syncedSequenceNos.size.toLong()).toList(), syncedSequenceNos)
    }
}
