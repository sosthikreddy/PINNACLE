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

import java.security.SecureRandom
import java.util.Base64
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap

enum class AndroidStaffRole {
    OWNER,
    MANAGER,
    CASHIER,
    CAPTAIN,
    KITCHEN_STAFF,
    EMPLOYEE
}

enum class AndroidAppProfile(val permittedRoles: Set<AndroidStaffRole>) {
    CAPTAIN_FLOOR(setOf(AndroidStaffRole.OWNER, AndroidStaffRole.MANAGER, AndroidStaffRole.CAPTAIN)),
    KDS_KITCHEN(setOf(AndroidStaffRole.OWNER, AndroidStaffRole.MANAGER, AndroidStaffRole.KITCHEN_STAFF)),
    OWNER_EXECUTIVE(setOf(AndroidStaffRole.OWNER)),
    MANAGER_SUPERVISOR(setOf(AndroidStaffRole.OWNER, AndroidStaffRole.MANAGER)),
    EMPLOYEE_ATTENDANCE(
        setOf(
            AndroidStaffRole.OWNER,
            AndroidStaffRole.MANAGER,
            AndroidStaffRole.CASHIER,
            AndroidStaffRole.CAPTAIN,
            AndroidStaffRole.KITCHEN_STAFF,
            AndroidStaffRole.EMPLOYEE
        )
    )
}

data class StaffSessionIdentity(
    val audience: String,
    val userId: UUID,
    val tenantId: UUID,
    val role: AndroidStaffRole,
    val assignedOutletIds: Set<UUID>,
    val ownerGrantedManagerPermissions: Set<String> = emptySet()
)

data class RoleCheckResult(
    val allowed: Boolean,
    val httpStatus: Int,
    val code: String,
    val reason: String
) {
    companion object {
        fun allow() = RoleCheckResult(true, 200, "OK", "Allowed")
        fun deny(status: Int, code: String, reason: String) = RoleCheckResult(false, status, code, reason)
    }
}

object RbacAppRoleGuard {
    const val STAFF_AUDIENCE = "pinnacle-staff"
    const val CUSTOMER_AUDIENCE = "pinnacle-customer"

    const val PERM_DEVICE_REVOKE = "device.revoke"
    const val PERM_SYNC_CONSENT_MANAGE = "sync.consent.manage"
    const val PERM_SUPPORT_GRANT_MANAGE = "support.grant.manage"
    const val PERM_CUSTOMER_PII_REVEAL = "customer.pii.reveal"
    const val PERM_CATALOG_WRITE = "catalog.write"
    const val PERM_APPROVAL_OVERRIDE = "approval.override.issue"

    private val ownerSensitivePermissions = setOf(
        PERM_DEVICE_REVOKE,
        PERM_SYNC_CONSENT_MANAGE,
        PERM_SUPPORT_GRANT_MANAGE,
        PERM_CUSTOMER_PII_REVEAL,
        PERM_APPROVAL_OVERRIDE
    )

    fun authorizeAppEntry(
        app: AndroidAppProfile,
        identity: StaffSessionIdentity,
        targetOutletId: UUID
    ): RoleCheckResult {
        if (identity.audience != STAFF_AUDIENCE) {
            return RoleCheckResult.deny(
                403,
                "NON_STAFF_AUDIENCE_BLOCKED",
                "Customer tokens may never sign into PINNACLE Android staff apps."
            )
        }
        if (identity.role !in app.permittedRoles) {
            return RoleCheckResult.deny(
                403,
                "APP_ROLE_LOCKED",
                "Role ${identity.role} is forbidden from opening ${app.name}."
            )
        }
        if (targetOutletId !in identity.assignedOutletIds) {
            return RoleCheckResult.deny(
                403,
                "CROSS_OUTLET_FORBIDDEN",
                "Actor is not assigned to outlet $targetOutletId."
            )
        }
        return RoleCheckResult.allow()
    }

    fun authorizeOwnerRpc(identity: StaffSessionIdentity, permission: String): RoleCheckResult {
        if (identity.audience != STAFF_AUDIENCE) {
            return RoleCheckResult.deny(403, "NON_STAFF_AUDIENCE_BLOCKED", "Customer tokens forbidden.")
        }
        if (identity.role == AndroidStaffRole.OWNER) {
            return RoleCheckResult.allow()
        }
        if (identity.role == AndroidStaffRole.MANAGER &&
            permission in ownerSensitivePermissions &&
            permission in identity.ownerGrantedManagerPermissions
        ) {
            return RoleCheckResult.allow()
        }
        return RoleCheckResult.deny(
            403,
            "OWNER_PERMISSION_REQUIRED",
            "Role ${identity.role} lacks Owner authorization for '$permission'."
        )
    }
}

data class OverrideApprovalToken(
    val tokenId: String,
    val tenantId: UUID,
    val outletId: UUID,
    val operationType: String,
    val issuedByUserId: UUID,
    val issuedAtEpochMs: Long,
    val expiresAtEpochMs: Long
)

/**
 * Generates and enforces single-use 60-second override tokens issued from Manager/Owner mobile app.
 */
class SingleUseOverrideTokenManager(
    private val timeProviderMs: () -> Long = { System.currentTimeMillis() }
) {
    private val issuedTokens = ConcurrentHashMap<String, OverrideApprovalToken>()
    private val consumedTokenIds = ConcurrentHashMap.newKeySet<String>()
    private val random = SecureRandom()

    fun issueOverrideToken(
        issuer: StaffSessionIdentity,
        outletId: UUID,
        operationType: String,
        ttlSeconds: Long = 60L
    ): OverrideApprovalToken {
        val gate = RbacAppRoleGuard.authorizeAppEntry(AndroidAppProfile.MANAGER_SUPERVISOR, issuer, outletId)
        if (!gate.allowed) {
            throw SecurityException("${gate.httpStatus} ${gate.code}: ${gate.reason}")
        }
        require(ttlSeconds in 1L..60L) { "Override token TTL must be between 1 and 60 seconds." }

        val raw = ByteArray(18)
        random.nextBytes(raw)
        val tokenId = Base64.getUrlEncoder().withoutPadding().encodeToString(raw)
        val now = timeProviderMs()
        val token = OverrideApprovalToken(
            tokenId = tokenId,
            tenantId = issuer.tenantId,
            outletId = outletId,
            operationType = operationType,
            issuedByUserId = issuer.userId,
            issuedAtEpochMs = now,
            expiresAtEpochMs = now + (ttlSeconds * 1000L)
        )
        issuedTokens[tokenId] = token
        return token
    }

    fun consumeOverrideToken(tokenId: String, outletId: UUID, operationType: String): RoleCheckResult {
        val token = issuedTokens[tokenId]
            ?: return RoleCheckResult.deny(403, "OVERRIDE_TOKEN_UNKNOWN", "Unknown override token.")
        if (token.outletId != outletId || token.operationType != operationType) {
            return RoleCheckResult.deny(403, "OVERRIDE_TOKEN_MISMATCH", "Override token bound to another outlet or action.")
        }
        val now = timeProviderMs()
        if (now > token.expiresAtEpochMs) {
            return RoleCheckResult.deny(403, "OVERRIDE_TOKEN_EXPIRED", "Override token expired (max 60s window).")
        }
        if (!consumedTokenIds.add(tokenId)) {
            return RoleCheckResult.deny(409, "OVERRIDE_TOKEN_REPLAYED", "Single-use override token already consumed.")
        }
        return RoleCheckResult.allow()
    }
}
