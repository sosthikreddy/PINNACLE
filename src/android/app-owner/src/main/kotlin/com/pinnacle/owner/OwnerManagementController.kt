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

data class BulkMenuItemDraft(
    val sku: String,
    val name: String,
    val priceMinor: Long,
    val category: String = "Mains",
    val dietaryTag: String = "VEG",
    val isAvailable: Boolean = true
)

data class OwnerPulseSummary(
    val todayGrossSalesMinor: Long,
    val cashVarianceMinor: Long,
    val postKotVoidCount: Int,
    val unacknowledgedMarginAlerts: Int
)

data class PendingRemoteApproval(
    val approvalId: String,
    val requestType: String,
    val requestedByName: String,
    val requestedAmountMinor: Long,
    val reason: String,
    val status: String = "PENDING",
    val signedOverrideToken: String? = null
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

    private val _bulkMenu = MutableStateFlow<List<BulkMenuItemDraft>>(emptyList())
    val bulkMenu: StateFlow<List<BulkMenuItemDraft>> = _bulkMenu.asStateFlow()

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

    fun bulkUploadMenuCsv(csvContent: String): RoleCheckResult {
        val actor = activeIdentity ?: return RoleCheckResult.deny(401, "UNAUTHENTICATED", "Sign-in required.")
        val permGate = RbacAppRoleGuard.authorizeOwnerRpc(actor, RbacAppRoleGuard.PERM_CATALOG_WRITE)
        if (!permGate.allowed) return permGate

        val lines = csvContent.replace("\r\n", "\n").split('\n').filter { it.isNotBlank() }
        if (lines.size < 2) return RoleCheckResult.deny(422, "EMPTY_CSV", "Include header and menu rows.")

        val bySku = _bulkMenu.value.associateBy { it.sku.uppercase() }.toMutableMap()
        for (i in 1 until lines.size) {
            val cols = lines[i].split(',')
            if (cols.size < 4) return RoleCheckResult.deny(422, "TOO_FEW_COLUMNS", "Expected at least 4 columns.")
            val sku = cols[0].trim()
            val name = cols[1].trim()
            val price = cols[2].trim().toLongOrNull() ?: -1L
            if (sku.isEmpty() || name.isEmpty() || price < 0L) {
                return RoleCheckResult.deny(422, "INVALID_MENU_ROW", "Invalid SKU/name/price on row ${i + 1}.")
            }
            val diet = cols[3].trim().uppercase()
            val cat = if (cols.size > 4 && cols[4].isNotBlank()) cols[4].trim() else "Mains"
            bySku[sku.uppercase()] = BulkMenuItemDraft(sku, name, price, cat, diet, true)
        }
        _bulkMenu.value = bySku.values.sortedWith(compareBy({ it.category }, { it.name }))
        return RoleCheckResult.allow()
    }

    fun bulkDownloadMenuCsv(): String {
        val header = "sku,name,price_minor,dietary_tag,category,is_available"
        val body = _bulkMenu.value.joinToString("\n") {
            "${it.sku},${it.name},${it.priceMinor},${it.dietaryTag},${it.category},${it.isAvailable}"
        }
        return if (body.isEmpty()) header else "$header\n$body"
    }

    fun bulkEditMenuItems(
        skus: Set<String>,
        pricePercentDelta: Double? = null,
        setCategory: String? = null,
        setAvailable: Boolean? = null
    ): RoleCheckResult {
        val actor = activeIdentity ?: return RoleCheckResult.deny(401, "UNAUTHENTICATED", "Sign-in required.")
        val permGate = RbacAppRoleGuard.authorizeOwnerRpc(actor, RbacAppRoleGuard.PERM_CATALOG_WRITE)
        if (!permGate.allowed) return permGate

        val upperSkus = skus.map { it.trim().uppercase() }.toSet()
        _bulkMenu.value = _bulkMenu.value.map { item ->
            if (item.sku.uppercase() !in upperSkus) item
            else {
                val nextPrice = if (pricePercentDelta != null) {
                    Math.max(0L, Math.round(item.priceMinor * (1.0 + pricePercentDelta / 100.0)))
                } else {
                    item.priceMinor
                }
                item.copy(
                    priceMinor = nextPrice,
                    category = setCategory?.takeIf { it.isNotBlank() } ?: item.category,
                    isAvailable = setAvailable ?: item.isAvailable
                )
            }
        }
        return RoleCheckResult.allow()
    }

    fun bulkRemoveMenuSkus(skus: Set<String>, clearAll: Boolean = false): RoleCheckResult {
        val actor = activeIdentity ?: return RoleCheckResult.deny(401, "UNAUTHENTICATED", "Sign-in required.")
        val permGate = RbacAppRoleGuard.authorizeOwnerRpc(actor, RbacAppRoleGuard.PERM_CATALOG_WRITE)
        if (!permGate.allowed) return permGate

        if (clearAll) {
            _bulkMenu.value = emptyList()
            return RoleCheckResult.allow()
        }
        val upperSkus = skus.map { it.trim().uppercase() }.toSet()
        _bulkMenu.value = _bulkMenu.value.filterNot { it.sku.uppercase() in upperSkus }
        return RoleCheckResult.allow()
    }

    private val _pulseSummary = MutableStateFlow<OwnerPulseSummary?>(null)
    val pulseSummary: StateFlow<OwnerPulseSummary?> = _pulseSummary.asStateFlow()

    private val _remoteApprovals = MutableStateFlow<List<PendingRemoteApproval>>(emptyList())
    val remoteApprovals: StateFlow<List<PendingRemoteApproval>> = _remoteApprovals.asStateFlow()

    fun updateLivePulseSummary(summary: OwnerPulseSummary) {
        _pulseSummary.value = summary
    }

    fun enqueuePendingRemoteApproval(item: PendingRemoteApproval) {
        _remoteApprovals.value = listOf(item) + _remoteApprovals.value
    }

    fun resolveRemoteOverrideOneTap(
        approvalId: String,
        approve: Boolean,
        stepUpVerified: Boolean
    ): RoleCheckResult {
        val actor = activeIdentity ?: return RoleCheckResult.deny(401, "UNAUTHENTICATED", "Sign-in required.")
        val permGate = RbacAppRoleGuard.authorizeOwnerRpc(actor, RbacAppRoleGuard.PERM_APPROVAL_OVERRIDE)
        if (!permGate.allowed) return permGate
        if (!stepUpVerified) return RoleCheckResult.deny(403, "BIOMETRIC_STEP_UP_REQUIRED", "Biometric confirmation required for remote override.")

        _remoteApprovals.value = _remoteApprovals.value.map { req ->
            if (req.approvalId != approvalId) req
            else if (approve) req.copy(status = "APPROVED", signedOverrideToken = "APROV-${approvalId.take(10).uppercase()}")
            else req.copy(status = "REJECTED", signedOverrideToken = null)
        }
        return RoleCheckResult.allow()
    }
}
