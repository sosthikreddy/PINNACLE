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

package com.pinnacle.core.network

import com.pinnacle.contracts.grpc.v1.FireOrderKotRequest
import com.pinnacle.contracts.grpc.v1.OrderChannelProto
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.net.URI
import java.util.UUID
import java.util.concurrent.atomic.AtomicLong

class CoreNetworkSecurityTest {
    private val tenantId = UUID.fromString("11111111-1111-4111-8111-111111111111")
    private val outletA = UUID.fromString("22222222-2222-4222-8222-222222222222")
    private val outletB = UUID.fromString("33333333-3333-4333-8333-333333333333")

    @Test
    fun protobuf_contracts_and_uuidv7_compile_and_generate_valid_keys() {
        val key = UuidV7.generate().toString()
        assertTrue(UuidV7.isUuidV7(key))

        val req = FireOrderKotRequest.newBuilder()
            .setIdempotencyKey(key)
            .setOutletId(outletA.toString())
            .setOrderId(UuidV7.generate().toString())
            .setCourseNumber(1)
            .build()
        assertEquals(key, req.idempotencyKey)
        assertEquals(OrderChannelProto.ORDER_CHANNEL_DINE_IN.number, 1)
    }

    @Test
    fun mtls_factory_blocks_cleartext_http_and_mode_a_public_egress() {
        var httpBlocked = false
        try {
            MtlsHubChannelFactory.validateHubUri(URI("http://192.168.1.50:5051"), SyncBoundaryMode.MODE_A_LOCAL_ONLY)
        } catch (_: SecurityException) {
            httpBlocked = true
        }
        assertTrue("HTTP cleartext must throw SecurityException", httpBlocked)

        var cloudBlocked = false
        try {
            MtlsHubChannelFactory.validateHubUri(URI("https://telemetry.pinnacle-pos.example:443"), SyncBoundaryMode.MODE_A_LOCAL_ONLY)
        } catch (_: SecurityException) {
            cloudBlocked = true
        }
        assertTrue("Mode A must block public cloud egress", cloudBlocked)

        // Valid LAN mTLS URI succeeds
        MtlsHubChannelFactory.validateHubUri(URI("https://192.168.1.50:5051"), SyncBoundaryMode.MODE_A_LOCAL_ONLY)
        MtlsHubChannelFactory.validateHubUri(URI("https://pinnacle-hub.local:5051"), SyncBoundaryMode.MODE_A_LOCAL_ONLY)
    }

    @Test
    fun role_guard_and_single_use_60s_override_token_enforce_isolation() {
        val nowMs = AtomicLong(1_700_000_000_000L)
        val manager = StaffSessionIdentity(
            audience = RbacAppRoleGuard.STAFF_AUDIENCE,
            userId = UUID.randomUUID(),
            tenantId = tenantId,
            role = AndroidStaffRole.MANAGER,
            assignedOutletIds = setOf(outletA)
        )
        val customer = manager.copy(audience = RbacAppRoleGuard.CUSTOMER_AUDIENCE, role = AndroidStaffRole.OWNER)

        // Customer blocked from staff apps
        assertEquals(403, RbacAppRoleGuard.authorizeAppEntry(AndroidAppProfile.CAPTAIN_FLOOR, customer, outletA).httpStatus)
        // Cross-outlet blocked
        assertEquals(403, RbacAppRoleGuard.authorizeAppEntry(AndroidAppProfile.MANAGER_SUPERVISOR, manager, outletB).httpStatus)
        // Manager blocked from ungranted Owner RPC
        assertEquals(403, RbacAppRoleGuard.authorizeOwnerRpc(manager, RbacAppRoleGuard.PERM_DEVICE_REVOKE).httpStatus)

        // Single-use 60s override token works once, then replays/expires 403/409
        val tokenMgr = SingleUseOverrideTokenManager { nowMs.get() }
        val token = tokenMgr.issueOverrideToken(manager, outletA, "pos.void.post_kot", 60L)
        assertTrue(tokenMgr.consumeOverrideToken(token.tokenId, outletA, "pos.void.post_kot").allowed)
        val replay = tokenMgr.consumeOverrideToken(token.tokenId, outletA, "pos.void.post_kot")
        assertFalse(replay.allowed)
        assertEquals(409, replay.httpStatus)

        val token2 = tokenMgr.issueOverrideToken(manager, outletA, "pos.discount.high", 60L)
        nowMs.addAndGet(61_000L)
        val expired = tokenMgr.consumeOverrideToken(token2.tokenId, outletA, "pos.discount.high")
        assertEquals(403, expired.httpStatus)
    }
}
