package com.remotegamestreamer.client

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.drag
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import kotlin.math.roundToInt

/** A game in the colour picker: its colour now, the one it gets without a choice of its own, and whether it has one. */
data class ColorItem(val key: String, val name: String, val current: Color, val default: Color, val custom: Boolean)

private val QuickColors = listOf(
    0xFF5EE6B8, 0xFF338CED, 0xFFB48CFF, 0xFFFF6B9A, 0xFFE76624, 0xFFD28E05,
    0xFFF5E663, 0xFF9BE15D, 0xFF00A888, 0xFF00B050, 0xFFE5484D, 0xFFF2F4F8,
).map { Color(it) }

/**
 * The Stats chart's colours, one per game, like the PC app's: pick a game at the top, then drag in the colour
 * square and along the hue bar, tap a quick colour, or type a hex code. Nothing changes until Save.
 * [onSave] gets every game whose colour changed: its new colour, or null to go back to the default.
 */
@Composable
fun GameColorDialog(games: List<ColorItem>, initial: String?, onDismiss: () -> Unit, onSave: (Map<String, Color?>) -> Unit) {
    if (games.isEmpty()) return
    var selected by remember { mutableStateOf(games.firstOrNull { it.key == initial }?.key ?: games.first().key) }
    // Edits so far: a colour, or null for the default.
    val pending = remember { mutableStateMapOf<String, Color?>() }
    fun item(key: String) = games.first { it.key == key }
    fun edited(key: String): Color = if (pending.containsKey(key)) pending[key] ?: item(key).default else item(key).current

    var hue by remember { mutableFloatStateOf(0f) }
    var sat by remember { mutableFloatStateOf(0f) }
    var value by remember { mutableFloatStateOf(0f) }
    var hex by remember { mutableStateOf("") }

    fun load(c: Color) {
        val hsv = FloatArray(3)
        android.graphics.Color.colorToHSV(c.toArgb(), hsv)
        if (hsv[1] > 0f) hue = hsv[0] // a grey keeps the hue it had, so the bar doesn't jump
        sat = hsv[1]
        value = hsv[2]
        hex = AppSettings.formatHexColor(c.toArgb().toLong())
    }
    fun fromHsv() {
        val c = Color.hsv(hue, sat, value)
        pending[selected] = c
        hex = AppSettings.formatHexColor(c.toArgb().toLong())
    }
    LaunchedEffect(selected) { load(edited(selected)) }

    val current = Color.hsv(hue, sat, value)
    val muted = MaterialTheme.colorScheme.onSurfaceVariant
    val track = MaterialTheme.colorScheme.surfaceVariant

    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Surface(shape = RoundedCornerShape(28.dp), color = MaterialTheme.colorScheme.surface, tonalElevation = 6.dp,
            modifier = Modifier.padding(16.dp).fillMaxWidth()) {
            Column(Modifier.verticalScroll(rememberScrollState()).padding(22.dp)) {
                Text("Chart colours", style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.SemiBold)
                Text("Pick a game, then drag to choose its colour. The chart and the list use it.",
                    style = MaterialTheme.typography.bodySmall, color = muted, modifier = Modifier.padding(top = 4.dp, bottom = 14.dp))

                // The games, as chips with their colour.
                Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    games.forEach { g ->
                        val on = g.key == selected
                        Row(
                            Modifier.clip(CircleShape)
                                .background(if (on) MaterialTheme.colorScheme.primary.copy(alpha = .14f) else track)
                                .border(1.dp, if (on) MaterialTheme.colorScheme.primary else Color.Transparent, CircleShape)
                                .clickable { selected = g.key }
                                .padding(horizontal = 12.dp, vertical = 8.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Box(Modifier.size(12.dp).clip(CircleShape).background(edited(g.key)))
                            Text(g.name, style = MaterialTheme.typography.labelLarge, maxLines = 1, overflow = TextOverflow.Ellipsis,
                                modifier = Modifier.padding(start = 8.dp).widthIn(max = IntrinsicWidthCap))
                        }
                    }
                }

                // The square: the hue at full strength, washed toward white on the left and toward black at the bottom.
                var squareSize by remember { mutableStateOf(IntSize.Zero) }
                Box(Modifier.padding(top = 16.dp).fillMaxWidth().height(190.dp).onSizeChanged { squareSize = it }) {
                    Box(
                        Modifier.matchParentSize().clip(RoundedCornerShape(16.dp))
                            .background(Color.hsv(hue, 1f, 1f))
                            .background(Brush.horizontalGradient(listOf(Color.White, Color.White.copy(alpha = 0f))))
                            .background(Brush.verticalGradient(listOf(Color.Black.copy(alpha = 0f), Color.Black)))
                            .pointerInput(selected) {
                                fun at(p: Offset) {
                                    sat = (p.x / size.width).coerceIn(0f, 1f)
                                    value = 1f - (p.y / size.height).coerceIn(0f, 1f)
                                    fromHsv()
                                }
                                awaitEachGesture {
                                    val down = awaitFirstDown()
                                    at(down.position)
                                    drag(down.id) { change -> at(change.position); change.consume() }
                                }
                            },
                    )
                    Handle(current, Modifier.offset {
                        IntOffset((sat * squareSize.width).roundToInt() - 11.dp.roundToPx(), ((1f - value) * squareSize.height).roundToInt() - 11.dp.roundToPx())
                    })
                }

                // The hue bar.
                var hueWidth by remember { mutableStateOf(0) }
                Box(Modifier.padding(top = 16.dp).fillMaxWidth().height(26.dp).onSizeChanged { hueWidth = it.width }
                    .pointerInput(selected) {
                        fun at(p: Offset) {
                            hue = (p.x / size.width).coerceIn(0f, 0.9999f) * 360f
                            fromHsv()
                        }
                        awaitEachGesture {
                            val down = awaitFirstDown()
                            at(down.position)
                            drag(down.id) { change -> at(change.position); change.consume() }
                        }
                    }, contentAlignment = Alignment.CenterStart) {
                    Box(Modifier.fillMaxWidth().height(14.dp).clip(CircleShape)
                        .background(Brush.horizontalGradient((0..6).map { Color.hsv(it * 60f % 360f, 1f, 1f) })))
                    Handle(Color.hsv(hue, 1f, 1f), Modifier.offset { IntOffset((hue / 360f * hueWidth).roundToInt() - 11.dp.roundToPx(), 0) })
                }

                // Quick colours.
                Row(Modifier.padding(top = 16.dp).fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                    QuickColors.forEach { c ->
                        Box(Modifier.size(22.dp).clip(CircleShape).background(c)
                            .border(2.dp, Color.White.copy(alpha = .18f), CircleShape)
                            .clickable { pending[selected] = c; load(c) })
                    }
                }

                // Hex, and Current against New.
                Row(Modifier.padding(top = 16.dp).fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    OutlinedTextField(
                        value = hex,
                        onValueChange = { v ->
                            hex = v.take(7)
                            AppSettings.parseHexColor(hex)?.let { argb ->
                                val c = Color(argb)
                                pending[selected] = c
                                val hsv = FloatArray(3)
                                android.graphics.Color.colorToHSV(c.toArgb(), hsv)
                                if (hsv[1] > 0f) hue = hsv[0]
                                sat = hsv[1]
                                value = hsv[2]
                            }
                        },
                        singleLine = true,
                        isError = hex.isNotBlank() && AppSettings.parseHexColor(hex) == null,
                        label = { Text("Hex") },
                        modifier = Modifier.width(130.dp),
                    )
                    Spacer(Modifier.width(14.dp))
                    Column(Modifier.weight(1f)) {
                        Row(Modifier.fillMaxWidth().height(44.dp).clip(RoundedCornerShape(12.dp))) {
                            Box(Modifier.weight(1f).height(44.dp).background(item(selected).current))
                            Box(Modifier.weight(1f).height(44.dp).background(edited(selected)))
                        }
                        Row(Modifier.fillMaxWidth().padding(top = 4.dp)) {
                            Text("Current", style = MaterialTheme.typography.labelSmall, color = muted, modifier = Modifier.weight(1f), textAlign = androidx.compose.ui.text.style.TextAlign.Center)
                            Text("New", style = MaterialTheme.typography.labelSmall, fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f), textAlign = androidx.compose.ui.text.style.TextAlign.Center)
                        }
                    }
                }

                // How its bar will look in the list.
                Box(Modifier.padding(top = 14.dp).fillMaxWidth().height(6.dp).clip(CircleShape).background(track)) {
                    Box(Modifier.fillMaxWidth(.7f).height(6.dp).clip(CircleShape).background(edited(selected)))
                }

                Row(Modifier.padding(top = 18.dp).fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    val custom = if (pending.containsKey(selected)) pending[selected] != null else item(selected).custom
                    TextButton(onClick = { pending[selected] = null; load(item(selected).default) }, enabled = custom) { Text("Use the default") }
                    Spacer(Modifier.weight(1f))
                    TextButton(onClick = onDismiss) { Text("Cancel") }
                    Button(onClick = {
                        val changed = pending.filter { (key, c) -> val g = item(key); if (c != null) !g.custom || c != g.current else g.custom }
                        onDismiss()
                        if (changed.isNotEmpty()) onSave(changed)
                    }, modifier = Modifier.padding(start = 6.dp)) { Text("Save") }
                }
            }
        }
    }
}

/** Long game names stop growing here, so one doesn't take the whole row of chips. */
private val IntrinsicWidthCap = 140.dp

/** A white ring around the colour it points at, with a soft shadow so it shows on light and dark colours. */
@Composable
private fun Handle(color: Color, modifier: Modifier) {
    Box(modifier.size(22.dp).shadow(4.dp, CircleShape).clip(CircleShape).background(Color.White).padding(3.dp)) {
        Box(Modifier.matchParentSize().clip(CircleShape).background(color))
    }
}
