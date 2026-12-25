package com.barkbark.musicplayer.ui.theme

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color

object BarkBarkColors {
    val Background = Color(0xFF1A1A1A)
    val Surface = Color(0xFF262626)
    val SurfaceElevated = Color(0xFF2E2E2E)
    val Border = Color(0xFF3A3A3A)
    val BorderActive = Color(0xFF606060)
    val TextPrimary = Color(0xFFD8D8D8)
    val TextHeading = Color(0xFFF0F0F0)
    val TextMuted = Color(0xFF9A9A9A)
    val Accent = Color(0xFFC026D3)
    val AccentDim = Color(0xFF4A1254)
    val Success = Color(0xFF22C55E)
    val Warning = Color(0xFFF59E0B)
    val Error = Color(0xFFEF4444)
}

private val DarkScheme = darkColorScheme(
    primary = BarkBarkColors.Accent,
    onPrimary = Color.White,
    primaryContainer = BarkBarkColors.AccentDim,
    onPrimaryContainer = Color(0xFFF5D0FE),
    secondary = Color(0xFFD946EF),
    onSecondary = Color.White,
    background = BarkBarkColors.Background,
    onBackground = BarkBarkColors.TextPrimary,
    surface = BarkBarkColors.Surface,
    onSurface = BarkBarkColors.TextPrimary,
    surfaceVariant = BarkBarkColors.SurfaceElevated,
    onSurfaceVariant = BarkBarkColors.TextMuted,
    surfaceContainerLow = BarkBarkColors.Surface,
    surfaceContainer = BarkBarkColors.SurfaceElevated,
    surfaceContainerHigh = Color(0xFF333333),
    outline = BarkBarkColors.Border,
    outlineVariant = BarkBarkColors.Border,
    error = BarkBarkColors.Error,
)

@Composable
fun BarkBarkTheme(content: @Composable () -> Unit) {
    MaterialTheme(
        colorScheme = DarkScheme,
        content = content,
    )
}
