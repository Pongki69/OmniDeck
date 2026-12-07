package com.remotegamestreamer.client

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.ui.Alignment
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.sp
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp
import com.remotegamestreamer.client.decoder.VideoRenderSurface
import com.remotegamestreamer.client.net.Protocol

/** A new name for a saved PC; the name the PC gives itself no longer replaces it. */
@Composable
internal fun RenameDialog(current: String, onDismiss: () -> Unit, onSave: (String) -> Unit) {
    var name by remember { mutableStateOf(current) }
    val trimmed = name.trim()
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Rename PC") },
        text = {
            OutlinedTextField(
                name, { name = it.take(40) }, Modifier.fillMaxWidth(), label = { Text("Name") }, singleLine = true,
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done),
            )
        },
        confirmButton = { TextButton(onClick = { onSave(trimmed) }, enabled = trimmed.isNotEmpty()) { Text("Save") } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Cancel") } },
    )
}

private const val DEFAULT = "Same as Settings"
private val PROFILE_FPS = listOf(30, 60, 90, 120, 144, 165, 240)
private val PROFILE_BITRATES = listOf(5, 10, 15, 20, 30, 40, 50, 80, 100, 150, 200, 300, 500, 1000)

/** How many settings this profile sets for itself (a custom resolution counts once). */
private fun PcProfile.ownCount() = listOf(maxHeight ?: customHeight, fps, bitrateMbps, videoCodec, streamingMode, layoutPreset, phoneOverlay, pcOverlay).count { it != null }

/**
 * Settings for one PC only, in a sheet from the bottom like the rest of the phone app: each row is either
 * "Same as Settings" (in grey) or a value of its own (in the accent), used whenever this phone streams from
 * that PC (over the phone's own Settings). Save and Reset stay at the bottom, in reach of a thumb.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun PcProfileDialog(settings: AppSettings, pc: SavedPc, onDismiss: () -> Unit, onSave: (PcProfile) -> Unit) {
    var p by remember { mutableStateOf(pc.profile ?: PcProfile()) }
    var customOpen by remember { mutableStateOf(false) }
    val codecs = remember { runCatching { VideoRenderSurface.decodableCodecs() }.getOrDefault(setOf(Protocol.VIDEO_H264)) }
    val sheet = rememberModalBottomSheetState(skipPartiallyExpanded = true)
    val colors = MaterialTheme.colorScheme

    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = sheet, containerColor = colors.background,
        shape = RoundedCornerShape(topStart = 28.dp, topEnd = 28.dp)) {
        Column(Modifier.fillMaxWidth().navigationBarsPadding()) {
            // Header: what this is, for which PC, and how much of it is its own.
            Row(Modifier.fillMaxWidth().padding(start = 20.dp, end = 20.dp, bottom = 12.dp), verticalAlignment = Alignment.CenterVertically) {
                Box(Modifier.size(48.dp).clip(RoundedCornerShape(14.dp)).background(colors.primary.copy(alpha = .16f)), contentAlignment = Alignment.Center) {
                    Text(pc.name.take(1).uppercase(), color = colors.primary, fontWeight = FontWeight.Bold, fontSize = 20.sp)
                }
                Column(Modifier.weight(1f).padding(start = 14.dp)) {
                    Text("Stream profile", style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.SemiBold)
                    Text(pc.name, style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
                val own = p.ownCount()
                Text(
                    if (own == 0) "Follows Settings" else "$own custom",
                    style = MaterialTheme.typography.labelMedium, fontWeight = FontWeight.SemiBold,
                    color = if (own == 0) colors.onSurfaceVariant else colors.primary,
                    modifier = Modifier.clip(RoundedCornerShape(20.dp))
                        .background(if (own == 0) colors.surfaceVariant else colors.primary.copy(alpha = .16f))
                        .padding(horizontal = 12.dp, vertical = 6.dp),
                )
            }

            Column(
                Modifier.weight(1f, fill = false).verticalScroll(rememberScrollState()).padding(horizontal = 16.dp),
                verticalArrangement = Arrangement.spacedBy(16.dp),
            ) {
                Text("Used only when this phone streams from ${pc.name}. Anything in grey follows the phone's Settings.",
                    style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant, modifier = Modifier.padding(horizontal = 8.dp))

                Group("Video", Modifier.fillMaxWidth()) {
                    val resolutions = AppSettings.RESOLUTIONS
                    val hasCustom = p.customWidth != null && p.customHeight != null
                    val resolutionOptions = listOf(DEFAULT) + resolutions.map { "${it}p" } +
                        (if (hasCustom) "Custom · ${p.customWidth}×${p.customHeight}" else "Custom…")
                    val resolutionIndex = when {
                        hasCustom -> resolutionOptions.lastIndex
                        p.maxHeight != null -> 1 + resolutions.indexOf(p.maxHeight).coerceAtLeast(0)
                        else -> 0
                    }
                    ChoiceRow("Resolution", resolutionOptions, resolutionIndex, muted = resolutionIndex == 0) {
                        p = when (it) {
                            0 -> p.copy(maxHeight = null, customWidth = null, customHeight = null)
                            resolutionOptions.lastIndex -> { customOpen = true; p }
                            else -> p.copy(maxHeight = resolutions[it - 1], customWidth = null, customHeight = null)
                        }
                    }
                    ChoiceRow("Frame rate", listOf(DEFAULT) + PROFILE_FPS.map { "$it FPS" },
                        p.fps?.let { 1 + PROFILE_FPS.indexOf(it).coerceAtLeast(0) } ?: 0, muted = p.fps == null) {
                        p = p.copy(fps = if (it == 0) null else PROFILE_FPS[it - 1])
                    }
                    ChoiceRow("Bitrate", listOf(DEFAULT) + PROFILE_BITRATES.map(::bitrateText),
                        p.bitrateMbps?.let { 1 + PROFILE_BITRATES.indexOf(it).coerceAtLeast(0) } ?: 0, muted = p.bitrateMbps == null) {
                        p = p.copy(bitrateMbps = if (it == 0) null else PROFILE_BITRATES[it - 1])
                    }
                    val codecChoices = CODEC_CHOICES.filter { it.first in codecs }
                    ChoiceRow("Video codec", listOf(DEFAULT) + codecChoices.map { it.second },
                        p.videoCodec?.let { c -> 1 + codecChoices.indexOfFirst { it.first == c }.coerceAtLeast(0) } ?: 0, muted = p.videoCodec == null) {
                        p = p.copy(videoCodec = if (it == 0) null else codecChoices[it - 1].first)
                    }
                    val modes = listOf(Protocol.PROFILE_ULTRA_LOW, Protocol.PROFILE_BALANCED, Protocol.PROFILE_HIGH_QUALITY)
                    ChoiceRow("Streaming mode", listOf(DEFAULT, "Ultra-low", "Balanced", "Quality"),
                        p.streamingMode?.let { 1 + modes.indexOf(it).coerceAtLeast(0) } ?: 0, muted = p.streamingMode == null) {
                        p = p.copy(streamingMode = if (it == 0) null else modes[it - 1])
                    }
                }

                Group("Controls", Modifier.fillMaxWidth()) {
                    val presets = settings.savedHudPresetNames()
                    val layoutIndex = p.layoutPreset?.let { 1 + presets.indexOf(it) }?.takeIf { it > 0 } ?: 0
                    ChoiceRow("Controller layout", listOf("Current layout") + presets, layoutIndex, muted = layoutIndex == 0) {
                        p = p.copy(layoutPreset = if (it == 0) null else presets[it - 1])
                    }
                    if (presets.isEmpty()) Caption("Save a layout as a preset in the layout editor to pick it here.")
                }

                Group("Overlays", Modifier.fillMaxWidth()) {
                    val triState = listOf(DEFAULT, "On", "Off")
                    fun triIndex(v: Boolean?) = when (v) { null -> 0; true -> 1; false -> 2 }
                    fun triValue(i: Int): Boolean? = when (i) { 1 -> true; 2 -> false; else -> null }
                    ChoiceRow("Phone performance overlay", triState, triIndex(p.phoneOverlay), muted = p.phoneOverlay == null) { p = p.copy(phoneOverlay = triValue(it)) }
                    ChoiceRow("PC performance overlay", triState, triIndex(p.pcOverlay), muted = p.pcOverlay == null) { p = p.copy(pcOverlay = triValue(it)) }
                }
                Spacer(Modifier.height(4.dp))
            }

            // Always in reach, whatever is scrolled.
            Row(Modifier.fillMaxWidth().padding(start = 16.dp, end = 16.dp, top = 12.dp, bottom = 16.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                OutlinedButton(onClick = { p = PcProfile() }, enabled = !p.isEmpty, modifier = Modifier.weight(1f).heightIn(min = 52.dp),
                    shape = RoundedCornerShape(16.dp)) { Text("Reset all") }
                Button(onClick = { onSave(p) }, modifier = Modifier.weight(1.4f).heightIn(min = 52.dp), shape = RoundedCornerShape(16.dp)) {
                    Text("Save", fontWeight = FontWeight.SemiBold)
                }
            }
        }
    }
    if (customOpen) CustomResolutionDialog(p.customWidth ?: 0, p.customHeight ?: 0, onDismiss = { customOpen = false }) { w, h ->
        p = p.copy(maxHeight = null, customWidth = w, customHeight = h)
        customOpen = false
    }
}
