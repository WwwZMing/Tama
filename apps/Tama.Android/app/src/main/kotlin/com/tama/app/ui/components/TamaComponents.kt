package com.tama.app.ui.components

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.withTransform
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.OffsetMapping
import androidx.compose.ui.text.input.TransformedText
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.google.zxing.BarcodeFormat
import com.google.zxing.EncodeHintType
import com.google.zxing.qrcode.QRCodeWriter
import com.tama.app.ui.theme.LocalTamaColors
import kotlin.math.max
import kotlin.math.min

enum class TamaTone { Neutral, Accent, Ok, Warn, Danger }

private val CJK_PUNCT_TO_ASCII = mapOf(
    '。' to '.',
    '，' to ',',
    '、' to ',',
    '；' to ';',
    '：' to ':',
    '？' to '?',
    '！' to '!',
    '“' to '"',
    '”' to '"',
    '‘' to '\'',
    '’' to '\'',
    '（' to '(',
    '）' to ')',
    '【' to '[',
    '】' to ']',
    '《' to '<',
    '》' to '>',
    '￥' to '$',
    '\u3000' to ' '
)

fun isFullWidthOrCjkPunct(ch: Char): Boolean =
    ch in '\uFF01'..'\uFF5E' || ch in CJK_PUNCT_TO_ASCII

fun hasFullWidthChars(value: String): Boolean =
    value.any(::isFullWidthOrCjkPunct)

fun convertFullWidthToHalfWidth(value: String): String = buildString(value.length) {
    for (ch in value) {
        when {
            ch in '\uFF01'..'\uFF5E' -> append((ch.code - 0xFEE0).toChar())
            ch in CJK_PUNCT_TO_ASCII -> append(CJK_PUNCT_TO_ASCII[ch]!!)
            else -> append(ch)
        }
    }
}

/**
 * 凭据异常字符视觉显形（字符长度严格 1:1 不变，支持编辑框零光标偏移与详情展示）：
 *   · 首尾空白字符 -> 琥珀色底纹 + 「·」
 *   · 全角字符 / 中文标点（如 ！？＠＃（）） -> 醒目红色底纹 + 红色加粗
 */
fun highlightCredentialAnomalies(
    raw: String,
    warnColor: Color,
    warnSoftColor: Color,
    dangerColor: Color,
    dangerSoftColor: Color
): AnnotatedString {
    if (raw.isEmpty()) return AnnotatedString("")
    var lead = 0
    while (lead < raw.length && raw[lead].isWhitespace()) lead++
    var trail = raw.length
    while (trail > lead && raw[trail - 1].isWhitespace()) trail--

    val hasWs = lead > 0 || trail < raw.length
    val hasFw = hasFullWidthChars(raw)
    if (!hasWs && !hasFw) return AnnotatedString(raw)

    val wsStyle = SpanStyle(
        color = warnColor,
        background = warnSoftColor,
        fontWeight = FontWeight.Bold
    )
    val fwStyle = SpanStyle(
        color = dangerColor,
        background = dangerSoftColor,
        fontWeight = FontWeight.Bold
    )
    return buildAnnotatedString {
        for (i in raw.indices) {
            val ch = raw[i]
            val isBoundaryWs = i < lead || i >= trail
            when {
                isFullWidthOrCjkPunct(ch) -> {
                    pushStyle(fwStyle)
                    append(if (ch == '\u3000') '·' else ch)
                    pop()
                }
                isBoundaryWs -> {
                    pushStyle(wsStyle)
                    append('·')
                    pop()
                }
                else -> append(ch)
            }
        }
    }
}

class CredentialAnomalyVisualTransformation(
    private val warnColor: Color,
    private val warnSoftColor: Color,
    private val dangerColor: Color,
    private val dangerSoftColor: Color
) : VisualTransformation {
    override fun filter(text: AnnotatedString): TransformedText {
        val highlighted = highlightCredentialAnomalies(
            text.text,
            warnColor,
            warnSoftColor,
            dangerColor,
            dangerSoftColor
        )
        return TransformedText(highlighted, OffsetMapping.Identity)
    }
}

fun hasBoundaryWhitespace(value: String): Boolean =
    value.isNotEmpty() && (value.first().isWhitespace() || value.last().isWhitespace())

data class TamaNavTab(
    val label: String,
    val icon: ImageVector,
    val activeIcon: ImageVector
)

@Composable
fun TamaAmbientBackground(
    modifier: Modifier = Modifier,
    showGlow: Boolean = true,
    content: @Composable BoxScope.() -> Unit
) {
    val c = LocalTamaColors.current
    Box(modifier = modifier.fillMaxSize().background(c.bg)) {
        if (showGlow) {
            Canvas(modifier = Modifier.fillMaxSize()) {
                drawRect(
                    brush = Brush.linearGradient(
                        colorStops = arrayOf(
                            0.0f to c.ambientStart,
                            0.34f to c.ambientMid,
                            0.72f to c.bg.copy(alpha = 0f)
                        ),
                        start = Offset.Zero,
                        end = Offset(size.width * 0.85f, size.height)
                    )
                )
            }
        }
        content()
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
fun TamaCard(
    modifier: Modifier = Modifier,
    padding: PaddingValues = PaddingValues(16.dp),
    color: Color? = null,
    onClick: (() -> Unit)? = null,
    onLongClick: (() -> Unit)? = null,
    content: @Composable ColumnScope.() -> Unit
) {
    val c = LocalTamaColors.current
    val shape = RoundedCornerShape(16.dp)
    val baseMod = modifier
        .shadow(elevation = if (c.isDark) 4.dp else 2.dp, shape = shape, ambientColor = c.cardShadow, spotColor = c.cardShadow)
        .clip(shape)
        .background(color ?: c.card)
        .border(1.dp, c.hairline, shape)
        .let {
            when {
                onClick != null && onLongClick != null -> it.combinedClickable(onClick = onClick, onLongClick = onLongClick)
                onClick != null -> it.clickable(onClick = onClick)
                onLongClick != null -> it.combinedClickable(onClick = {}, onLongClick = onLongClick)
                else -> it
            }
        }
        .padding(padding)
    Column(modifier = baseMod, content = content)
}

@Composable
fun TamaInset(
    modifier: Modifier = Modifier,
    padding: PaddingValues = PaddingValues(14.dp),
    color: Color? = null,
    content: @Composable ColumnScope.() -> Unit
) {
    val c = LocalTamaColors.current
    Column(
        modifier = modifier
            .clip(RoundedCornerShape(12.dp))
            .background(color ?: c.inset)
            .padding(padding),
        content = content
    )
}

@Composable
fun TamaItemBadge(
    tone: TamaTone = TamaTone.Neutral,
    size: Dp = 36.dp,
    radius: Dp = 10.dp,
    content: @Composable BoxScope.() -> Unit
) {
    val c = LocalTamaColors.current
    val bg = when (tone) {
        TamaTone.Accent -> c.accentSoft
        TamaTone.Ok -> c.okSoft
        TamaTone.Warn -> c.warnSoft
        TamaTone.Danger -> c.dangerSoft
        TamaTone.Neutral -> c.field
    }
    Box(
        modifier = Modifier
            .size(size)
            .clip(RoundedCornerShape(radius))
            .background(bg),
        contentAlignment = Alignment.Center,
        content = content
    )
}

@Composable
fun TamaStatusPill(
    text: String,
    tone: TamaTone = TamaTone.Neutral,
    modifier: Modifier = Modifier
) {
    val c = LocalTamaColors.current
    val (bg, fg) = when (tone) {
        TamaTone.Ok -> c.okSoft to c.ok
        TamaTone.Warn -> c.warnSoft to c.warn
        TamaTone.Danger -> c.dangerSoft to c.danger
        TamaTone.Accent -> c.accentSoft to c.accent
        TamaTone.Neutral -> c.field to c.muted
    }
    Box(
        modifier = modifier
            .clip(CircleShape)
            .background(bg)
            .padding(horizontal = 9.dp, vertical = 3.5.dp)
    ) {
        Text(
            text = text,
            fontSize = 11.5.sp,
            fontWeight = FontWeight.SemiBold,
            color = fg,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis
        )
    }
}

@Composable
fun TamaSegmentedTabs(
    labels: List<String>,
    selectedIndex: Int,
    onChanged: (Int) -> Unit,
    modifier: Modifier = Modifier
) {
    val c = LocalTamaColors.current
    Row(
        modifier = modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(12.dp))
            .background(c.field)
            .padding(3.dp)
    ) {
        labels.forEachIndexed { idx, label ->
            val selected = idx == selectedIndex
            val bg by animateColorAsState(
                targetValue = if (selected) c.card else Color.Transparent,
                animationSpec = tween(160),
                label = "segBg"
            )
            Box(
                modifier = Modifier
                    .weight(1f)
                    .clip(RoundedCornerShape(9.dp))
                    .background(bg)
                    .clickable(
                        interactionSource = remember { MutableInteractionSource() },
                        indication = null
                    ) { onChanged(idx) }
                    .padding(vertical = 8.dp, horizontal = 4.dp),
                contentAlignment = Alignment.Center
            ) {
                Text(
                    text = label,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    fontSize = 12.5.sp,
                    fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Medium,
                    color = if (selected) c.text else c.muted
                )
            }
        }
    }
}

@Composable
fun TamaPrimaryButton(
    text: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    loading: Boolean = false,
    icon: ImageVector? = null
) {
    val c = LocalTamaColors.current
    Button(
        onClick = onClick,
        enabled = enabled && !loading,
        modifier = modifier.height(44.dp),
        shape = RoundedCornerShape(11.dp),
        colors = ButtonDefaults.buttonColors(
            containerColor = c.accent,
            contentColor = Color.White,
            disabledContainerColor = c.accent.copy(alpha = 0.45f),
            disabledContentColor = Color.White.copy(alpha = 0.7f)
        ),
        contentPadding = PaddingValues(horizontal = 16.dp, vertical = 0.dp)
    ) {
        if (loading) {
            CircularProgressIndicator(
                modifier = Modifier.size(16.dp),
                strokeWidth = 2.dp,
                color = Color.White
            )
            Spacer(Modifier.width(8.dp))
        } else if (icon != null) {
            Icon(icon, contentDescription = null, modifier = Modifier.size(18.dp))
            Spacer(Modifier.width(6.dp))
        }
        Text(text, fontSize = 14.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
    }
}

@Composable
fun TamaSecondaryButton(
    text: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    icon: ImageVector? = null
) {
    val c = LocalTamaColors.current
    Button(
        onClick = onClick,
        enabled = enabled,
        modifier = modifier.height(42.dp),
        shape = RoundedCornerShape(11.dp),
        colors = ButtonDefaults.buttonColors(
            containerColor = c.secondaryBtn,
            contentColor = c.text,
            disabledContainerColor = c.secondaryBtn.copy(alpha = 0.5f),
            disabledContentColor = c.muted
        ),
        elevation = ButtonDefaults.buttonElevation(0.dp, 0.dp, 0.dp),
        contentPadding = PaddingValues(horizontal = 14.dp, vertical = 0.dp)
    ) {
        if (icon != null) {
            Icon(icon, contentDescription = null, modifier = Modifier.size(17.dp))
            Spacer(Modifier.width(6.dp))
        }
        Text(text, fontSize = 13.5.sp, fontWeight = FontWeight.Medium, maxLines = 1)
    }
}

@Composable
fun TamaDangerButton(
    text: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    icon: ImageVector? = null
) {
    val c = LocalTamaColors.current
    Button(
        onClick = onClick,
        enabled = enabled,
        modifier = modifier.height(42.dp),
        shape = RoundedCornerShape(11.dp),
        colors = ButtonDefaults.buttonColors(
            containerColor = c.dangerSoft,
            contentColor = c.danger
        ),
        elevation = ButtonDefaults.buttonElevation(0.dp, 0.dp, 0.dp),
        contentPadding = PaddingValues(horizontal = 14.dp, vertical = 0.dp)
    ) {
        if (icon != null) {
            Icon(icon, contentDescription = null, modifier = Modifier.size(17.dp))
            Spacer(Modifier.width(6.dp))
        }
        Text(text, fontSize = 13.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
    }
}

@Composable
fun TamaTextField(
    value: String,
    onValueChange: (String) -> Unit,
    modifier: Modifier = Modifier,
    label: String? = null,
    placeholder: String? = null,
    singleLine: Boolean = true,
    minLines: Int = 1,
    maxLines: Int = if (singleLine) 1 else 6,
    monospace: Boolean = false,
    visualTransformation: VisualTransformation = VisualTransformation.None,
    keyboardOptions: KeyboardOptions = KeyboardOptions.Default,
    keyboardActions: KeyboardActions = KeyboardActions.Default,
    leadingIcon: (@Composable () -> Unit)? = null,
    trailingIcon: (@Composable () -> Unit)? = null
) {
    val c = LocalTamaColors.current
    OutlinedTextField(
        value = value,
        onValueChange = onValueChange,
        modifier = modifier.fillMaxWidth(),
        label = label?.let { { Text(it, fontSize = 12.5.sp) } },
        placeholder = placeholder?.let { { Text(it, fontSize = 13.5.sp, color = c.muted) } },
        singleLine = singleLine,
        minLines = minLines,
        maxLines = maxLines,
        textStyle = TextStyle(
            fontSize = 14.sp,
            color = c.text,
            fontFamily = if (monospace) FontFamily.Monospace else FontFamily.Default,
            letterSpacing = if (monospace) 0.25.sp else 0.sp
        ),
        visualTransformation = visualTransformation,
        keyboardOptions = keyboardOptions,
        keyboardActions = keyboardActions,
        leadingIcon = leadingIcon,
        trailingIcon = trailingIcon,
        shape = RoundedCornerShape(11.dp),
        colors = OutlinedTextFieldDefaults.colors(
            focusedContainerColor = c.field,
            unfocusedContainerColor = c.field,
            focusedBorderColor = c.accent,
            unfocusedBorderColor = c.hairline,
            cursorColor = c.accent,
            focusedLabelColor = c.accent,
            unfocusedLabelColor = c.muted,
            focusedTextColor = c.text,
            unfocusedTextColor = c.text
        )
    )
}

@Composable
fun TamaPageHeader(
    title: String,
    subtitle: String? = null,
    trailing: (@Composable () -> Unit)? = null
) {
    val c = LocalTamaColors.current
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 16.dp, vertical = 12.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = title,
                fontSize = 22.sp,
                fontWeight = FontWeight.Bold,
                letterSpacing = (-0.4).sp,
                color = c.text
            )
            if (!subtitle.isNullOrBlank()) {
                Spacer(Modifier.height(2.dp))
                Text(
                    text = subtitle,
                    fontSize = 12.5.sp,
                    color = c.muted,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }
        }
        if (trailing != null) {
            Spacer(Modifier.width(8.dp))
            trailing()
        }
    }
}

@Composable
fun TamaSectionTitle(title: String, modifier: Modifier = Modifier) {
    val c = LocalTamaColors.current
    Text(
        text = title,
        fontSize = 12.sp,
        fontWeight = FontWeight.SemiBold,
        letterSpacing = 0.4.sp,
        color = c.muted,
        modifier = modifier.padding(start = 4.dp, bottom = 6.dp, top = 4.dp)
    )
}

@Composable
fun TamaEmptyState(
    icon: ImageVector,
    title: String,
    subtitle: String,
    actionLabel: String? = null,
    onAction: (() -> Unit)? = null
) {
    val c = LocalTamaColors.current
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 24.dp, vertical = 48.dp),
        horizontalAlignment = Alignment.CenterHorizontally
    ) {
        TamaItemBadge(tone = TamaTone.Accent, size = 54.dp, radius = 16.dp) {
            Icon(icon, contentDescription = null, tint = c.accent, modifier = Modifier.size(28.dp))
        }
        Spacer(Modifier.height(14.dp))
        Text(title, fontSize = 16.sp, fontWeight = FontWeight.SemiBold, color = c.text)
        Spacer(Modifier.height(6.dp))
        Text(subtitle, fontSize = 13.sp, color = c.muted)
        if (actionLabel != null && onAction != null) {
            Spacer(Modifier.height(16.dp))
            TamaPrimaryButton(text = actionLabel, onClick = onAction)
        }
    }
}

/**
 * Tama 品牌矢量徽标（与 assets/brand/appicon.svg / BrandMark.axaml 100% 同一套坐标几何）。
 */
@Composable
fun TamaBrandMark(
    size: Dp = 24.dp,
    color: Color = Color.White,
    modifier: Modifier = Modifier
) {
    Canvas(modifier = modifier.size(size)) {
        val scale = min(this.size.width, this.size.height) / 372f
        val dx = (this.size.width - 372f * scale) / 2f
        val dy = (this.size.height - 372f * scale) / 2f
        withTransform({
            translate(dx, dy)
            scale(scale, scale, Offset.Zero)
        }) {
            val topLeft = Offset(186f - 161.5f, 186f - 161.5f)
            val arcSize = Size(323f, 323f)
            drawArc(
                color = color,
                startAngle = -32.8f,
                sweepAngle = 360f - (48f - 32.8f),
                useCenter = false,
                topLeft = topLeft,
                size = arcSize,
                style = Stroke(width = 32f, cap = StrokeCap.Round, join = StrokeJoin.Round)
            )
            val tPath = Path().apply {
                moveTo(294.2f, 66f)
                lineTo(261.4f, 66f)
                lineTo(261.4f, 183f)
            }
            drawPath(
                path = tPath,
                color = color,
                style = Stroke(width = 23f, cap = StrokeCap.Round, join = StrokeJoin.Round)
            )
            drawCircle(
                color = color,
                radius = 11f,
                center = Offset(186f, 335.75f)
            )
        }
    }
}

@Composable
fun TamaBrandBadge(
    size: Dp = 34.dp,
    radius: Dp = 10.dp,
    padding: Dp = 7.dp
) {
    val c = LocalTamaColors.current
    val shape = RoundedCornerShape(radius)
    Box(
        modifier = Modifier
            .size(size)
            .shadow(elevation = 10.dp, shape = shape, ambientColor = c.brandShadow, spotColor = c.brandShadow)
            .clip(shape)
            .background(c.brandBrush)
            .padding(padding),
        contentAlignment = Alignment.Center
    ) {
        TamaBrandMark(size = size - padding * 2, color = Color.White)
    }
}

/**
 * 12 点方向顺时针圆环进度控件（TOTP 倒计时环 / 安全卫士评分大圆环）。
 */
@Composable
fun TotpRing(
    progress: Float,
    ringColor: Color,
    trackColor: Color,
    size: Dp = 16.dp,
    strokeWidth: Dp? = null,
    modifier: Modifier = Modifier,
    content: (@Composable BoxScope.() -> Unit)? = null
) {
    val clamped = progress.coerceIn(0f, 1f)
    Box(modifier = modifier.size(size), contentAlignment = Alignment.Center) {
        Canvas(modifier = Modifier.fillMaxSize()) {
            val dim = min(this.size.width, this.size.height)
            if (dim <= 1f) return@Canvas
            val sw = strokeWidth?.toPx() ?: max(1.8.dp.toPx(), dim / 8f)
            val inset = sw / 2f
            val arcSize = Size(dim - sw, dim - sw)
            val topLeft = Offset((this.size.width - dim) / 2f + inset, (this.size.height - dim) / 2f + inset)

            drawCircle(
                color = trackColor,
                radius = (dim - sw) / 2f,
                style = Stroke(width = sw)
            )
            if (clamped > 0f) {
                if (clamped >= 0.999f) {
                    drawCircle(
                        color = ringColor,
                        radius = (dim - sw) / 2f,
                        style = Stroke(width = sw)
                    )
                } else {
                    drawArc(
                        color = ringColor,
                        startAngle = -90f,
                        sweepAngle = clamped * 360f,
                        useCenter = false,
                        topLeft = topLeft,
                        size = arcSize,
                        style = Stroke(width = sw, cap = StrokeCap.Round)
                    )
                }
            }
        }
        if (content != null) content()
    }
}

/**
 * 纯 Compose Canvas QR 码渲染（用于可信设备离线配对二维码）。
 */
@Composable
fun TamaQrCode(
    data: String,
    size: Dp = 196.dp,
    modifier: Modifier = Modifier
) {
    val matrix = remember(data) {
        runCatching {
            QRCodeWriter().encode(
                data,
                BarcodeFormat.QR_CODE,
                0,
                0,
                mapOf(EncodeHintType.MARGIN to 1)
            )
        }.getOrNull()
    }
    Box(
        modifier = modifier
            .size(size)
            .clip(RoundedCornerShape(14.dp))
            .background(Color.White)
            .padding(10.dp),
        contentAlignment = Alignment.Center
    ) {
        if (matrix != null) {
            Canvas(modifier = Modifier.fillMaxSize()) {
                val cellW = this.size.width / matrix.width
                val cellH = this.size.height / matrix.height
                for (y in 0 until matrix.height) {
                    for (x in 0 until matrix.width) {
                        if (matrix.get(x, y)) {
                            drawRect(
                                color = Color(0xFF11131D),
                                topLeft = Offset(x * cellW, y * cellH),
                                size = Size(cellW + 0.5f, cellH + 0.5f)
                            )
                        }
                    }
                }
            }
        }
    }
}

/**
 * 悬浮液态玻璃 6-Tab 底部胶囊（严格对齐 Avalonia / Flutter 版 6-Tab 悬浮胶囊视觉）。
 */
@Composable
fun LiquidGlassTabBar(
    tabs: List<TamaNavTab>,
    currentIndex: Int,
    onSelected: (Int) -> Unit,
    modifier: Modifier = Modifier
) {
    val c = LocalTamaColors.current
    val shape = RoundedCornerShape(26.dp)
    Box(
        modifier = modifier
            .fillMaxWidth()
            .navigationBarsPadding()
            .padding(start = 12.dp, end = 12.dp, bottom = 10.dp),
        contentAlignment = Alignment.Center
    ) {
        Box(
            modifier = Modifier
                .widthIn(max = 440.dp)
                .fillMaxWidth()
                .shadow(elevation = 16.dp, shape = shape, ambientColor = c.barShadow, spotColor = c.barShadow)
                .clip(shape)
        ) {
            Canvas(modifier = Modifier.matchParentSize()) {
                val r = 26.dp.toPx()
                val cr = CornerRadius(r, r)
                // 1. 水晶底色
                drawRoundRect(
                    brush = Brush.verticalGradient(
                        colors = if (c.isDark) {
                            listOf(Color(0xE8171B2A), Color(0xF211131D))
                        } else {
                            listOf(Color(0xEEFFFFFF), Color(0xE8F5F7FC))
                        }
                    ),
                    cornerRadius = cr
                )
                // 2. 顶部曲面天光
                drawRoundRect(
                    brush = Brush.verticalGradient(
                        colors = if (c.isDark) {
                            listOf(Color(0x1CFFFFFF), Color.Transparent)
                        } else {
                            listOf(Color(0x66FFFFFF), Color.Transparent)
                        },
                        endY = size.height * 0.5f
                    ),
                    cornerRadius = cr
                )
                // 3. 菲涅尔折光刃口
                val sw = 1.1.dp.toPx()
                drawRoundRect(
                    brush = Brush.linearGradient(
                        colors = if (c.isDark) {
                            listOf(Color(0x58C7D2FE), Color(0x1CFFFFFF), Color(0x3CA78BFA))
                        } else {
                            listOf(Color(0xDDFFFFFF), Color(0x28101828), Color(0x70818CF8))
                        }
                    ),
                    topLeft = Offset(sw / 2f, sw / 2f),
                    size = Size(size.width - sw, size.height - sw),
                    cornerRadius = cr,
                    style = Stroke(width = sw)
                )
            }

            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 6.dp, vertical = 6.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                tabs.forEachIndexed { idx, tab ->
                    val selected = idx == currentIndex
                    val fg by animateColorAsState(
                        targetValue = if (selected) c.accent else c.muted,
                        animationSpec = tween(160),
                        label = "tabFg"
                    )
                    val pillBg by animateColorAsState(
                        targetValue = if (selected) c.accentSoft else Color.Transparent,
                        animationSpec = tween(160),
                        label = "tabBg"
                    )
                    Column(
                        modifier = Modifier
                            .weight(1f)
                            .clip(RoundedCornerShape(20.dp))
                            .background(pillBg)
                            .clickable(
                                interactionSource = remember { MutableInteractionSource() },
                                indication = null
                            ) { onSelected(idx) }
                            .padding(vertical = 6.dp, horizontal = 2.dp),
                        horizontalAlignment = Alignment.CenterHorizontally,
                        verticalArrangement = Arrangement.Center
                    ) {
                        Icon(
                            imageVector = if (selected) tab.activeIcon else tab.icon,
                            contentDescription = tab.label,
                            tint = fg,
                            modifier = Modifier.size(20.dp)
                        )
                        Spacer(Modifier.height(3.dp))
                        Text(
                            text = tab.label,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            fontSize = 10.5.sp,
                            fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Medium,
                            color = fg
                        )
                    }
                }
            }
        }
    }
}
