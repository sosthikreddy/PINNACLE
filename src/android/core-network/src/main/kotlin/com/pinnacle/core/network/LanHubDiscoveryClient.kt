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

import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.URI
import java.nio.charset.StandardCharsets

data class LanHubEndpoint(
    val outletId: String,
    val lanHost: String,
    val grpcPort: Int,
    val caThumbprintSha256: String
) {
    fun toPinnedHttpsUri(): URI = URI("https://$lanHost:$grpcPort")
}

/**
 * Zero-internet UDP LAN discovery helper for resolving the local store Outlet Hub mTLS endpoint.
 */
object LanHubDiscoveryClient {
    const val PROBE_REQUEST_TOKEN = "PINNACLE_DISCOVER_HUB_V1"
    const val DEFAULT_DISCOVERY_PORT = 5444

    fun discoverOnLan(
        discoveryPort: Int = DEFAULT_DISCOVERY_PORT,
        timeoutMs: Int = 800,
        targetAddress: String = "255.255.255.255"
    ): List<LanHubEndpoint> {
        val found = mutableMapOf<String, LanHubEndpoint>()
        val socket = DatagramSocket()
        socket.broadcast = true
        socket.soTimeout = timeoutMs
        socket.use { sock ->
            val reqBytes = PROBE_REQUEST_TOKEN.toByteArray(StandardCharsets.UTF_8)
            val target = InetAddress.getByName(targetAddress)
            sock.send(DatagramPacket(reqBytes, reqBytes.size, target, discoveryPort))

            val buf = ByteArray(4096)
            val deadline = System.currentTimeMillis() + timeoutMs
            while (System.currentTimeMillis() < deadline) {
                try {
                    val rx = DatagramPacket(buf, buf.size)
                    sock.receive(rx)
                    val json = String(rx.data, 0, rx.length, StandardCharsets.UTF_8)
                    val ep = parseAnnouncementJson(json, rx.address.hostAddress ?: "")
                    if (ep != null) {
                        found[ep.outletId] = ep
                    }
                } catch (_: Exception) {
                    break
                }
            }
        }
        return found.values.toList()
    }

    internal fun parseAnnouncementJson(json: String, fallbackHost: String): LanHubEndpoint? {
        if (!json.contains("pinnacle-lan-hub-v1")) return null
        val outletId = extractJsonString(json, "OutletId") ?: extractJsonString(json, "outletId") ?: return null
        val grpcPort = extractJsonInt(json, "GrpcPort") ?: extractJsonInt(json, "grpcPort") ?: 5443
        val thumb = extractJsonString(json, "CaThumbprintSha256") ?: extractJsonString(json, "caThumbprintSha256") ?: ""
        return LanHubEndpoint(outletId, fallbackHost, grpcPort, thumb)
    }

    private fun extractJsonString(json: String, key: String): String? {
        val m = Regex("\"$key\"\\s*:\\s*\"([^\"]+)\"").find(json)
        return m?.groupValues?.getOrNull(1)
    }

    private fun extractJsonInt(json: String, key: String): Int? {
        val m = Regex("\"$key\"\\s*:\\s*(\\d+)").find(json)
        return m?.groupValues?.getOrNull(1)?.toIntOrNull()
    }
}
