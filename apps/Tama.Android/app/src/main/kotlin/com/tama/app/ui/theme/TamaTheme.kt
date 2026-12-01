package com.tama.app.ui.theme

import android.app.Activity
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.sp
import androidx.core.view.WindowCompat

/**
 * Tama 视觉系统色彩令牌（严格对齐 src/Tama.Avalonia/Styles/Tama.axaml 的 Dark / Light 双套定义）。
 */
@Immutable
data class TamaColors(
    val bg: Color,
    val card: Color,
    val inset: Color,
    val field: Color,
    val secondaryBtn: Color,
    val border: Color,
    val hairline: Color,
    val separator: Color,
    val text: Color,
    val muted: Color,
    val accent: Color,
    val accentAlt: Color,
    val accentSoft: Color,
    val brandStart: Color,
    val brandEnd: Color,
    val danger: Color,
    val dangerSoft: Color,
    val warn: Color,
    val warnSoft: Color,
    val ok: Color,
    val okSoft: Color,
    val ambientStart: Color,
    val ambientMid: Color,
    val cardShadow: Color,
    val barShadow: Color,
    val brandShadow: Color,
    val isDark: Boolean
) {
    val brandBrush: Brush
        get() = Brush.linearGradient(colors = listOf(brandStart, brandEnd))

    companion object {
        val Dark = TamaColors(
            bg = Color(0xFF0D0E14),
            card = Color(0xFF161822),
            inset = Color(0xFF1B1E2B),
            field = Color(0xFF1E2130),
            secondaryBtn = Color(0xFF262B3E),
            border = Color(0xFF242838),
            hairline = Color(0x18FFFFFF),
            separator = Color(0x16FFFFFF),
            text = Color(0xFFF1F2F7),
            muted = Color(0xFF9498AD),
            accent = Color(0xFF6E72FF),
            accentAlt = Color(0xFF8184FF),
            accentSoft = Color(0x246366F1),
            brandStart = Color(0xFF6366F1),
            brandEnd = Color(0xFF8B5CF6),
            danger = Color(0xFFF87171),
            dangerSoft = Color(0x28F87171),
            warn = Color(0xFFFBBF24),
            warnSoft = Color(0x22FBBF24),
            ok = Color(0xFF34D399),
            okSoft = Color(0x2234D399),
            ambientStart = Color(0x2B5B5BD6),
            ambientMid = Color(0x127C3AED),
            cardShadow = Color(0x26000000),
            barShadow = Color(0x55000000),
            brandShadow = Color(0x4D6366F1),
            isDark = true
        )

        val Light = TamaColors(
            bg = Color(0xFFF4F5FA),
            card = Color(0xFFFFFFFF),
            inset = Color(0xFFF2F3F8),
            field = Color(0xFFECEEF5),
            secondaryBtn = Color(0xFFE5E8F3),
            border = Color(0xFFE4E6F0),
            hairline = Color(0x14101828),
            separator = Color(0x12101828),
            text = Color(0xFF141622),
            muted = Color(0xFF64687D),
            accent = Color(0xFF4F46E5),
            accentAlt = Color(0xFF6366F1),
            accentSoft = Color(0xFFECEEFF),
            brandStart = Color(0xFF4F46E5),
            brandEnd = Color(0xFF7C3AED),
            danger = Color(0xFFDC2626),
            dangerSoft = Color(0x18DC2626),
            warn = Color(0xFFB45309),
            warnSoft = Color(0x1AB45309),
            ok = Color(0xFF059669),
            okSoft = Color(0x1A059669),
            ambientStart = Color(0x1F6366F1),
            ambientMid = Color(0x0E8B5CF6),
            cardShadow = Color(0x0D101828),
            barShadow = Color(0x1A101828),
            brandShadow = Color(0x384F46E5),
            isDark = false
        )
    }
}

val LocalTamaColors = staticCompositionLocalOf { TamaColors.Dark }

@Composable
fun TamaTheme(
    themeMode: String = "system",
    content: @Composable () -> Unit
) {
    val systemDark = isSystemInDarkTheme()
    val useDark = when (themeMode) {
        "dark" -> true
        "light" -> false
        else -> systemDark
    }
    val colors = if (useDark) TamaColors.Dark else TamaColors.Light

    val view = LocalView.current
    if (!view.isInEditMode) {
        SideEffect {
            val window = (view.context as? Activity)?.window ?: return@SideEffect
            val controller = WindowCompat.getInsetsController(window, view)
            controller.isAppearanceLightStatusBars = !useDark
            controller.isAppearanceLightNavigationBars = !useDark
        }
    }

    val colorScheme = if (useDark) {
        darkColorScheme(
            primary = colors.accent,
            onPrimary = Color.White,
            primaryContainer = colors.accentSoft,
            onPrimaryContainer = colors.accent,
            secondary = colors.accentAlt,
            onSecondary = Color.White,
            secondaryContainer = colors.secondaryBtn,
            onSecondaryContainer = colors.text,
            error = colors.danger,
            onError = Color.White,
            errorContainer = colors.dangerSoft,
            onErrorContainer = colors.danger,
            background = colors.bg,
            onBackground = colors.text,
            surface = colors.card,
            onSurface = colors.text,
            surfaceVariant = colors.field,
            onSurfaceVariant = colors.muted,
            outline = colors.border,
            outlineVariant = colors.separator
        )
    } else {
        lightColorScheme(
            primary = colors.accent,
            onPrimary = Color.White,
            primaryContainer = colors.accentSoft,
            onPrimaryContainer = colors.accent,
            secondary = colors.accentAlt,
            onSecondary = Color.White,
            secondaryContainer = colors.secondaryBtn,
            onSecondaryContainer = colors.text,
            error = colors.danger,
            onError = Color.White,
            errorContainer = colors.dangerSoft,
            onErrorContainer = colors.danger,
            background = colors.bg,
            onBackground = colors.text,
            surface = colors.card,
            onSurface = colors.text,
            surfaceVariant = colors.field,
            onSurfaceVariant = colors.muted,
            outline = colors.border,
            outlineVariant = colors.separator
        )
    }

    val typography = Typography(
        headlineMedium = TextStyle(
            fontSize = 22.sp,
            fontWeight = FontWeight.Bold,
            letterSpacing = (-0.4).sp,
            color = colors.text
        ),
        titleMedium = TextStyle(
            fontSize = 15.sp,
            fontWeight = FontWeight.SemiBold,
            letterSpacing = (-0.15).sp,
            color = colors.text
        ),
        bodyMedium = TextStyle(
            fontSize = 14.sp,
            color = colors.text
        ),
        bodySmall = TextStyle(
            fontSize = 12.5.sp,
            color = colors.muted
        ),
        labelSmall = TextStyle(
            fontSize = 11.5.sp,
            fontWeight = FontWeight.Medium,
            letterSpacing = 0.25.sp,
            color = colors.muted
        )
    )

    CompositionLocalProvider(LocalTamaColors provides colors) {
        MaterialTheme(
            colorScheme = colorScheme,
            typography = typography,
            content = content
        )
    }
}
