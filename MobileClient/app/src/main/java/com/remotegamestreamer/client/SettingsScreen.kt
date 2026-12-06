package com.remotegamestreamer.client

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Slider
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.remotegamestreamer.client.net.Protocol

/**
 * Settings in four groups: video and stream speed, audio, display and controls, and app and
 * connection. Standard top app bar, which also keeps clear of the status bar.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SettingsScreen(
    settings: AppSettings,
    versionLabel: String,
    codecs: Set<Int>,
    onBack: () -> Unit,
    onEditLayout: () -> Unit,
    onCheckUpdates: () -> Unit,
) {
    // Bumped when several settings change at once, so every control re-reads its value.
    var revision by remember { mutableIntStateOf(0) }
    var confirmReset by remember { mutableStateOf(false) }

    Scaffold(
        containerColor = MaterialTheme.colorScheme.background,
        topBar = {
            TopAppBar(
                title = { Text("Settings", fontWeight = FontWeight.SemiBold) },
                navigationIcon = { BackArrowButton(onBack) },
                actions = { TextButton(onClick = { confirmReset = true }) { Text("Reset") } },
                colors = TopAppBarDefaults.topAppBarColors(containerColor = MaterialTheme.colorScheme.background),
            )
        },
    ) { padding ->
        key(revision) {
            Column(
                Modifier.fillMaxSize().padding(padding).verticalScroll(rememberScrollState())
                    .padding(horizontal = 16.dp, vertical = 8.dp),
                verticalArrangement = Arrangement.spacedBy(16.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                val width = Modifier.fillMaxWidth().widthIn(max = 640.dp)
                VideoSection(settings, codecs, width) { revision++ }
                AudioSection(settings, width)
                DisplaySection(settings, onEditLayout, width)
                AppSection(settings, versionLabel, onCheckUpdates, width)
                Spacer(Modifier.height(8.dp))
            }
        }
    }

    if (confirmReset) {
        AlertDialog(
            onDismissRequest = { confirmReset = false },
            title = { Text("Reset to recommended?") },
            text = { Text("Stream, audio, display and camera settings go back to their defaults. Your control layouts and saved PCs are kept.") },
            confirmButton = { TextButton(onClick = { settings.resetToRecommended(); confirmReset = false; revision++ }) { Text("Reset") } },
            dismissButton = { TextButton(onClick = { confirmReset = false }) { Text("Cancel") } },
        )
    }
}

@Composable
private fun VideoSection(settings: AppSettings, codecs: Set<Int>, modifier: Modifier, onModeChanged: () -> Unit) {
    Section("Video & stream speed", modifier) {
        val modes = listOf(Protocol.PROFILE_ULTRA_LOW, Protocol.PROFILE_BALANCED, Protocol.PROFILE_HIGH_QUALITY)
        Segmented("Streaming mode", listOf("Ultra-low", "Balanced", "Quality"), modes.indexOf(settings.streamingMode).coerceAtLeast(1)) {
            settings.applyStreamingMode(modes[it])
            onModeChanged()
        }
        Caption(
            when (settings.streamingMode) {
                Protocol.PROFILE_ULTRA_LOW -> "Lowest delay for fast games on good Wi-Fi. The PC keeps almost no video buffered."
                Protocol.PROFILE_HIGH_QUALITY -> "Sharper picture and steadier playback, for slower games or weaker connections. A little more delay."
                else -> "A good mix of delay and picture quality for most games."
            },
        )
        Divider()
        Dropdown("Resolution", AppSettings.RESOLUTIONS.map { "${it}p" }, AppSettings.RESOLUTIONS.indexOf(settings.maxHeight).coerceAtLeast(0)) {
            settings.maxHeight = AppSettings.RESOLUTIONS[it]
        }
        Dropdown("Frame rate", AppSettings.FRAME_RATES.map { "$it FPS" }, AppSettings.FRAME_RATES.indexOf(settings.fps).coerceAtLeast(0)) {
            settings.fps = AppSettings.FRAME_RATES[it]
        }
        SliderRow("Bitrate", settings.bitrateMbps, AppSettings.MIN_BITRATE, AppSettings.MAX_BITRATE, { "$it Mbps" }) { settings.bitrateMbps = it }
        Caption("Recommended: 20–50 Mbps on the same Wi-Fi, 8–15 Mbps on another network or VPN.")

        val codecOptions = listOf(
            Protocol.VIDEO_H264 to "H.264 · works with every PC",
            Protocol.VIDEO_HEVC to "HEVC · sharper at low bitrate",
            Protocol.VIDEO_AV1 to "AV1 · sharpest, needs a newer GPU",
        ).filter { it.first in codecs }
        if (codecOptions.size > 1) {
            Dropdown("Video codec", codecOptions.map { it.second }, codecOptions.indexOfFirst { it.first == settings.videoCodec }.coerceAtLeast(0)) {
                settings.videoCodec = codecOptions[it].first
            }
            Caption("AV1 needs an NVIDIA RTX 40, AMD RX 7000, Intel Arc or newer GPU. If your PC can't encode your choice, it uses the best codec it can.")
        }
        Divider()
        Segmented("Playback", listOf("Smooth", "Lowest latency"), if (settings.smoothPlayback) 0 else 1) { settings.smoothPlayback = it == 0 }
        Caption("Smooth shows exactly one frame per screen refresh, so motion looks even. Lowest latency shows each frame the moment it arrives: about one frame less delay, but can look jumpy on Wi-Fi.")
        SwitchRow("Recording mode", "Smoothest picture while you record the phone's screen: smooth playback, at most 60 FPS. Turns on by itself on Android 15 and newer.", settings.recordingMode) {
            settings.recordingMode = it
        }
        SwitchRow("Performance overlay", "Show FPS, bitrate, decode time and ping while playing", settings.performanceOverlay) {
            settings.performanceOverlay = it
        }
    }
}

@Composable
private fun AudioSection(settings: AppSettings, modifier: Modifier) {
    Section("Audio", modifier) {
        SwitchRow("Stream audio", "Play the game's sound on this phone", settings.sound) { settings.sound = it }
        Segmented("Audio buffer", listOf("Minimal", "Stabilized"), if (settings.stabilizedAudio) 1 else 0) { settings.stabilizedAudio = it == 1 }
        Caption("Minimal has the least delay. Stabilized keeps a little more sound buffered to stop crackling on weak Wi-Fi.")
        SliderRow("Stream volume", settings.streamVolumePercent, 0, 150, { "$it%" }) { settings.streamVolumePercent = it }
    }
}

@Composable
private fun DisplaySection(settings: AppSettings, onEditLayout: () -> Unit, modifier: Modifier) {
    Section("Display & controls", modifier) {
        SliderRow("Displayed game area", settings.displayScalePercent, 50, 100, { "$it%" }) { settings.displayScalePercent = it }
        SwitchRow("Fill the phone screen", "Stretch the video to the display edges", settings.stretchToFill) { settings.stretchToFill = it }
        SwitchRow("Lock joystick in place", "Keep the left stick in one position", settings.stickLocked) { settings.stickLocked = it }
        SliderRow("Camera left / right", settings.cameraSensitivityPercent, AppSettings.MIN_CAMERA_SENSITIVITY, AppSettings.MAX_CAMERA_SENSITIVITY, { "$it%" }) {
            settings.cameraSensitivityPercent = it
        }
        SliderRow("Camera up / down", settings.cameraSensitivityYPercent, AppSettings.MIN_CAMERA_SENSITIVITY, AppSettings.MAX_CAMERA_SENSITIVITY, { "$it%" }) {
            settings.cameraSensitivityYPercent = it
        }
        Divider()
        Text("PC keyboard toolbar", style = MaterialTheme.typography.titleSmall)
        SwitchRow("Release Ctrl, Alt, Shift and Win after each key", "Off: they stay on until you tap them again. Long-press one to keep it on either way.", settings.releaseModifiersAfterKey) {
            settings.releaseModifiersAfterKey = it
        }
        SwitchRow("Vibrate on toolbar keys", "A short tap you can feel for each key", settings.keyBarHaptics) { settings.keyBarHaptics = it }
        SwitchRow("Keep the toolbar on screen", "Show it even when the phone keyboard is closed. The pin on the toolbar does the same.", settings.keyBarPinned) {
            settings.keyBarPinned = it
        }
        androidx.compose.material3.Button(onClick = onEditLayout, modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp)) {
            Text("Edit controller layout")
        }
    }
}

@Composable
private fun AppSection(settings: AppSettings, versionLabel: String, onCheckUpdates: () -> Unit, modifier: Modifier) {
    var hosts by remember { mutableStateOf(settings.savedHosts()) }
    var forgetting by remember { mutableStateOf<String?>(null) }

    Section("App & connection", modifier) {
        OutlinedButton(onClick = onCheckUpdates, modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp)) {
            Text("Check for updates · $versionLabel")
        }
        Divider()
        Text("Saved PCs", style = MaterialTheme.typography.titleSmall)
        if (hosts.isEmpty()) {
            Caption("None yet. A PC is saved the first time you connect to it.")
        } else {
            Caption("The phone remembers each PC's security key and warns you if it changes.")
            hosts.forEach { address ->
                Row(Modifier.fillMaxWidth().heightIn(min = 48.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text(address, Modifier.weight(1f), style = MaterialTheme.typography.bodyLarge)
                    TextButton(onClick = { forgetting = address }) { Text("Forget", color = MaterialTheme.colorScheme.error) }
                }
            }
        }
    }

    forgetting?.let { address ->
        AlertDialog(
            onDismissRequest = { forgetting = null },
            title = { Text("Forget $address?") },
            text = { Text("The next time you connect to this address, its key is trusted again. Only do this if you reinstalled OmniDeck on that PC.") },
            confirmButton = {
                TextButton(onClick = { settings.forgetHost(address); hosts = settings.savedHosts(); forgetting = null }) { Text("Forget") }
            },
            dismissButton = { TextButton(onClick = { forgetting = null }) { Text("Cancel") } },
        )
    }
}

@Composable
private fun BackArrowButton(onBack: () -> Unit) {
    val color = MaterialTheme.colorScheme.onSurface
    IconButton(onClick = onBack, modifier = Modifier.semantics { contentDescription = "Back" }) {
        Canvas(Modifier.size(20.dp)) {
            val stroke = 2.dp.toPx()
            val y = size.height / 2
            drawLine(color, Offset(size.width * .85f, y), Offset(size.width * .15f, y), stroke, StrokeCap.Round)
            drawLine(color, Offset(size.width * .15f, y), Offset(size.width * .45f, y - size.height * .32f), stroke, StrokeCap.Round)
            drawLine(color, Offset(size.width * .15f, y), Offset(size.width * .45f, y + size.height * .32f), stroke, StrokeCap.Round)
        }
    }
}

@Composable
private fun Section(title: String, modifier: Modifier, content: @Composable ColumnScope.() -> Unit) {
    Column(modifier, verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(title, style = MaterialTheme.typography.titleMedium, color = MaterialTheme.colorScheme.primary,
            fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(start = 4.dp))
        Card(
            Modifier.fillMaxWidth(),
            colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
            shape = MaterialTheme.shapes.medium,
        ) {
            Column(Modifier.fillMaxWidth().padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp), content = content)
        }
    }
}

@Composable
private fun Caption(text: String) =
    Text(text, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)

@Composable
private fun Divider() = HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun Segmented(label: String, options: List<String>, selected: Int, onSelect: (Int) -> Unit) {
    var current by remember { mutableIntStateOf(selected) }
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Text(label, style = MaterialTheme.typography.bodyLarge)
        SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
            options.forEachIndexed { index, option ->
                SegmentedButton(
                    selected = index == current,
                    onClick = { current = index; onSelect(index) },
                    shape = SegmentedButtonDefaults.itemShape(index, options.size),
                    icon = {},
                ) { Text(option, maxLines = 1) }
            }
        }
    }
}

@Composable
private fun Dropdown(label: String, options: List<String>, selected: Int, onSelect: (Int) -> Unit) {
    var expanded by remember { mutableStateOf(false) }
    var current by remember { mutableIntStateOf(selected.coerceIn(options.indices)) }
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Text(label, style = MaterialTheme.typography.bodyLarge)
        Box {
            OutlinedButton(onClick = { expanded = true }, modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp)) {
                Text(options[current], modifier = Modifier.weight(1f), maxLines = 1)
                Text("▾")
            }
            DropdownMenu(expanded = expanded, onDismissRequest = { expanded = false }) {
                options.forEachIndexed { index, option ->
                    DropdownMenuItem(text = { Text(option) }, onClick = { current = index; expanded = false; onSelect(index) })
                }
            }
        }
    }
}

@Composable
private fun SliderRow(label: String, initial: Int, min: Int, max: Int, valueText: (Int) -> String, onChange: (Int) -> Unit) {
    var current by remember { mutableIntStateOf(initial.coerceIn(min, max)) }
    Column {
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
            Text(label, style = MaterialTheme.typography.bodyLarge)
            Text(valueText(current), style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.primary)
        }
        Slider(value = current.toFloat(), onValueChange = {
            current = it.toInt().coerceIn(min, max)
            onChange(current)
        }, valueRange = min.toFloat()..max.toFloat())
    }
}

@Composable
private fun SwitchRow(label: String, description: String, initial: Boolean, onChange: (Boolean) -> Unit) {
    var checked by remember { mutableStateOf(initial) }
    Row(Modifier.fillMaxWidth().heightIn(min = 56.dp), verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f).padding(end = 12.dp), verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Text(label, style = MaterialTheme.typography.bodyLarge)
            Text(description, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        Switch(checked = checked, onCheckedChange = { checked = it; onChange(it) })
    }
}
