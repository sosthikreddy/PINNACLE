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

import io.grpc.ManagedChannel
import io.grpc.okhttp.OkHttpChannelBuilder
import java.net.InetAddress
import java.net.Socket
import java.net.URI
import java.security.KeyStore
import java.security.PrivateKey
import java.security.SecureRandom
import java.security.cert.CertificateFactory
import java.security.cert.X509Certificate
import javax.net.ssl.KeyManager
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocketFactory
import javax.net.ssl.TrustManagerFactory
import javax.net.ssl.X509ExtendedKeyManager
import javax.net.ssl.X509TrustManager

enum class SyncBoundaryMode {
    MODE_A_LOCAL_ONLY,
    MODE_B_LAN_PLUS_BACKUP,
    MODE_C_ZERO_PII_CLOUD_REPORTING,
    MODE_D_OPT_IN_CUSTOMER_CRM
}

/**
 * Enforces mutual-TLS pinning to the Local Outlet Hub Private CA and blocks Mode A cloud telemetry egress.
 */
object MtlsHubChannelFactory {

    fun validateHubUri(hubUri: URI, syncMode: SyncBoundaryMode) {
        if (!hubUri.scheme.equals("https", ignoreCase = true)) {
            throw SecurityException("SECURITY_VIOLATION: Local Outlet Hub requires HTTPS/mTLS transport (cleartext '${hubUri.scheme}' forbidden).")
        }

        val host = hubUri.host?.lowercase() ?: throw SecurityException("Missing hub host.")
        if (syncMode == SyncBoundaryMode.MODE_A_LOCAL_ONLY && !isLanOrLoopbackHost(host)) {
            throw SecurityException("MODE_A_EGRESS_BLOCKED: Non-LAN endpoint '$host' is forbidden under Strict Local-Only Mode A.")
        }
    }

    fun isLanOrLoopbackHost(host: String): Boolean {
        val clean = host.trim().lowercase()
        if (clean == "localhost" || clean.endsWith(".local")) return true
        return try {
            val addr = InetAddress.getByName(clean)
            addr.isLoopbackAddress || addr.isSiteLocalAddress || addr.isLinkLocalAddress
        } catch (_: Exception) {
            false
        }
    }

    fun buildPinnedSslSocketFactory(
        outletCaCert: X509Certificate,
        clientPrivateKey: PrivateKey?,
        clientCertChain: Array<X509Certificate>?
    ): SSLSocketFactory {
        val trustStore = KeyStore.getInstance(KeyStore.getDefaultType()).apply {
            load(null, null)
            setCertificateEntry("pinnacle-outlet-ca", outletCaCert)
        }
        val tmf = TrustManagerFactory.getInstance(TrustManagerFactory.getDefaultAlgorithm()).apply {
            init(trustStore)
        }
        val keyManagers: Array<KeyManager>? = if (clientPrivateKey != null && clientCertChain != null && clientCertChain.isNotEmpty()) {
            arrayOf(SingleClientCertKeyManager("pinnacle-device", clientPrivateKey, clientCertChain))
        } else {
            null
        }
        val sslContext = SSLContext.getInstance("TLSv1.3")
        sslContext.init(keyManagers, tmf.trustManagers, SecureRandom())
        return sslContext.socketFactory
    }

    fun createPinnedChannel(
        hubUri: URI,
        syncMode: SyncBoundaryMode,
        outletCaCertPem: ByteArray,
        clientPrivateKey: PrivateKey? = null,
        clientCertChain: Array<X509Certificate>? = null
    ): ManagedChannel {
        validateHubUri(hubUri, syncMode)
        val cf = CertificateFactory.getInstance("X.509")
        val caCert = outletCaCertPem.inputStream().use { cf.generateCertificate(it) as X509Certificate }
        val port = if (hubUri.port > 0) hubUri.port else 443
        val socketFactory = buildPinnedSslSocketFactory(caCert, clientPrivateKey, clientCertChain)
        return OkHttpChannelBuilder.forAddress(hubUri.host, port)
            .sslSocketFactory(socketFactory)
            .build()
    }

    private class SingleClientCertKeyManager(
        private val alias: String,
        private val privateKey: PrivateKey,
        private val chain: Array<X509Certificate>
    ) : X509ExtendedKeyManager() {
        override fun getClientAliases(keyType: String?, issuers: Array<out java.security.Principal>?) = arrayOf(alias)
        override fun chooseClientAlias(keyType: Array<out String>?, issuers: Array<out java.security.Principal>?, socket: Socket?) = alias
        override fun getServerAliases(keyType: String?, issuers: Array<out java.security.Principal>?) = null
        override fun chooseServerAlias(keyType: String?, issuers: Array<out java.security.Principal>?, socket: Socket?) = null
        override fun getCertificateChain(alias: String?) = if (alias == this.alias) chain else null
        override fun getPrivateKey(alias: String?) = if (alias == this.alias) privateKey else null
    }
}
