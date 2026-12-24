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

import com.pinnacle.core.network.AndroidAppProfile
import com.pinnacle.core.network.OverrideApprovalToken
import com.pinnacle.core.network.RbacAppRoleGuard
import com.pinnacle.core.network.RoleCheckResult
import com.pinnacle.core.network.SingleUseOverrideTokenManager
import com.pinnacle.core.network.StaffSessionIdentity
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.nio.charset.StandardCharsets
import java.security.MessageDigest
import java.util.UUID
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

data class BillerDelegationState(
    val grantId: String,
    val cashierUserId: UUID,
    val terminalId: UUID,
    val expiresAtEpochMs: Long,
    val isRevoked: Boolean = false
)

data class RotatingAttendanceQrPayload(
    val outletId: UUID,
    val bucket30s: Long,
    val hmacSha256Hex: String
)

class ManagerOperationsController(
    private val overrideManager: SingleUseOverrideTokenManager = SingleUseOverrideTokenManager(),
    private val timeProviderMs: () -> Long = { System.currentTimeMillis() }
) {
    val requiresFlagSecure: Boolean = true
    private var activeIdentity: StaffSessionIdentity? = null
    private var activeOutletId: UUID? = null

    private val _delegations = MutableStateFlow<List<BillerDelegationState>>(emptyList())
    val delegations: StateFlow<List<BillerDelegationState>> = _delegations.asStateFlow()

    fun signIn(identity: StaffSessionIdentity, targetOutletId: UUID): RoleCheckResult {
        val gate = RbacAppRoleGuard.authorizeAppEntry(AndroidAppProfile.MANAGER_SUPERVISOR, identity, targetOutletId)
        if (gate.allowed) {
            activeIdentity = identity
            activeOutletId = targetOutletId
        }
        return gate
    }

    fun attemptOwnerOnlyDeviceRevoke(): RoleCheckResult {
        val actor = activeIdentity ?: return RoleCheckResult.deny(401, "UNAUTHENTICATED", "Sign-in required.")
        return RbacAppRoleGuard.authorizeOwnerRpc(actor, RbacAppRoleGuard.PERM_DEVICE_REVOKE)
    }

    fun issue60sOverrideToken(operationType: String): OverrideApprovalToken {
        val actor = activeIdentity ?: throw SecurityException("401 UNAUTHENTICATED")
        val outlet = activeOutletId ?: throw SecurityException("403 CROSS_OUTLET_FORBIDDEN")
        return overrideManager.issueOverrideToken(actor, outlet, operationType, ttlSeconds = 60L)
    }

    fun redeemOverrideTokenForPos(tokenId: String, outletId: UUID, operationType: String): RoleCheckResult =
        overrideManager.consumeOverrideToken(tokenId, outletId, operationType)

    fun grantBillerAttendanceDelegation(
        cashierUserId: UUID,
        terminalId: UUID,
        durationMinutes: Long = 120L
    ): BillerDelegationState {
        require(durationMinutes in 1L..1440L) { "Delegation duration cannot exceed 24 hours." }
        val state = BillerDelegationState(
            grantId = UUID.randomUUID().toString(),
            cashierUserId = cashierUserId,
            terminalId = terminalId,
            expiresAtEpochMs = timeProviderMs() + (durationMinutes * 60_000L),
            isRevoked = false
        )
        _delegations.value = _delegations.value + state
        return state
    }

    fun revokeBillerDelegation(grantId: String) {
        _delegations.value = _delegations.value.map { if (it.grantId == grantId) it.copy(isRevoked = true) else it }
    }

    fun generateRotatingAttendanceQr(outletSecretBytes: ByteArray): RotatingAttendanceQrPayload {
        val outlet = activeOutletId ?: throw SecurityException("403 CROSS_OUTLET_FORBIDDEN")
        val bucket = timeProviderMs() / 30_000L
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(outletSecretBytes, "HmacSHA256"))
        val digest = mac.doFinal("${outlet}:$bucket".toByteArray(StandardCharsets.UTF_8))
        val hex = digest.joinToString("") { "%02x".format(it) }
        return RotatingAttendanceQrPayload(outlet, bucket, hex)
    }

    fun verifyAttendanceQrConstantTime(payload: RotatingAttendanceQrPayload, outletSecretBytes: ByteArray): Boolean {
        val bucketNow = timeProviderMs() / 30_000L
        if (kotlin.math.abs(payload.bucket30s - bucketNow) > 1L) return false
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(outletSecretBytes, "HmacSHA256"))
        val expectedHex = mac.doFinal("${payload.outletId}:${payload.bucket30s}".toByteArray(StandardCharsets.UTF_8))
            .joinToString("") { "%02x".format(it) }
        return MessageDigest.isEqual(
            payload.hmacSha256Hex.toByteArray(StandardCharsets.UTF_8),
            expectedHex.toByteArray(StandardCharsets.UTF_8)
        )
    }

    companion object {
        const val OP_VOID_POST_KOT = "pos.void.post_kot"
        const val OP_HIGH_DISCOUNT = "pos.discount.high"
        const val OP_REFUND_CREDIT_NOTE = "pos.refund.credit_note"
        const val OP_PETTY_CASH_HIGH = "pos.drawer.no_sale"
    }
}
