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

package com.pinnacle.core.ui

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

object PinnacleColors {
    val ObsidianSlate = Color(0xFF0F172A)
    val MidnightNavy = Color(0xFF1E293B)
    val DeepAbyss = Color(0xFF090E1A)
    val WarmGold = Color(0xFFD4AF37)
    val ChampagneGold = Color(0xFFF3D37A)
    val CrispIvory = Color(0xFFF8FAFC)
    val MutedSlate = Color(0xFF94A3B8)
    val OnTimeGreen = Color(0xFF22C55E)
    val WarningAmber = Color(0xFFF59E0B)
    val BreachRed = Color(0xFFEF4444)
}

const val MIN_TOUCH_TARGET_DP = 48

enum class SlaShape {
    CIRCLE,
    TRIANGLE,
    DIAMOND
}

data class AccessibleSlaStatus(
    val color: Color,
    val shape: SlaShape,
    val label: String
)

object AccessibleSlaFormatter {
    fun format(elapsedSeconds: Long, targetSeconds: Int): AccessibleSlaStatus {
        val safeTarget = targetSeconds.coerceAtLeast(60)
        val mins = (elapsedSeconds / 60L).coerceAtLeast(0L)
        return when {
            elapsedSeconds >= safeTarget -> AccessibleSlaStatus(
                PinnacleColors.BreachRed,
                SlaShape.DIAMOND,
                "OVERDUE (${mins}m)"
            )
            elapsedSeconds >= (safeTarget * 3L) / 4L -> AccessibleSlaStatus(
                PinnacleColors.WarningAmber,
                SlaShape.TRIANGLE,
                "WARN (${mins}m)"
            )
            else -> AccessibleSlaStatus(
                PinnacleColors.OnTimeGreen,
                SlaShape.CIRCLE,
                "ON TIME (${mins}m)"
            )
        }
    }
}

private val PinnacleDarkScheme = darkColorScheme(
    primary = PinnacleColors.WarmGold,
    onPrimary = PinnacleColors.ObsidianSlate,
    secondary = PinnacleColors.ChampagneGold,
    background = PinnacleColors.ObsidianSlate,
    onBackground = PinnacleColors.CrispIvory,
    surface = PinnacleColors.MidnightNavy,
    onSurface = PinnacleColors.CrispIvory
)

private val PinnacleLightScheme = lightColorScheme(
    primary = Color(0xFFD97706),
    onPrimary = Color.White,
    secondary = Color(0xFF059669),
    background = Color(0xFFF3F6FB),
    onBackground = Color(0xFF0F172A),
    surface = Color.White,
    onSurface = Color(0xFF0F172A)
)

@Composable
fun PinnacleTheme(darkTheme: Boolean = true, content: @Composable () -> Unit) {
    MaterialTheme(
        colorScheme = if (darkTheme) PinnacleDarkScheme else PinnacleLightScheme,
        content = content
    )
}

@Composable
fun PinnacleBrandHeader(
    appTitle: String,
    subtitle: String,
    modifier: Modifier = Modifier
) {
    Row(
        modifier = modifier
            .fillMaxWidth()
            .background(PinnacleColors.MidnightNavy, RoundedCornerShape(12.dp))
            .padding(horizontal = 16.dp, vertical = 12.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Image(
            painter = painterResource(id = R.drawable.ic_pinnacle_foreground),
            contentDescription = "PINNACLE Brand Emblem",
            modifier = Modifier.size(40.dp)
        )
        Spacer(modifier = Modifier.width(12.dp))
        androidx.compose.foundation.layout.Column {
            Text(
                text = appTitle,
                color = PinnacleColors.WarmGold,
                fontWeight = FontWeight.Bold,
                fontSize = 18.sp
            )
            Text(
                text = subtitle,
                color = PinnacleColors.MutedSlate,
                fontSize = 12.sp
            )
        }
    }
}

@Composable
fun PinnacleSlaBadge(status: AccessibleSlaStatus, modifier: Modifier = Modifier) {
    Surface(
        modifier = modifier,
        shape = RoundedCornerShape(8.dp),
        color = status.color.copy(alpha = 0.16f)
    ) {
        Row(
            modifier = Modifier.padding(horizontal = 10.dp, vertical = 6.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(6.dp)
        ) {
            Canvas(modifier = Modifier.size(12.dp)) {
                when (status.shape) {
                    SlaShape.CIRCLE -> drawCircle(color = status.color)
                    SlaShape.TRIANGLE -> {
                        val path = Path().apply {
                            moveTo(size.width / 2f, 0f)
                            lineTo(size.width, size.height)
                            lineTo(0f, size.height)
                            close()
                        }
                        drawPath(path, color = status.color)
                    }
                    SlaShape.DIAMOND -> {
                        val path = Path().apply {
                            moveTo(size.width / 2f, 0f)
                            lineTo(size.width, size.height / 2f)
                            lineTo(size.width / 2f, size.height)
                            lineTo(0f, size.height / 2f)
                            close()
                        }
                        drawPath(path, color = status.color)
                    }
                }
            }
            Text(
                text = status.label,
                color = status.color,
                fontWeight = FontWeight.Bold,
                fontSize = 12.sp
            )
        }
    }
}
