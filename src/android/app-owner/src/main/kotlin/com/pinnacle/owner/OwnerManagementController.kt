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

package com.pinnacle.owner

import com.pinnacle.core.database.OfflineCachePiiSanitizer
import com.pinnacle.core.network.AndroidAppProfile
import com.pinnacle.core.network.MtlsHubChannelFactory
import com.pinnacle.core.network.RbacAppRoleGuard
import com.pinnacle.core.network.RoleCheckResult
import com.pinnacle.core.network.StaffSessionIdentity
import com.pinnacle.core.network.SyncBoundaryMode
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.net.URI
import java.util.UUID

data class PairedDeviceInfo(
    val deviceId: String,
    val label: String,
    val roleLabel: String,
    val isRevoked: Boolean = false
)

data class FeedbackRecoveryAlert(
    val alertId: String,
    val ratingOutOf5: Int,
    val orderNumber: String,
    val summaryWithoutPii: String
)

class OwnerManagementController {
    val requiresFlagSecure: Boolean = true
    private var activeIdentity: StaffSessionIdentity? = null
    private var stepUpVerified: Boolean = false

    private val _syncMode = MutableStateFlow(SyncBoundaryMode.MODE_A_LOCAL_ONLY)
    val syncMode: StateFlow<SyncBoundaryMode> = _syncMode.asStateFlow()

    private val _devices = MutableStateFlow<List<PairedDeviceInfo>>(emptyList())
    val devices: StateFlow<List<PairedDeviceInfo>> = _devices.asStateFlow()

    private val _alerts = MutableStateFlow<List<FeedbackRecoveryAlert>>(emptyList())
    val alerts: StateFlow<List<FeedbackRecoveryAlert>> = _alerts.asStateFlow()

    fun signIn(identity: StaffSessionIdentity, outletId: UUID): RoleCheckResult {
        val gate = RbacAppRoleGuard.authorizeAppEntry(AndroidAppProfile.OWNER_EXECUTIVE, identity, outletId)
        if (gate.allowed) {
            activeIdentity = identity
        }
        return gate
    }

    fun markBiometricStepUpVerified(verified: Boolean) {
        stepUpVerified = verified
    }

    fun connectLanMtls(lanHubUri: URI): Boolean {
        MtlsHubChannelFactory.validateHubUri(lanHubUri, _syncMode.value)
        return true
    }

    fun seedDevices(items: List<PairedDeviceInfo>) {
        _devices.value = items
    }

    fun revokeDevice(deviceId: String): RoleCheckResult {
        val actor = activeIdentity ?: return RoleCheckResult.deny(401, "UNAUTHENTICATED", "Sign-in required.")
        val permGate = RbacAppRoleGuard.authorizeOwnerRpc(actor, RbacAppRoleGuard.PERM_DEVICE_REVOKE)
        if (!permGate.allowed) return permGate
        if (!stepUpVerified) return RoleCheckResult.deny(403, "BIOMETRIC_STEP_UP_REQUIRED", "Confirm BiometricPrompt before revoking a device.")
        _devices.value = _devices.value.map { if (it.deviceId == deviceId) it.copy(isRevoked = true) else it }
        return RoleCheckResult.allow()
    }

    fun updateSyncBoundaryMode(mode: SyncBoundaryMode): RoleCheckResult {
        val actor = activeIdentity ?: return RoleCheckResult.deny(401, "UNAUTHENTICATED", "Sign-in required.")
        val permGate = RbacAppRoleGuard.authorizeOwnerRpc(actor, RbacAppRoleGuard.PERM_SYNC_CONSENT_MANAGE)
        if (!permGate.allowed) return permGate
        _syncMode.value = mode
        return RoleCheckResult.allow()
    }

    fun validatePhotoUploadBytes(headerBytes: ByteArray): Boolean {
        if (headerBytes.size < 4) return false
        val isPng = headerBytes[0] == 0x89.toByte() && headerBytes[1] == 0x50.toByte() && headerBytes[2] == 0x4E.toByte() && headerBytes[3] == 0x47.toByte()
        val isJpeg = headerBytes[0] == 0xFF.toByte() && headerBytes[1] == 0xD8.toByte() && headerBytes[2] == 0xFF.toByte()
        val isRiff = headerBytes[0] == 0x52.toByte() && headerBytes[1] == 0x49.toByte() && headerBytes[2] == 0x46.toByte() && headerBytes[3] == 0x46.toByte()
        return isPng || isJpeg || isRiff
    }

    fun pushServiceRecoveryAlert(alert: FeedbackRecoveryAlert) {
        OfflineCachePiiSanitizer.assertZeroTier1Pii(alert.summaryWithoutPii)
        _alerts.value = listOf(alert) + _alerts.value
    }
}
