package com.remotegamestreamer.client

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.window.Dialog
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.RadioButton
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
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
import androidx.compose.foundation.layout.width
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
    /** Shown above the list when Settings is open over a running stream. */
    liveNote: String? = null,
    /** Start on the Account & stats page rather than the list. */
    openAccount: Boolean = false,
) {
    // Bumped when several settings change at once, so every control re-reads its value.
    var revision by remember { mutableIntStateOf(0) }
    var confirmReset by remember { mutableStateOf(false) }
    // Like a phone's own Settings app: a list of areas, each opening its own page.
    var page by rememberSaveable { mutableStateOf<String?>(if (openAccount) PAGE_ACCOUNT else null) }
    BackHandler(enabled = page != null) { page = null }

    Scaffold(
        containerColor = Color.Transparent, // the theme's animated backdrop shows through
        topBar = {
            TopAppBar(
                title = { Text(page ?: "Settings", fontWeight = FontWeight.SemiBold) },
                navigationIcon = { BackArrowButton { if (page != null) page = null else onBack() } },
                actions = { if (page == null) TextButton(onClick = { confirmReset = true }) { Text("Reset") } },
                colors = TopAppBarDefaults.topAppBarColors(containerColor = Color.Transparent),
            )
        },
    ) { padding ->
        key(revision, page) {
            Column(
                Modifier.fillMaxSize().padding(padding).verticalScroll(rememberScrollState())
                    .padding(horizontal = 16.dp, vertical = 8.dp),
                verticalArrangement = Arrangement.spacedBy(16.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                val width = Modifier.fillMaxWidth().widthIn(max = 640.dp)
                when (page) {
                    PAGE_VIDEO -> VideoSection(settings, codecs, width) { revision++ }
                    PAGE_AUDIO -> AudioSection(settings, width)
                    PAGE_DISPLAY -> DisplaySection(settings, width)
                    PAGE_APPEARANCE -> AppearanceSection(settings, width)
                    PAGE_APP -> AppSection(settings, versionLabel, onCheckUpdates, width)
                    PAGE_ACCOUNT -> AccountSection(width)
                    else -> {
                        if (liveNote != null) {
                            Row(
                                width.clip(RoundedCornerShape(16.dp)).background(MaterialTheme.colorScheme.primary.copy(alpha = .12f)).padding(horizontal = 16.dp, vertical = 12.dp),
                                verticalAlignment = Alignment.CenterVertically,
                            ) {
                                Box(Modifier.size(8.dp).clip(androidx.compose.foundation.shape.CircleShape).background(MaterialTheme.colorScheme.primary))
                                Text(liveNote, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.padding(start = 12.dp))
                            }
                        }
                        val codecName = codecShortName(settings.videoCodec)
                        val resolution = if (settings.useCustomResolution) "${settings.customWidth}×${settings.customHeight}" else "${settings.maxHeight}p"
                        Group(null, width) {
                            NavRow(SettingsIcon.VIDEO, PAGE_VIDEO, "$resolution · ${settings.fps} FPS · ${settings.bitrateMbps} Mbps · $codecName") { page = PAGE_VIDEO }
                            NavRow(SettingsIcon.AUDIO, PAGE_AUDIO, if (settings.sound) "On · ${settings.streamVolumePercent}% · ${if (settings.stabilizedAudio) "Stabilized" else "Minimal"}" else "Off") { page = PAGE_AUDIO }
                            NavRow(SettingsIcon.DISPLAY, PAGE_DISPLAY, "Touch mouse: ${if (settings.trackpadStyle) "Trackpad" else "Mouse"} · ${if (settings.confirmWithB) "B" else "A"} confirms") { page = PAGE_DISPLAY }
                            NavRow(SettingsIcon.LAYOUT, "Controller layout", "Move, resize, hide and map the on-screen controls", onClick = onEditLayout)
                        }
                        Group(null, width) {
                            NavRow(SettingsIcon.APPEARANCE, PAGE_APPEARANCE, "${OmniDeckAccent.name} · intro ${if (settings.introAnimation) "on" else "off"}") { page = PAGE_APPEARANCE }
                            NavRow(SettingsIcon.ACCOUNT, PAGE_ACCOUNT, accountSummary()) { page = PAGE_ACCOUNT }
                            NavRow(SettingsIcon.APP, PAGE_APP, "Updates, saved PCs and connection · $versionLabel") { page = PAGE_APP }
                        }
                    }
                }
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
        ResolutionRow(settings)
        SliderRow("Frame rate", settings.fps, AppSettings.MIN_FPS, AppSettings.MAX_FPS, { "$it FPS" }) { settings.fps = it }
        Caption("Any rate up to 240. The PC sends at most as many frames as its monitor shows, and this phone shows at most its own screen's refresh rate.")
        SliderRow("Bitrate", settings.bitrateMbps, AppSettings.MIN_BITRATE, AppSettings.MAX_BITRATE, ::bitrateText, curved = true) { settings.bitrateMbps = it }
        Caption("Recommended: 20–50 Mbps on the same Wi-Fi, 8–15 Mbps on another network or VPN. Above about 150 Mbps you need a cable or Wi-Fi 6/7 right next to the router.")

        val codecOptions = CODEC_CHOICES.filter { it.first in codecs }
        if (codecOptions.size > 1) {
            Dropdown("Video codec", codecOptions.map { it.second }, codecOptions.indexOfFirst { it.first == settings.videoCodec }.coerceAtLeast(0)) {
                settings.videoCodec = codecOptions[it].first
            }
            Caption("AV1 needs an NVIDIA RTX 40, AMD RX 7000, Intel Arc or newer GPU. 10-bit removes colour banding in skies and shadows. If your PC can't encode your choice, it uses the best codec it can.")
        }
        Divider()
        Segmented("Playback", listOf("Smooth", "Lowest latency"), if (settings.smoothPlayback) 0 else 1) { settings.smoothPlayback = it == 0 }
        Caption("Smooth shows exactly one frame per screen refresh, so motion looks even. Lowest latency shows each frame the moment it arrives: about one frame less delay, but can look jumpy on Wi-Fi.")
        SwitchRow("Recording mode", "Smoothest picture while you record the phone's screen: smooth playback, at most 60 FPS. Turns on by itself on Android 15 and newer.", settings.recordingMode) {
            settings.recordingMode = it
        }
        SwitchRow("Phone performance overlay", "Show FPS, bitrate, decode time and ping over the stream on this phone", settings.performanceOverlay) {
            settings.performanceOverlay = it
        }
        val pcChoices = listOf(AppSettings.PC_OVERLAY_LEAVE, AppSettings.PC_OVERLAY_ON, AppSettings.PC_OVERLAY_OFF)
        Segmented("PC performance overlay", listOf("Leave as the PC has it", "On", "Off"), pcChoices.indexOf(settings.pcOverlay).coerceAtLeast(0)) {
            settings.pcOverlay = pcChoices[it]
        }
        Caption("The overlay on the PC's own screen, set when the stream starts. Separate from the phone's.")
    }
}

@Composable
private fun AudioSection(settings: AppSettings, modifier: Modifier) {
    Section("Audio", modifier) {
        SwitchRow("Stream audio", "Play the game's sound on this phone", settings.sound) { settings.sound = it }
        Segmented("Audio buffer", listOf("Minimal", "Stabilized"), if (settings.stabilizedAudio) 1 else 0) { settings.stabilizedAudio = it == 1 }
        Caption("Minimal has the least delay. Stabilized keeps a little more sound buffered to stop crackling on weak Wi-Fi.")
        SliderRow("Stream volume", settings.streamVolumePercent, 0, 150, { "$it%" }) { settings.streamVolumePercent = it }
        val context = androidx.compose.ui.platform.LocalContext.current
        SwitchRow("Menu sounds", "A soft tick as the controller wheel turns and a click when you pick something", settings.menuSounds) {
            settings.menuSounds = it
            UiSounds.refresh(context)
            if (it) UiSounds.play(context, UiSounds.Cue.SELECT)
        }
        SwitchRow("Startup sound", "The intro's music when OmniDeck opens. Plays at media volume, so it's heard in silent mode too.", settings.startupSound) {
            settings.startupSound = it
        }
    }
}

@Composable
private fun DisplaySection(settings: AppSettings, modifier: Modifier) {
    Section("Display & controls", modifier) {
        SliderRow("Displayed game area", settings.displayScalePercent, 50, 100, { "$it%" }) { settings.displayScalePercent = it }
        SwitchRow("Fill the phone screen", "Stretch the video to the display edges", settings.stretchToFill) { settings.stretchToFill = it }
        SwitchRow(
            "Confirm with B",
            "In OmniDeck's menus on the PC, B selects and A goes back, like on a Nintendo console. The PC switches to match when you connect. Games always get the real buttons.",
            settings.confirmWithB,
        ) { settings.confirmWithB = it }
        Segmented("Touch mouse (the Mouse button)", listOf("Mouse", "Trackpad"), if (settings.trackpadStyle) 1 else 0) { settings.trackpadStyle = it == 1 }
        Caption(
            "Mouse: tap to click, double-tap to right-click, touch and hold to drag. " +
                "Trackpad: like a laptop. Tap to click, double-tap to double-click, tap then drag to drag, two-finger tap to right-click.",
        )
        SwitchRow(
            "Controller and mouse together",
            "Keep the controller connected on the PC while you use the mouse or keyboard, for games that don't switch between them by themselves. " +
                "Off: the mouse or keyboard unplugs the controller, and the controller brings it back.",
            settings.controllerWithMouse ?: false,
        ) { settings.controllerWithMouse = it }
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
    }
}

@Composable
private fun AppearanceSection(settings: AppSettings, modifier: Modifier) {
    Section("Appearance", modifier) {
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
            Text("Accent colour", style = MaterialTheme.typography.bodyLarge)
            Text(OmniDeckAccent.name, style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.primary)
        }
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
            OmniDeckAccent.choices.forEach { (name, color) ->
                val selected = name == OmniDeckAccent.name
                Box(
                    Modifier.size(40.dp)
                        .clip(androidx.compose.foundation.shape.CircleShape)
                        .border(if (selected) 2.dp else 0.dp, if (selected) MaterialTheme.colorScheme.onBackground else Color.Transparent, androidx.compose.foundation.shape.CircleShape)
                        .clickable { settings.themeColor = name; OmniDeckAccent.select(name) }
                        .semantics { contentDescription = "$name accent" + if (selected) ", selected" else "" },
                    contentAlignment = Alignment.Center,
                ) {
                    Box(Modifier.size(if (selected) 30.dp else 34.dp).clip(androidx.compose.foundation.shape.CircleShape).background(color))
                }
            }
        }
        Caption("The same colours as the PC app. Pick the one you use there to match.")
        ChartColorRow(settings)
        Divider()
        SwitchRow("Intro animation", "Play the logo animation, with its sound, when the app opens. Tap it to skip.", settings.introAnimation) {
            settings.introAnimation = it
        }
    }
}

@Composable
private fun AppSection(settings: AppSettings, versionLabel: String, onCheckUpdates: () -> Unit, modifier: Modifier) {
    var hosts by remember { mutableStateOf(settings.savedHosts()) }
    var forgetting by remember { mutableStateOf<String?>(null) }
    var donating by remember { mutableStateOf(false) }

    Section("App & connection", modifier) {
        OutlinedButton(onClick = onCheckUpdates, modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp)) {
            Text("Check for updates · $versionLabel")
        }
        OutlinedButton(onClick = { donating = true }, modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp)) {
            Text("♥  Donate")
        }
        if (donating) DonateDialog { donating = false }
        SwitchRow(
            "One connection for video and sound",
            "Needed to stream through routers and over the internet. Turn off only if the stream stops working, then tell us.",
            settings.singleSocket,
        ) { settings.singleSocket = it }
        Divider()
        Text("Saved PCs", style = MaterialTheme.typography.titleSmall)
        if (hosts.isEmpty()) {
            Caption("None yet. A PC is saved the first time you connect to it.")
        } else {
            Caption("The phone remembers each PC's security key and warns you if it changes.")
            hosts.forEach { address ->
                Row(Modifier.fillMaxWidth().heightIn(min = 48.dp), verticalAlignment = Alignment.CenterVertically) {
                    // Keys are kept under the PC's ID when it has one ("id:482913075"), else its address.
                    val shown = address.removePrefix("id:").toIntOrNull()?.takeIf { address.startsWith("id:") }
                        ?.let { id -> settings.savedPcs().firstOrNull { it.id == id }?.let { "${it.name} · ${it.label}" } ?: "PC ${com.remotegamestreamer.client.net.AccessKey.format(id)}" }
                        ?: address
                    Text(shown, Modifier.weight(1f), style = MaterialTheme.typography.bodyLarge)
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

private const val PAGE_VIDEO = "Video & stream speed"
private const val PAGE_AUDIO = "Audio"
private const val PAGE_DISPLAY = "Display & controls"
private const val PAGE_APPEARANCE = "Appearance"
private const val PAGE_APP = "App & connection"
private const val PAGE_ACCOUNT = "Account & stats"

@Composable
private fun accountSummary(): String {
    val context = androidx.compose.ui.platform.LocalContext.current
    val user = remember { com.remotegamestreamer.client.cloud.CloudAccount(context).user }
    return when {
        user != null -> "${user.email} · play stats"
        else -> "Sign in with Google · export and import stats"
    }
}

/** On a page: the page's settings as one rounded group (the page title is in the top bar). */
@Composable
private fun Section(title: String, modifier: Modifier, content: @Composable ColumnScope.() -> Unit) = Group(null, modifier, content)

/** A rounded group of rows, like a phone's Settings app, with an optional small heading above it. */
@Composable
internal fun Group(title: String?, modifier: Modifier, content: @Composable ColumnScope.() -> Unit) {
    Column(modifier, verticalArrangement = Arrangement.spacedBy(8.dp)) {
        if (title != null) {
            Text(title, style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.primary,
                fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(start = 16.dp))
        }
        Card(
            Modifier.fillMaxWidth(),
            colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
            shape = RoundedCornerShape(22.dp),
        ) {
            Column(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 10.dp), verticalArrangement = Arrangement.spacedBy(10.dp), content = content)
        }
    }
}

private enum class SettingsIcon(val tint: Color) {
    VIDEO(Color(0xFF3456C8)), AUDIO(Color(0xFFB0476B)), DISPLAY(Color(0xFF2E8B6A)), LAYOUT(Color(0xFF6A3FA0)),
    APPEARANCE(Color(0xFFC07A2C)), APP(Color(0xFF1F6F8B)), ACCOUNT(Color(0xFF0E8FA0)),
}

/** A row that opens a page: coloured icon tile, title, what it's set to now, and a chevron. */
@Composable
private fun NavRow(icon: SettingsIcon, title: String, summary: String, onClick: () -> Unit) {
    Row(
        Modifier.fillMaxWidth().heightIn(min = 68.dp).clip(RoundedCornerShape(14.dp)).clickable(onClick = onClick).padding(vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(Modifier.size(42.dp).clip(RoundedCornerShape(12.dp)).background(icon.tint), contentAlignment = Alignment.Center) {
            SettingsGlyph(icon)
        }
        Column(Modifier.weight(1f).padding(horizontal = 14.dp)) {
            Text(title, style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
            Text(summary, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1,
                overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis)
        }
        Chevron()
    }
}

@Composable
private fun Chevron() {
    val color = MaterialTheme.colorScheme.onSurfaceVariant
    Canvas(Modifier.size(14.dp)) {
        val sw = 2.dp.toPx()
        drawLine(color, Offset(size.width * .35f, size.height * .15f), Offset(size.width * .7f, size.height * .5f), sw, StrokeCap.Round)
        drawLine(color, Offset(size.width * .7f, size.height * .5f), Offset(size.width * .35f, size.height * .85f), sw, StrokeCap.Round)
    }
}

/** Simple white icons drawn in code (the app has no icon library). */
@Composable
private fun SettingsGlyph(icon: SettingsIcon) {
    Canvas(Modifier.size(22.dp)) {
        val w = size.width
        val sw = 2.dp.toPx()
        val white = Color.White
        val st = androidx.compose.ui.graphics.drawscope.Stroke(sw, cap = StrokeCap.Round)
        when (icon) {
            SettingsIcon.VIDEO -> {
                drawRoundRect(white, Offset(w * .05f, w * .2f), androidx.compose.ui.geometry.Size(w * .62f, w * .6f), androidx.compose.ui.geometry.CornerRadius(w * .1f), style = st)
                val p = androidx.compose.ui.graphics.Path().apply { moveTo(w * .72f, w * .5f); lineTo(w * .95f, w * .3f); lineTo(w * .95f, w * .7f); close() }
                drawPath(p, white)
            }
            SettingsIcon.AUDIO -> {
                val p = androidx.compose.ui.graphics.Path().apply {
                    moveTo(w * .08f, w * .38f); lineTo(w * .28f, w * .38f); lineTo(w * .5f, w * .18f); lineTo(w * .5f, w * .82f); lineTo(w * .28f, w * .62f); lineTo(w * .08f, w * .62f); close()
                }
                drawPath(p, white)
                drawArc(white, -45f, 90f, false, Offset(w * .45f, w * .3f), androidx.compose.ui.geometry.Size(w * .3f, w * .4f), style = st)
                drawArc(white, -50f, 100f, false, Offset(w * .45f, w * .15f), androidx.compose.ui.geometry.Size(w * .5f, w * .7f), style = st)
            }
            SettingsIcon.DISPLAY -> {
                drawRoundRect(white, Offset(w * .05f, w * .3f), androidx.compose.ui.geometry.Size(w * .9f, w * .45f), androidx.compose.ui.geometry.CornerRadius(w * .22f), style = st)
                drawLine(white, Offset(w * .25f, w * .52f), Offset(w * .41f, w * .52f), sw, StrokeCap.Round)
                drawLine(white, Offset(w * .33f, w * .44f), Offset(w * .33f, w * .6f), sw, StrokeCap.Round)
                drawCircle(white, w * .05f, Offset(w * .68f, w * .47f))
                drawCircle(white, w * .05f, Offset(w * .78f, w * .57f))
            }
            SettingsIcon.LAYOUT -> {
                val g = w * .1f
                val c = (w - g) / 2
                for ((x, y) in listOf(0f to 0f, c + g to 0f, 0f to c + g, c + g to c + g)) {
                    drawRoundRect(white, Offset(x, y), androidx.compose.ui.geometry.Size(c, c), androidx.compose.ui.geometry.CornerRadius(w * .08f), style = st)
                }
            }
            SettingsIcon.APPEARANCE -> {
                drawCircle(white, w * .42f, Offset(w / 2, w / 2), style = st)
                for ((x, y) in listOf(.35f to .32f, .62f to .3f, .3f to .58f)) drawCircle(white, w * .07f, Offset(w * x, w * y))
                drawCircle(white, w * .1f, Offset(w * .62f, w * .64f), style = st)
            }
            SettingsIcon.ACCOUNT -> {
                drawCircle(white, w * .18f, Offset(w * .5f, w * .32f), style = st)
                drawArc(white, 200f, 140f, false, Offset(w * .16f, w * .58f), androidx.compose.ui.geometry.Size(w * .68f, w * .6f), style = st)
            }
            SettingsIcon.APP -> {
                drawCircle(white, w * .42f, Offset(w / 2, w / 2), style = st)
                drawLine(white, Offset(w / 2, w * .45f), Offset(w / 2, w * .72f), sw, StrokeCap.Round)
                drawCircle(white, w * .06f, Offset(w / 2, w * .3f))
            }
        }
    }
}

@Composable
internal fun Caption(text: String) =
    Text(text, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)

@Composable
private fun Divider() = HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)

/** A short list of choices: a row with the current one, opening a sheet of options from the bottom. */
@Composable
private fun Segmented(label: String, options: List<String>, selected: Int, onSelect: (Int) -> Unit) = ChoiceRow(label, options, selected, onSelect = onSelect)

/** A longer list of choices: the same row and sheet. */
@Composable
private fun Dropdown(label: String, options: List<String>, selected: Int, onSelect: (Int) -> Unit) = ChoiceRow(label, options, selected, onSelect = onSelect)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun ChoiceRow(
    label: String, options: List<String>, selected: Int,
    /** The value in grey rather than the accent: for "follows another setting" choices. */
    muted: Boolean = false,
    onSelect: (Int) -> Unit,
) {
    var current by remember(selected, options.size) { mutableIntStateOf(selected.coerceIn(options.indices)) }
    var open by remember { mutableStateOf(false) }
    Row(
        Modifier.fillMaxWidth().heightIn(min = 56.dp).clip(RoundedCornerShape(12.dp)).clickable { open = true }.padding(vertical = 4.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(Modifier.weight(1f).padding(end = 12.dp)) {
            Text(label, style = MaterialTheme.typography.bodyLarge)
            Text(options[current], style = MaterialTheme.typography.bodyMedium,
                color = if (muted) MaterialTheme.colorScheme.onSurfaceVariant else MaterialTheme.colorScheme.primary, maxLines = 1,
                overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis)
        }
        Chevron()
    }
    if (open) {
        ModalBottomSheet(onDismissRequest = { open = false }, containerColor = MaterialTheme.colorScheme.surface) {
            Column(Modifier.fillMaxWidth().padding(start = 8.dp, end = 8.dp, bottom = 24.dp)) {
                Text(label, style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(start = 16.dp, bottom = 8.dp))
                options.forEachIndexed { index, option ->
                    Row(
                        Modifier.fillMaxWidth().heightIn(min = 56.dp).clip(RoundedCornerShape(14.dp))
                            .clickable { current = index; open = false; onSelect(index) }.padding(horizontal = 8.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        RadioButton(selected = index == current, onClick = { current = index; open = false; onSelect(index) })
                        Text(option, style = MaterialTheme.typography.bodyLarge, modifier = Modifier.padding(start = 8.dp),
                            fontWeight = if (index == current) FontWeight.SemiBold else FontWeight.Normal)
                    }
                }
            }
        }
    }
}

/** The codecs this app can ask for, with a line on each. */
internal val CODEC_CHOICES = listOf(
    Protocol.VIDEO_H264 to "H.264 · works with every PC",
    Protocol.VIDEO_HEVC to "HEVC · sharper at low bitrate",
    Protocol.VIDEO_HEVC_10 to "HEVC 10-bit · no colour banding",
    Protocol.VIDEO_AV1 to "AV1 · sharpest, needs a newer GPU",
    Protocol.VIDEO_AV1_10 to "AV1 10-bit · sharpest, no banding",
)

internal fun codecShortName(codec: Int) = when (codec) {
    Protocol.VIDEO_HEVC -> "HEVC"
    Protocol.VIDEO_HEVC_10 -> "HEVC 10-bit"
    Protocol.VIDEO_AV1 -> "AV1"
    Protocol.VIDEO_AV1_10 -> "AV1 10-bit"
    else -> "H.264"
}

internal fun bitrateText(mbps: Int) = if (mbps >= 1000) "1 Gbps" else "$mbps Mbps"

/** Preset heights, or a width and height of the player's own. */
@Composable
private fun ResolutionRow(settings: AppSettings) {
    val presets = AppSettings.RESOLUTIONS
    var custom by remember { mutableStateOf(settings.useCustomResolution) }
    var editing by remember { mutableStateOf(false) }
    val options = presets.map { "${it}p" } + (if (custom) "Custom · ${settings.customWidth}×${settings.customHeight}" else "Custom…")
    val selected = if (custom) presets.size else presets.indexOf(settings.maxHeight).coerceAtLeast(0)
    ChoiceRow("Resolution", options, selected) {
        if (it == presets.size) editing = true
        else {
            settings.maxHeight = presets[it]
            settings.customWidth = 0
            settings.customHeight = 0
            custom = false
        }
    }
    if (editing) CustomResolutionDialog(settings.customWidth, settings.customHeight, onDismiss = { editing = false }) { w, h ->
        settings.customWidth = w
        settings.customHeight = h
        custom = true
        editing = false
    }
}

/** Two number boxes for a resolution of the player's own; the PC never stretches its picture to fit. */
@Composable
internal fun CustomResolutionDialog(width: Int, height: Int, onDismiss: () -> Unit, onSave: (Int, Int) -> Unit) {
    var w by remember { mutableStateOf(if (width > 0) width.toString() else "") }
    var h by remember { mutableStateOf(if (height > 0) height.toString() else "") }
    val wv = w.toIntOrNull()
    val hv = h.toIntOrNull()
    val valid = wv != null && hv != null && wv in 320..7680 && hv in 240..4320
    androidx.compose.material3.AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Custom resolution") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Row(horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
                    androidx.compose.material3.OutlinedTextField(w, { w = it.filter(Char::isDigit).take(4) }, Modifier.weight(1f), label = { Text("Width") }, singleLine = true,
                        keyboardOptions = androidx.compose.foundation.text.KeyboardOptions(keyboardType = androidx.compose.ui.text.input.KeyboardType.Number))
                    Text("×")
                    androidx.compose.material3.OutlinedTextField(h, { h = it.filter(Char::isDigit).take(4) }, Modifier.weight(1f), label = { Text("Height") }, singleLine = true,
                        keyboardOptions = androidx.compose.foundation.text.KeyboardOptions(keyboardType = androidx.compose.ui.text.input.KeyboardType.Number))
                }
                Caption("Up to 7680×4320. The PC fits its picture inside this size without stretching it, and never streams more pixels than its screen has. Your PC's own resolution doesn't change.")
            }
        },
        confirmButton = { androidx.compose.material3.TextButton(onClick = { onSave(wv!!, hv!!) }, enabled = valid) { Text("Use") } },
        dismissButton = { androidx.compose.material3.TextButton(onClick = onDismiss) { Text("Cancel") } },
    )
}

/**
 * [curved] spreads the low values over more of the track (5 to 1000 Mbps would otherwise put
 * every useful Wi-Fi bitrate in the first tenth of it).
 */
@Composable
internal fun SliderRow(label: String, initial: Int, min: Int, max: Int, valueText: (Int) -> String, curved: Boolean = false, onChange: (Int) -> Unit) {
    var current by remember(initial) { mutableIntStateOf(initial.coerceIn(min, max)) }
    val ratio = max.toDouble() / min.coerceAtLeast(1)
    fun toPosition(v: Int) = if (curved) (Math.log(v.toDouble() / min.coerceAtLeast(1)) / Math.log(ratio)).toFloat() else v.toFloat()
    fun fromPosition(p: Float): Int {
        if (!curved) return p.toInt()
        val raw = min.coerceAtLeast(1) * Math.pow(ratio, p.toDouble())
        // Round to steps that read well: 1 below 50, 5 below 200, 10 below 500, then 50.
        val step = when { raw < 50 -> 1; raw < 200 -> 5; raw < 500 -> 10; else -> 50 }
        return (Math.round(raw / step) * step).toInt()
    }
    Column {
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
            Text(label, style = MaterialTheme.typography.bodyLarge)
            Text(valueText(current), style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.primary)
        }
        Slider(value = toPosition(current), onValueChange = {
            current = fromPosition(it).coerceIn(min, max)
            onChange(current)
        }, valueRange = if (curved) 0f..1f else min.toFloat()..max.toFloat())
    }
}

/** The Stats chart's main colour, typed as a hex code, with a swatch. Empty goes back to the usual blue. */
@Composable
private fun ChartColorRow(settings: AppSettings) {
    var text by remember { mutableStateOf(settings.chartColor ?: "") }
    val parsed = AppSettings.parseHexColor(text)
    val invalid = text.isNotBlank() && parsed == null
    Row(Modifier.fillMaxWidth().padding(top = 8.dp), verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f).padding(end = 12.dp), verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Text("Stats chart colour", style = MaterialTheme.typography.bodyLarge)
            Text(if (invalid) "Use a hex code like #33AAFF" else "For the most-played game. Leave empty for the usual blue.",
                style = MaterialTheme.typography.bodySmall,
                color = if (invalid) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant)
        }
        Box(Modifier.size(28.dp).clip(RoundedCornerShape(8.dp)).background(Color(parsed ?: 0xFF338CEDL)))
        androidx.compose.material3.OutlinedTextField(
            value = text,
            onValueChange = { v ->
                text = v.take(7)
                val c = AppSettings.parseHexColor(text)
                if (text.isBlank()) settings.chartColor = null
                else if (c != null) settings.chartColor = AppSettings.formatHexColor(c)
            },
            singleLine = true,
            isError = invalid,
            placeholder = { Text("#338CED") },
            modifier = Modifier.width(120.dp).padding(start = 10.dp),
        )
    }
}

@Composable
internal fun SwitchRow(label: String, description: String, initial: Boolean, onChange: (Boolean) -> Unit) {
    var checked by remember(initial) { mutableStateOf(initial) }
    Row(Modifier.fillMaxWidth().heightIn(min = 56.dp), verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f).padding(end = 12.dp), verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Text(label, style = MaterialTheme.typography.bodyLarge)
            Text(description, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        Switch(checked = checked, onCheckedChange = { checked = it; onChange(it) })
    }
}

/** The donation QR code, nothing else: scanned with GCash or any InstaPay app. Tap outside or Back to close. */
@Composable
private fun DonateDialog(onDismiss: () -> Unit) {
    Dialog(onDismissRequest = onDismiss) {
        Box(
            Modifier.clip(RoundedCornerShape(20.dp)).background(Color.White).padding(20.dp).clickable(onClick = onDismiss),
        ) {
            Image(
                painterResource(R.drawable.donate_qr),
                contentDescription = "Donation QR code",
                modifier = Modifier.size(300.dp),
            )
        }
    }
}
