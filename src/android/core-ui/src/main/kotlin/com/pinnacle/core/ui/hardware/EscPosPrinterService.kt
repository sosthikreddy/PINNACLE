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

import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothDevice
import android.bluetooth.BluetoothGatt
import android.bluetooth.BluetoothGattCallback
import android.bluetooth.BluetoothGattCharacteristic
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothProfile
import android.content.Context
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext
import java.io.IOException
import java.nio.charset.StandardCharsets
import java.util.UUID
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

enum class EscPosPaperWidth(val mm: Int, val charsPerLine: Int) {
    PAPER_58MM(58, 32),
    PAPER_80MM(80, 48)
}

enum class BluetoothTransportMode {
    CLASSIC_SPP,
    BLE_GATT
}

data class EscPosPrinterProfile(
    val address: String,
    val deviceName: String,
    val paperWidth: EscPosPaperWidth,
    val transportMode: BluetoothTransportMode = BluetoothTransportMode.CLASSIC_SPP
)

data class ReceiptPrintLine(
    val itemTitle: String,
    val quantity: Int,
    val lineTotalMinor: Long
)

data class PrintableReceiptData(
    val outletName: String,
    val invoiceNumber: String,
    val issuedAtLabel: String,
    val lines: List<ReceiptPrintLine>,
    val subtotalMinor: Long,
    val taxTotalMinor: Long,
    val grandTotalMinor: Long,
    val tenderSummary: String
)

data class PrinterPrintOutcome(
    val succeeded: Boolean,
    val bytesWritten: Int,
    val attempts: Int,
    val message: String
)

interface EscPosByteTransport {
    suspend fun sendBytes(profile: EscPosPrinterProfile, payload: ByteArray): Result<Unit>
}

object EscPosReceiptFormatter {
    private val CMD_INIT = byteArrayOf(0x1B, 0x40)
    private val CMD_ALIGN_CENTER = byteArrayOf(0x1B, 0x61, 0x01)
    private val CMD_ALIGN_LEFT = byteArrayOf(0x1B, 0x61, 0x00)
    private val CMD_BOLD_ON = byteArrayOf(0x1B, 0x45, 0x01)
    private val CMD_BOLD_OFF = byteArrayOf(0x1B, 0x45, 0x00)
    private val CMD_FEED_CUT = byteArrayOf(0x0A, 0x0A, 0x0A, 0x1D, 0x56, 0x42, 0x00)

    fun formatAmountMajor(minor: Long): String {
        val abs = kotlin.math.abs(minor)
        val whole = abs / 100L
        val dec = abs % 100L
        val sign = if (minor < 0) "-" else ""
        return "$sign$whole.${dec.toString().padStart(2, '0')}"
    }

    fun formatFixedColumnRow(left: String, right: String, width: Int): String {
        val safeRight = right.take(width)
        val maxLeft = (width - safeRight.length - 1).coerceAtLeast(1)
        val safeLeft = left.take(maxLeft)
        val spaces = (width - safeLeft.length - safeRight.length).coerceAtLeast(1)
        return (safeLeft + " ".repeat(spaces) + safeRight).take(width)
    }

    fun formatReceiptTextLines(receipt: PrintableReceiptData, width: EscPosPaperWidth): List<String> {
        val w = width.charsPerLine
        val sep = "-".repeat(w)
        val out = mutableListOf<String>()
        out.add(receipt.outletName.take(w))
        out.add("PINNACLE POS TAX INVOICE".take(w))
        out.add(formatFixedColumnRow(receipt.invoiceNumber, receipt.issuedAtLabel, w))
        out.add(sep)
        for (line in receipt.lines) {
            val label = "${line.quantity}x ${line.itemTitle}"
            val amt = formatAmountMajor(line.lineTotalMinor)
            out.add(formatFixedColumnRow(label, amt, w))
        }
        out.add(sep)
        out.add(formatFixedColumnRow("Subtotal", formatAmountMajor(receipt.subtotalMinor), w))
        out.add(formatFixedColumnRow("Tax", formatAmountMajor(receipt.taxTotalMinor), w))
        out.add(formatFixedColumnRow("TOTAL (INR)", formatAmountMajor(receipt.grandTotalMinor), w))
        out.add(formatFixedColumnRow("Paid", receipt.tenderSummary, w))
        out.add(sep)
        out.add("Thank you! Visit Again.".take(w))
        return out
    }

    fun encodeReceiptEscPos(receipt: PrintableReceiptData, width: EscPosPaperWidth): ByteArray {
        val lines = formatReceiptTextLines(receipt, width)
        val buf = mutableListOf<Byte>()
        CMD_INIT.forEach { buf.add(it) }
        CMD_ALIGN_CENTER.forEach { buf.add(it) }
        CMD_BOLD_ON.forEach { buf.add(it) }
        lines.take(2).forEach { line ->
            line.toByteArray(StandardCharsets.US_ASCII).forEach { buf.add(it) }
            buf.add(0x0A)
        }
        CMD_BOLD_OFF.forEach { buf.add(it) }
        CMD_ALIGN_LEFT.forEach { buf.add(it) }
        lines.drop(2).forEach { line ->
            line.toByteArray(StandardCharsets.US_ASCII).forEach { buf.add(it) }
            buf.add(0x0A)
        }
        CMD_FEED_CUT.forEach { buf.add(it) }
        return buf.toByteArray()
    }

    fun encodeTestSlipEscPos(profile: EscPosPrinterProfile): ByteArray {
        val sample = PrintableReceiptData(
            outletName = "PINNACLE ${profile.paperWidth.mm}MM TEST",
            invoiceNumber = "TEST-PRINT-OK",
            issuedAtLabel = profile.transportMode.name.take(10),
            lines = listOf(
                ReceiptPrintLine("Sample Cutting Chai", 2, 4_000),
                ReceiptPrintLine("Bun Maska", 1, 3_500)
            ),
            subtotalMinor = 7_143,
            taxTotalMinor = 357,
            grandTotalMinor = 7_500,
            tenderSummary = "CASH"
        )
        return encodeReceiptEscPos(sample, profile.paperWidth)
    }
}

/**
 * Android Bluetooth Classic (RFCOMM SPP) + BLE GATT ESC/POS hardware bridge with auto-reconnect.
 */
class AndroidBluetoothEscPosTransport(private val context: Context) : EscPosByteTransport {
    private val sppUuid: UUID = UUID.fromString("00001101-0000-1000-8000-00805F9B34FB")

    @SuppressLint("MissingPermission")
    override suspend fun sendBytes(profile: EscPosPrinterProfile, payload: ByteArray): Result<Unit> = withContext(Dispatchers.IO) {
        try {
            val mgr = context.getSystemService(Context.BLUETOOTH_SERVICE) as? BluetoothManager
            val adapter: BluetoothAdapter? = mgr?.adapter
            if (adapter == null || !adapter.isEnabled) {
                return@withContext Result.failure(IllegalStateException("BLUETOOTH_DISABLED_OR_UNAVAILABLE"))
            }
            val device: BluetoothDevice = adapter.getRemoteDevice(profile.address)
            when (profile.transportMode) {
                BluetoothTransportMode.CLASSIC_SPP -> sendOverClassicSpp(device, payload)
                BluetoothTransportMode.BLE_GATT -> sendOverBleGatt(device, payload)
            }
            Result.success(Unit)
        } catch (t: Throwable) {
            Result.failure(t)
        }
    }

    @SuppressLint("MissingPermission")
    private fun sendOverClassicSpp(device: BluetoothDevice, payload: ByteArray) {
        val socket = device.createRfcommSocketToServiceRecord(sppUuid)
        socket.use { s ->
            s.connect()
            val out = s.outputStream
            out.write(payload)
            out.flush()
        }
    }

    @SuppressLint("MissingPermission")
    private fun sendOverBleGatt(device: BluetoothDevice, payload: ByteArray) {
        val latch = CountDownLatch(1)
        var writeError: Throwable? = null

        val gatt = device.connectGatt(
            context,
            false,
            object : BluetoothGattCallback() {
                override fun onConnectionStateChange(g: BluetoothGatt, status: Int, newState: Int) {
                    if (newState == BluetoothProfile.STATE_CONNECTED) {
                        g.discoverServices()
                    } else if (status != BluetoothGatt.GATT_SUCCESS || newState == BluetoothProfile.STATE_DISCONNECTED) {
                        writeError = IOException("BLE GATT connection status=$status state=$newState")
                        latch.countDown()
                    }
                }

                @Suppress("DEPRECATION")
                override fun onServicesDiscovered(g: BluetoothGatt, status: Int) {
                    val writableChar = g.services
                        .flatMap { it.characteristics }
                        .firstOrNull { ch ->
                            (ch.properties and (BluetoothGattCharacteristic.PROPERTY_WRITE or BluetoothGattCharacteristic.PROPERTY_WRITE_NO_RESPONSE)) != 0
                        }
                    if (writableChar == null) {
                        writeError = IOException("BLE_NO_WRITABLE_ESCPOS_CHARACTERISTIC")
                        latch.countDown()
                        return
                    }
                    try {
                        var offset = 0
                        val chunkSize = 20
                        while (offset < payload.size) {
                            val end = (offset + chunkSize).coerceAtMost(payload.size)
                            val slice = payload.copyOfRange(offset, end)
                            writableChar.value = slice
                            if (!g.writeCharacteristic(writableChar)) {
                                throw IOException("BLE writeCharacteristic returned false at offset $offset")
                            }
                            offset = end
                            Thread.sleep(15)
                        }
                    } catch (t: Throwable) {
                        writeError = t
                    } finally {
                        g.disconnect()
                        latch.countDown()
                    }
                }
            },
            BluetoothDevice.TRANSPORT_LE
        )

        val completed = latch.await(12, TimeUnit.SECONDS)
        gatt?.close()
        if (!completed) throw IOException("BLE_PRINT_TIMEOUT")
        writeError?.let { throw it }
    }
}

class EscPosPrinterService(
    private val transport: EscPosByteTransport,
    private val maxReconnectAttempts: Int = 3
) {
    suspend fun printWithAutoReconnect(
        profile: EscPosPrinterProfile,
        payload: ByteArray
    ): PrinterPrintOutcome {
        var lastError = ""
        for (attempt in 1..maxReconnectAttempts) {
            val res = transport.sendBytes(profile, payload)
            if (res.isSuccess) {
                return PrinterPrintOutcome(
                    succeeded = true,
                    bytesWritten = payload.size,
                    attempts = attempt,
                    message = "Printed ${payload.size} bytes to ${profile.deviceName} (${profile.paperWidth.mm}mm) on attempt $attempt"
                )
            }
            lastError = res.exceptionOrNull()?.message ?: "Bluetooth write error"
            if (attempt < maxReconnectAttempts) delay(150)
        }
        return PrinterPrintOutcome(
            succeeded = false,
            bytesWritten = 0,
            attempts = maxReconnectAttempts,
            message = "Print failed after $maxReconnectAttempts reconnect attempts: $lastError"
        )
    }

    suspend fun runTestPrint(profile: EscPosPrinterProfile): PrinterPrintOutcome =
        printWithAutoReconnect(profile, EscPosReceiptFormatter.encodeTestSlipEscPos(profile))
}
