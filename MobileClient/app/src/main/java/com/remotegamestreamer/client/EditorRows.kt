package com.remotegamestreamer.client

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp

/*
 * Rows for the layout editor in the same phone style as Settings: rounded groups with a small
 * coloured heading, rows that open a sheet of choices from the bottom, and action rows with a
 * coloured icon tile. Stateless: the editor's state is the single source of the current values.
 */

/** The editor's card colour: its panel and the Xbox inputs card. */
internal val EditorPanelColor = Color(0xFF101922)
internal val EditorPanelEdge = Color(0xFF26384A)
/** Groups inside the panel: one step lighter than it. */
internal val EditorGroupColor = Color(0xFF192430)

/** A rounded group of rows with a small accent heading above it, as in Settings. */
@Composable
internal fun EditorGroup(title: String?, content: @Composable ColumnScope.() -> Unit) {
    Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        if (title != null) {
            Text(title, style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.primary,
                fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(start = 14.dp))
        }
        Card(
            Modifier.fillMaxWidth(),
            colors = CardDefaults.cardColors(containerColor = EditorGroupColor),
            shape = RoundedCornerShape(20.dp),
        ) {
            Column(Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 10.dp), verticalArrangement = Arrangement.spacedBy(8.dp), content = content)
        }
    }
}

@Composable
internal fun EditorCaption(text: String) =
    Text(text, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)

/** A label and its value (read only). */
@Composable
internal fun InfoRow(label: String, value: String) {
    Column(Modifier.fillMaxWidth().heightIn(min = 52.dp).padding(vertical = 4.dp), verticalArrangement = Arrangement.Center) {
        Text(label, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        Text(value, style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.Medium)
    }
}

@Composable
internal fun RowChevron(color: Color = MaterialTheme.colorScheme.onSurfaceVariant) {
    Canvas(Modifier.size(14.dp)) {
        val sw = 2.dp.toPx()
        drawLine(color, Offset(size.width * .35f, size.height * .15f), Offset(size.width * .7f, size.height * .5f), sw, StrokeCap.Round)
        drawLine(color, Offset(size.width * .7f, size.height * .5f), Offset(size.width * .35f, size.height * .85f), sw, StrokeCap.Round)
    }
}

/**
 * A choice: the label with the current value in the accent colour, and a chevron. Tapping it
 * opens a sheet from the bottom with every option as a radio row.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun SheetChoiceRow(label: String, options: List<String>, selected: Int, enabled: Boolean = true, onSelect: (Int) -> Unit) {
    var open by remember { mutableStateOf(false) }
    val current = options.getOrNull(selected.coerceIn(0, (options.size - 1).coerceAtLeast(0))) ?: "None"
    Row(
        Modifier.fillMaxWidth().heightIn(min = 56.dp).clip(RoundedCornerShape(12.dp))
            .clickable(enabled = enabled && options.isNotEmpty()) { open = true }
            .graphicsLayer { alpha = if (enabled) 1f else .45f }
            .padding(vertical = 4.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(Modifier.weight(1f).padding(end = 12.dp)) {
            Text(label, style = MaterialTheme.typography.bodyLarge)
            Text(current, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.primary, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        RowChevron()
    }
    if (open) {
        ModalBottomSheet(onDismissRequest = { open = false }, containerColor = MaterialTheme.colorScheme.surface) {
            Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(start = 8.dp, end = 8.dp, bottom = 24.dp)) {
                Text(label, style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(start = 16.dp, bottom = 8.dp))
                options.forEachIndexed { index, option ->
                    val pick = { open = false; if (index != selected) onSelect(index) }
                    Row(
                        Modifier.fillMaxWidth().heightIn(min = 56.dp).clip(RoundedCornerShape(14.dp)).clickable(onClick = pick).padding(horizontal = 8.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        RadioButton(selected = index == selected, onClick = pick)
                        Text(option, style = MaterialTheme.typography.bodyLarge, modifier = Modifier.padding(start = 8.dp),
                            fontWeight = if (index == selected) FontWeight.SemiBold else FontWeight.Normal)
                    }
                }
            }
        }
    }
}

/** Icons drawn in code for the editor's action rows (the app has no icon library). */
internal enum class EditorGlyph(val tint: Color) {
    ADD(Color(0xFF2E8B6A)), PRESET(Color(0xFF6A3FA0)), UPLOAD(Color(0xFF3456C8)), CLEAR(Color(0xFF55606E)),
    SHOW(Color(0xFF1F6F8B)), HIDE(Color(0xFF55606E)), RESET(Color(0xFFB0476B)), CHECKLIST(Color(0xFF3456C8)),
    RENAME(Color(0xFFC07A2C)), DELETE(Color(0xFFB3261E)),
    ACCOUNT(Color(0xFF0E8FA0)), IMPORT(Color(0xFF2E8B6A)), SYNC(Color(0xFF1F6F8B)), SIGN_OUT(Color(0xFF55606E)),
}

/** An action: a coloured icon tile, a title and a short line on what it does. */
@Composable
internal fun ActionRow(
    glyph: EditorGlyph,
    title: String,
    summary: String? = null,
    enabled: Boolean = true,
    destructive: Boolean = false,
    chevron: Boolean = true,
    trailing: (@Composable () -> Unit)? = null,
    onClick: () -> Unit,
) {
    Row(
        Modifier.fillMaxWidth().heightIn(min = 60.dp).clip(RoundedCornerShape(14.dp))
            .clickable(enabled = enabled, onClick = onClick)
            .graphicsLayer { alpha = if (enabled) 1f else .45f }
            .padding(vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(Modifier.size(38.dp).clip(RoundedCornerShape(11.dp)).background(glyph.tint), contentAlignment = Alignment.Center) {
            EditorGlyphIcon(glyph)
        }
        Column(Modifier.weight(1f).padding(horizontal = 14.dp)) {
            Text(title, style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis,
                color = if (destructive) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurface)
            if (summary != null) {
                Text(summary, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 2, overflow = TextOverflow.Ellipsis)
            }
        }
        when {
            trailing != null -> trailing()
            chevron -> RowChevron()
        }
    }
}

@Composable
internal fun EditorGlyphIcon(glyph: EditorGlyph, color: Color = Color.White) {
    Canvas(Modifier.size(20.dp)) {
        val w = size.width
        val sw = 2.dp.toPx()
        val st = Stroke(sw, cap = StrokeCap.Round, join = StrokeJoin.Round)
        fun line(x1: Float, y1: Float, x2: Float, y2: Float) = drawLine(color, Offset(w * x1, w * y1), Offset(w * x2, w * y2), sw, StrokeCap.Round)
        when (glyph) {
            EditorGlyph.ADD -> { line(.5f, .15f, .5f, .85f); line(.15f, .5f, .85f, .5f) }
            EditorGlyph.PRESET -> {
                val g = w * .1f
                val c = (w - g) / 2
                for ((x, y) in listOf(0f to 0f, c + g to 0f, 0f to c + g, c + g to c + g)) {
                    drawRoundRect(color, Offset(x, y), Size(c, c), CornerRadius(w * .08f), style = st)
                }
            }
            EditorGlyph.UPLOAD -> {
                line(.5f, .12f, .5f, .66f); line(.28f, .34f, .5f, .12f); line(.72f, .34f, .5f, .12f)
                line(.14f, .7f, .14f, .88f); line(.14f, .88f, .86f, .88f); line(.86f, .88f, .86f, .7f)
            }
            EditorGlyph.CLEAR -> { line(.22f, .22f, .78f, .78f); line(.78f, .22f, .22f, .78f) }
            EditorGlyph.SHOW, EditorGlyph.HIDE -> {
                val eye = Path().apply {
                    moveTo(w * .06f, w * .5f)
                    quadraticTo(w * .5f, w * .04f, w * .94f, w * .5f)
                    quadraticTo(w * .5f, w * .96f, w * .06f, w * .5f)
                    close()
                }
                drawPath(eye, color, style = st)
                drawCircle(color, w * .12f, Offset(w * .5f, w * .5f))
                if (glyph == EditorGlyph.HIDE) line(.14f, .88f, .86f, .12f)
            }
            EditorGlyph.ACCOUNT -> {
                drawCircle(color, w * .18f, Offset(w * .5f, w * .32f), style = st)
                drawArc(color, 200f, 140f, false, Offset(w * .16f, w * .58f), Size(w * .68f, w * .6f), style = st)
            }
            EditorGlyph.IMPORT -> {
                line(.5f, .1f, .5f, .64f); line(.28f, .42f, .5f, .64f); line(.72f, .42f, .5f, .64f)
                line(.14f, .7f, .14f, .88f); line(.14f, .88f, .86f, .88f); line(.86f, .88f, .86f, .7f)
            }
            EditorGlyph.SIGN_OUT -> {
                line(.42f, .14f, .14f, .14f); line(.14f, .14f, .14f, .86f); line(.14f, .86f, .42f, .86f)
                line(.4f, .5f, .9f, .5f); line(.72f, .32f, .9f, .5f); line(.72f, .68f, .9f, .5f)
            }
            EditorGlyph.RESET, EditorGlyph.SYNC -> {
                drawArc(color, -60f, 300f, false, Offset(w * .14f, w * .14f), Size(w * .72f, w * .72f), style = st)
                line(.68f, .08f, .76f, .22f); line(.76f, .22f, .6f, .28f)
            }
            EditorGlyph.CHECKLIST -> {
                for (y in listOf(.22f, .5f, .78f)) {
                    line(.1f, y, .2f, y + .08f); line(.2f, y + .08f, .32f, y - .08f)
                    line(.44f, y, .9f, y)
                }
            }
            EditorGlyph.RENAME -> {
                val pen = Path().apply {
                    moveTo(w * .18f, w * .82f); lineTo(w * .22f, w * .64f); lineTo(w * .66f, w * .2f)
                    lineTo(w * .8f, w * .34f); lineTo(w * .36f, w * .78f); close()
                }
                drawPath(pen, color, style = st)
                line(.18f, .9f, .84f, .9f)
            }
            EditorGlyph.DELETE -> {
                line(.14f, .24f, .86f, .24f); line(.38f, .1f, .62f, .1f)
                val body = Path().apply { moveTo(w * .22f, w * .3f); lineTo(w * .28f, w * .9f); lineTo(w * .72f, w * .9f); lineTo(w * .78f, w * .3f) }
                drawPath(body, color, style = st)
            }
        }
    }
}
