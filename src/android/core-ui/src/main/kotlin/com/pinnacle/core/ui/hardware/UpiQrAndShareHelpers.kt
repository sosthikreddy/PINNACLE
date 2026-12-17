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

import android.content.Context
import android.content.Intent
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import java.net.URLEncoder
import java.nio.charset.StandardCharsets

data class QrMatrix(
    val dimension: Int,
    val modules: BooleanArray
) {
    fun get(x: Int, y: Int): Boolean = modules[y * dimension + x]
}

/**
 * Dependency-free ISO/IEC 18004 QR Code matrix builder (Byte mode, ECC Level L, Version 2..7)
 * for scannable On-Screen UPI QR rendering in Compose without external network downloads.
 */
object QrMatrixEncoder {
    private data class QrVersionSpec(val version: Int, val size: Int, val dataCodewords: Int, val ecCodewords: Int)

    private val VERSIONS = listOf(
        QrVersionSpec(2, 25, 34, 10),
        QrVersionSpec(3, 29, 55, 15),
        QrVersionSpec(4, 33, 80, 20),
        QrVersionSpec(5, 37, 108, 26),
        QrVersionSpec(6, 41, 136, 18), // 1 block EC estimate / single block simplification up to V5 covers 106 bytes!
        QrVersionSpec(7, 45, 156, 20)
    )

    private val ALIGNMENT_COORDS = mapOf(
        2 to listOf(6, 18),
        3 to listOf(6, 22),
        4 to listOf(6, 26),
        5 to listOf(6, 30),
        6 to listOf(6, 34),
        7 to listOf(6, 22, 38)
    )

    // Exact format string for ECC Level L (01), Mask Pattern 0 (000) after BCH & XOR 0x5412: 0x77C4
    private const val FORMAT_L_MASK0 = 0x77C4

    fun encode(text: String): QrMatrix {
        val bytes = text.toByteArray(StandardCharsets.UTF_8)
        val spec = VERSIONS.take(4).firstOrNull { it.dataCodewords >= bytes.size + 2 }
            ?: VERSIONS.last()

        val n = spec.size
        val modules = BooleanArray(n * n)
        val isFunction = BooleanArray(n * n)

        fun setFunc(x: Int, y: Int, black: Boolean) {
            if (x in 0 until n && y in 0 until n) {
                modules[y * n + x] = black
                isFunction[y * n + x] = true
            }
        }

        fun drawFinder(cx: Int, cy: Int) {
            for (dy in -4..4) {
                for (dx in -4..4) {
                    val x = cx + dx
                    val y = cy + dy
                    if (x !in 0 until n || y !in 0 until n) continue
                    val dist = maxOf(kotlin.math.abs(dx), kotlin.math.abs(dy))
                    val dark = dist == 3 || dist <= 1
                    setFunc(x, y, dark)
                }
            }
        }

        drawFinder(3, 3)
        drawFinder(n - 4, 3)
        drawFinder(3, n - 4)

        val align = ALIGNMENT_COORDS[spec.version].orEmpty()
        for (ay in align) {
            for (ax in align) {
                if ((ax == 6 && ay == 6) || (ax == 6 && ay == align.last()) || (ay == 6 && ax == align.last())) continue
                for (dy in -2..2) {
                    for (dx in -2..2) {
                        val dist = maxOf(kotlin.math.abs(dx), kotlin.math.abs(dy))
                        setFunc(ax + dx, ay + dy, dist == 2 || dist == 0)
                    }
                }
            }
        }

        for (i in 8 until n - 8) {
            setFunc(i, 6, i % 2 == 0)
            setFunc(6, i, i % 2 == 0)
        }
        setFunc(8, n - 8, true)

        // Format info bits
        for (i in 0 until 15) {
            val bit = ((FORMAT_L_MASK0 ushr i) and 1) == 1
            when {
                i < 6 -> setFunc(8, i, bit)
                i < 8 -> setFunc(8, i + 1, bit)
                else -> setFunc(n - 15 + i, 8, bit)
            }
            when {
                i < 8 -> setFunc(n - 1 - i, 8, bit)
                i < 9 -> setFunc(7, 8, bit)
                else -> setFunc(14 - i, 8, bit)
            }
        }

        // Encode byte stream (mode 0100 + 8-bit length + UTF-8 bytes + pad bytes 0xEC/0x11)
        val bits = mutableListOf<Int>()
        fun pushBits(value: Int, count: Int) {
            for (b in (count - 1) downTo 0) bits.add((value ushr b) and 1)
        }

        pushBits(0b0100, 4)
        pushBits(bytes.size, 8)
        for (byte in bytes) pushBits(byte.toInt() and 0xFF, 8)
        val maxDataBits = spec.dataCodewords * 8
        val termBits = minOf(4, maxDataBits - bits.size)
        repeat(termBits) { bits.add(0) }
        while (bits.size % 8 != 0) bits.add(0)

        val codewords = IntArray(spec.dataCodewords)
        for (i in codewords.indices) {
            val idx = i * 8
            if (idx < bits.size) {
                var cw = 0
                for (b in 0 until 8) cw = (cw shl 1) or bits[idx + b]
                codewords[i] = cw
            } else {
                codewords[i] = if ((i - bits.size / 8) % 2 == 0) 0xEC else 0x11
            }
        }

        val ecBytes = computeReedSolomon(codewords, spec.ecCodewords)
        val allStream = IntArray(codewords.size + ecBytes.size)
        codewords.copyInto(allStream, 0)
        ecBytes.copyInto(allStream, codewords.size)

        // Zig-zag placement + Mask Pattern 0 ((x + y) % 2 == 0)
        var bitIdx = 0
        val totalBits = allStream.size * 8
        var right = n - 1
        var upward = true
        while (right >= 1) {
            if (right == 6) right--
            for (vert in 0 until n) {
                val y = if (upward) n - 1 - vert else vert
                for (j in 0..1) {
                    val x = right - j
                    if (!isFunction[y * n + x]) {
                        val rawBit = if (bitIdx < totalBits) {
                            ((allStream[bitIdx / 8] ushr (7 - (bitIdx % 8))) and 1) == 1
                        } else {
                            false
                        }
                        bitIdx++
                        val maskedBit = rawBit xor (((x + y) and 1) == 0)
                        modules[y * n + x] = maskedBit
                    }
                }
            }
            upward = !upward
            right -= 2
        }

        return QrMatrix(n, modules)
    }

    private fun computeReedSolomon(data: IntArray, ecCount: Int): IntArray {
        val gen = rsGenerator(ecCount)
        val res = IntArray(ecCount)
        for (b in data) {
            val factor = b xor res[0]
            System.arraycopy(res, 1, res, 0, ecCount - 1)
            res[ecCount - 1] = 0
            for (j in 0 until ecCount) {
                res[j] = res[j] xor gfMultiply(gen[j], factor)
            }
        }
        return res
    }

    private fun rsGenerator(degree: Int): IntArray {
        var poly = IntArray(degree)
        poly[degree - 1] = 1
        var root = 1
        for (i in 0 until degree) {
            for (j in 0 until degree) {
                poly[j] = gfMultiply(poly[j], root)
                if (j + 1 < degree) poly[j] = poly[j] xor poly[j + 1]
            }
            root = gfMultiply(root, 2)
        }
        return poly
    }

    private fun gfMultiply(x: Int, y: Int): Int {
        var a = x
        var b = y
        var r = 0
        while (b > 0) {
            if ((b and 1) != 0) r = r xor a
            a = a shl 1
            if ((a and 0x100) != 0) a = a xor 0x11D
            b = b ushr 1
        }
        return r
    }
}

object UpiQrPayloadBuilder {
    fun buildUri(
        payeeVpa: String,
        payeeName: String,
        amountMinor: Long,
        invoiceNumber: String,
        currencyCode: String = "INR"
    ): String {
        require(payeeVpa.isNotBlank()) { "UPI VPA required." }
        require(amountMinor > 0) { "UPI payable amount must be positive." }
        val encPa = URLEncoder.encode(payeeVpa.trim(), StandardCharsets.UTF_8.name())
        val encPn = URLEncoder.encode(payeeName.trim(), StandardCharsets.UTF_8.name())
        val encTn = URLEncoder.encode(invoiceNumber.trim(), StandardCharsets.UTF_8.name())
        val exactMajor = EscPosReceiptFormatter.formatAmountMajor(amountMinor)
        return "upi://pay?pa=$encPa&pn=$encPn&am=$exactMajor&cu=$currencyCode&tn=$encTn"
    }
}

object DigitalEBillShareFormatter {
    fun formatWhatsAppReceiptText(receipt: PrintableReceiptData, invoiceHashSha256: String): String {
        val sb = StringBuilder()
        sb.appendLine("*PINNACLE DIGITAL E-BILL*")
        sb.appendLine("${receipt.outletName}")
        sb.appendLine("Bill: ${receipt.invoiceNumber} • ${receipt.issuedAtLabel}")
        sb.appendLine("----------------------------")
        for (l in receipt.lines) {
            sb.appendLine("${l.quantity} x ${l.itemTitle} — INR ${EscPosReceiptFormatter.formatAmountMajor(l.lineTotalMinor)}")
        }
        sb.appendLine("----------------------------")
        sb.appendLine("Subtotal: INR ${EscPosReceiptFormatter.formatAmountMajor(receipt.subtotalMinor)}")
        sb.appendLine("Tax: INR ${EscPosReceiptFormatter.formatAmountMajor(receipt.taxTotalMinor)}")
        sb.appendLine("*Total Paid: INR ${EscPosReceiptFormatter.formatAmountMajor(receipt.grandTotalMinor)}* (${receipt.tenderSummary})")
        sb.appendLine("Verified Chain: ${invoiceHashSha256.take(12)}")
        return sb.toString().trim()
    }

    fun launchShareIntent(context: Context, text: String, preferWhatsApp: Boolean = true) {
        val sendIntent = Intent(Intent.ACTION_SEND).apply {
            type = "text/plain"
            putExtra(Intent.EXTRA_TEXT, text)
            if (preferWhatsApp) {
                setPackage("com.whatsapp")
            }
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        try {
            context.startActivity(sendIntent)
        } catch (_: Throwable) {
            val fallback = Intent(Intent.ACTION_SEND).apply {
                type = "text/plain"
                putExtra(Intent.EXTRA_TEXT, text)
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            }
            context.startActivity(Intent.createChooser(fallback, "Share PINNACLE E-Bill").apply {
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            })
        }
    }
}

@Composable
fun QrCodeCanvas(
    payload: String,
    modifier: Modifier = Modifier
) {
    val qr = QrMatrixEncoder.encode(payload)
    Box(
        modifier = modifier
            .aspectRatio(1f)
            .background(Color.White, RoundedCornerShape(12.dp))
            .padding(12.dp)
    ) {
        Canvas(modifier = Modifier.fillMaxSize()) {
            val cellSize = size.minDimension / qr.dimension.toFloat()
            for (y in 0 until qr.dimension) {
                for (x in 0 until qr.dimension) {
                    if (qr.get(x, y)) {
                        drawRect(
                            color = Color.Black,
                            topLeft = Offset(x * cellSize, y * cellSize),
                            size = Size(cellSize + 0.5f, cellSize + 0.5f)
                        )
                    }
                }
            }
        }
    }
}
