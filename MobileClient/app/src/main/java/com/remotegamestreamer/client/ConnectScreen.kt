package com.remotegamestreamer.client

import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.ui.semantics.selected
import androidx.compose.foundation.layout.height
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.remotegamestreamer.client.net.AccessKey
import com.remotegamestreamer.client.net.FoundPc
import com.remotegamestreamer.client.net.PcFinder
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext

/** How the player proves they may use the PC. */
sealed interface ConnectSecret {
    /**
     * What was typed in the prompt: the PC's 6-digit PIN or its password (both are tried when it could be
     * either). [remember] keeps a password for one-tap connections, like RustDesk's "Remember password".
     */
    data class Code(val code: String, val remember: Boolean) : ConnectSecret
    /** A saved PC's remembered password key: one tap. */
    data class Saved(val pc: SavedPc) : ConnectSecret
}

/** What the connect screen shows while a connection is being set up, and what went wrong. */
class ConnectState {
    var busy by mutableStateOf<String?>(null)
    var error by mutableStateOf<String?>(null)
    var hint by mutableStateOf<String?>(null)
    /** Bumped when a stream starts, so the password prompt closes. */
    var launched by mutableIntStateOf(0)
}

/**
 * What the prompt asks for. A PC with a password takes only the password (its PIN is turned off);
 * a PC without one takes its PIN. [EITHER] is for a PC not seen yet, whose choice isn't known.
 */
private enum class PromptMode { PASSWORD, PIN, EITHER }

/** The PC the password prompt is for. */
private data class Asking(val target: String, val name: String, val mode: PromptMode = PromptMode.EITHER)

private const val MIN_PASSWORD = 6

/**
 * The first screen: type a PC's ID (or address) with its PIN or password, or tap one of your PCs.
 * Saved PCs and PCs found on this network show as cards, with a green dot when they're on.
 */
@Composable
fun ConnectionScreen(
    settings: AppSettings,
    initialTarget: String,
    state: ConnectState,
    /** Bumped when the screen comes back, since a connection may have added or changed a PC. */
    refreshKey: Int,
    /** Look for PCs only while the screen is on show. */
    active: Boolean,
    onConnect: (target: String, secret: ConnectSecret) -> Unit,
    onSettings: () -> Unit,
    /** The signed-in account's picture in the header: opens Settings on the Account page. */
    onAccount: () -> Unit = onSettings,
) {
    val context = androidx.compose.ui.platform.LocalContext.current
    val account = remember { com.remotegamestreamer.client.cloud.CloudAccount(context) }
    // Read again whenever the screen comes back, since Settings may have signed in or out.
    val signedIn = remember(refreshKey) { account.user }
    var target by remember { mutableStateOf(initialTarget) }
    var asking by remember { mutableStateOf<Asking?>(null) }
    var saved by remember { mutableStateOf(settings.savedPcs()) }
    var online by remember { mutableStateOf<Set<String>?>(null) } // saved PCs that answered; null while the first look runs
    var nearby by remember { mutableStateOf<List<FoundPc>>(emptyList()) }
    var scanning by remember { mutableStateOf(false) }
    var rescan by remember { mutableIntStateOf(0) }
    var found by remember { mutableStateOf<List<FoundPc>>(emptyList()) } // every PC that answered the last look
    var renaming by remember { mutableStateOf<SavedPc?>(null) }
    var profiling by remember { mutableStateOf<SavedPc?>(null) }

    LaunchedEffect(refreshKey) { saved = settings.savedPcs() }
    LaunchedEffect(active, rescan) {
        while (active) {
            scanning = true
            val answered = withContext(Dispatchers.IO) { PcFinder.find(0, settings.savedPcs().map { it.address }, timeoutMs = 1300) }
            found = answered
            // A saved PC answering from a new address (the router gave it another one): follow it.
            for (f in answered) settings.savedPcs().firstOrNull { it.id != 0 && it.id == f.id && it.address != f.address }
                ?.let { pc -> settings.updatePc(pc) { it.copy(address = f.address, name = if (it.renamed) it.name else f.name.ifBlank { it.name }) } }
            saved = settings.savedPcs()
            online = saved.filter { pc -> answered.any { pc.matches(it.id, it.address) } }.map { it.key }.toSet()
            nearby = answered.filter { f -> f.id != 0 && saved.none { it.matches(f.id, f.address) } }
            scanning = false
            delay(8_000)
        }
    }

    LaunchedEffect(state.launched) { asking = null }

    /** Connect to a PC: one tap with a saved password, otherwise ask for its PIN or password (like RustDesk). */
    fun open(label: String, name: String, pc: SavedPc?) {
        state.error = null
        state.hint = null
        if (pc?.hasPassword == true) {
            onConnect(pc.address, ConnectSecret.Saved(pc))
            return
        }
        // The PC says whether it has a password when it answers a look: ask for only what it takes.
        val id = pc?.id?.takeIf { it != 0 } ?: AccessKey.parseId(label)
        val seen = found.firstOrNull { f -> (id != null && f.id == id) || f.address == (pc?.address ?: label) }
        val mode = when (seen?.hasPassword) {
            true -> PromptMode.PASSWORD
            false -> PromptMode.PIN
            null -> PromptMode.EITHER
        }
        asking = Asking(label, name, mode)
    }

    /** The typed ID or address: a saved PC it names gets one tap; any other PC, the prompt. */
    fun submit() {
        val typed = target.trim()
        if (typed.isEmpty()) return
        val id = AccessKey.parseId(typed)
        val pc = saved.firstOrNull { id != null && it.id == id || it.address == typed || it.label == typed }
        open(typed, pc?.name ?: if (id != null) AccessKey.format(id) else typed, pc)
    }

    var tab by remember { mutableIntStateOf(if (settings.savedPcs().isEmpty()) TAB_NEARBY else TAB_RECENT) }
    val busy = state.busy

    Column(Modifier.fillMaxSize()) {
        // A slim header, like RustDesk's title bar: the logo, and Settings at the right.
        Row(
            Modifier.fillMaxWidth().padding(start = 20.dp, end = 8.dp, top = 14.dp, bottom = 6.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            OmniDeckLockup(height = 30.dp, modifier = Modifier.semantics(mergeDescendants = true) { contentDescription = "OmniDeck" })
            Spacer(Modifier.weight(1f))
            if (signedIn != null) {
                Box(
                    Modifier.size(52.dp).clip(CircleShape).clickable(onClick = onAccount)
                        .semantics { contentDescription = "Signed in as ${signedIn.displayName ?: signedIn.email}" },
                    contentAlignment = Alignment.Center,
                ) { AccountAvatar(account, signedIn, 34.dp) }
            }
            GlyphButton(Glyph.GEAR, "Settings", onSettings)
        }

        // The PC ID, big and easy to type, with clear and go buttons in the same field.
        Column(
            Modifier.fillMaxWidth().widthIn(max = 640.dp).align(Alignment.CenterHorizontally).padding(horizontal = 16.dp, vertical = 8.dp)
                .clip(RoundedCornerShape(22.dp)).background(MaterialTheme.colorScheme.surface)
                .padding(start = 20.dp, end = 8.dp, top = 14.dp, bottom = 12.dp),
        ) {
            Text("PC ID or address", style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.onSurfaceVariant)
            Row(verticalAlignment = Alignment.CenterVertically) {
                Box(Modifier.weight(1f).padding(vertical = 4.dp)) {
                    if (target.isEmpty()) {
                        Text("482 913 075", fontSize = 30.sp, fontWeight = FontWeight.SemiBold,
                            color = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = .45f), maxLines = 1)
                    }
                    BasicTextField(
                        value = target,
                        onValueChange = { target = it; state.error = null },
                        modifier = Modifier.fillMaxWidth().semantics { contentDescription = "PC ID or address" },
                        singleLine = true,
                        textStyle = TextStyle(fontSize = 30.sp, fontWeight = FontWeight.SemiBold, color = MaterialTheme.colorScheme.primary),
                        cursorBrush = SolidColor(MaterialTheme.colorScheme.primary),
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri, imeAction = ImeAction.Go),
                        keyboardActions = KeyboardActions(onGo = { if (busy == null) submit() }),
                    )
                }
                if (target.isNotEmpty()) GlyphButton(Glyph.CLEAR, "Clear") { target = ""; state.error = null }
                GlyphButton(Glyph.ARROW, "Connect", enabled = busy == null && target.isNotBlank(), accent = true, onClick = ::submit)
            }
            if (asking == null) {
                busy?.let { Text(it, color = MaterialTheme.colorScheme.primary, style = MaterialTheme.typography.bodyMedium) }
                state.error?.let { Text(it, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.padding(end = 12.dp)) }
            }
            state.hint?.let { Text(it, color = MaterialTheme.colorScheme.primary, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.padding(end = 12.dp)) }
        }

        // Tabs, as in RustDesk: recent, favourites, and PCs found on this network.
        val favorites = saved.filter { it.favorite }
        Row(
            Modifier.fillMaxWidth().widthIn(max = 640.dp).align(Alignment.CenterHorizontally).padding(horizontal = 16.dp, vertical = 4.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            TabGlyph(Glyph.CLOCK, "Recent", tab == TAB_RECENT) { tab = TAB_RECENT }
            TabGlyph(Glyph.STAR, "Favorites", tab == TAB_FAVORITES) { tab = TAB_FAVORITES }
            TabGlyph(Glyph.WIFI, "On this network", tab == TAB_NEARBY) { tab = TAB_NEARBY }
            Spacer(Modifier.weight(1f))
            if (tab == TAB_NEARBY) TextButton(onClick = { if (!scanning) rescan++ }) { Text(if (scanning) "Looking…" else "Refresh") }
        }

        fun rowFor(pc: SavedPc): @Composable () -> Unit = {
            PcRow(
                name = pc.name, label = pc.label, seed = pc.key,
                online = online?.contains(pc.key), favorite = pc.favorite, hasPassword = pc.hasPassword,
                onClick = { open(pc.label, pc.name, pc) },
                onStar = { settings.updatePc(pc) { it.copy(favorite = !it.favorite) }; saved = settings.savedPcs() },
                menu = { close ->
                    DropdownMenuItem(text = { Text("Rename") }, onClick = { close(); renaming = pc })
                    DropdownMenuItem(text = { Text(if (pc.profile?.isEmpty == false) "Stream profile ✓" else "Stream profile…") }, onClick = { close(); profiling = pc })
                    if (pc.hasPassword) {
                        DropdownMenuItem(text = { Text("Forget password") }, onClick = {
                            close(); settings.updatePc(pc) { it.copy(passwordKey = null) }; saved = settings.savedPcs()
                        })
                    }
                    DropdownMenuItem(text = { Text("Remove from list") }, onClick = { close(); settings.removePc(pc); saved = settings.savedPcs() })
                },
            )
        }
        val rows: List<Pair<String, @Composable () -> Unit>> = when (tab) {
            TAB_RECENT -> saved.map { it.key to rowFor(it) }
            TAB_FAVORITES -> favorites.map { it.key to rowFor(it) }
            else -> nearby.map { f ->
                "${f.id}@${f.address}" to @Composable {
                    PcRow(
                        name = f.name, label = AccessKey.format(f.id), seed = "id:${f.id}",
                        online = true, favorite = null, hasPassword = false,
                        onClick = { open(AccessKey.format(f.id), f.name, null) },
                        onStar = null, menu = null,
                    )
                }
            }
        }
        val empty = when (tab) {
            TAB_RECENT -> "PCs you connect to show up here."
            TAB_FAVORITES -> "Tap ☆ on a PC to keep it here."
            else -> if (scanning && online == null) "Looking for PCs running OmniDeck…"
                else "No other PCs found. Open OmniDeck on your PC and use the same Wi-Fi, or type its ID above."
        }
        LazyColumn(
            Modifier.fillMaxWidth().weight(1f).widthIn(max = 640.dp).align(Alignment.CenterHorizontally),
            contentPadding = androidx.compose.foundation.layout.PaddingValues(start = 16.dp, end = 16.dp, top = 4.dp, bottom = 24.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            if (rows.isEmpty()) item {
                Text(empty, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.fillMaxWidth().padding(horizontal = 8.dp, vertical = 20.dp))
            }
            items(rows, key = { it.first }) { it.second() }
        }
    }

    renaming?.let { pc ->
        RenameDialog(pc.name, onDismiss = { renaming = null }) { newName ->
            settings.updatePc(pc) { it.copy(name = newName, renamed = true) }
            saved = settings.savedPcs()
            renaming = null
        }
    }
    profiling?.let { pc ->
        PcProfileDialog(settings, pc, onDismiss = { profiling = null }) { profile ->
            settings.updatePc(pc) { it.copy(profile = profile.takeUnless { p -> p.isEmpty }) }
            saved = settings.savedPcs()
            profiling = null
        }
    }

    asking?.let { a ->
        PasswordPrompt(
            name = a.name,
            mode = a.mode,
            busy = busy,
            error = state.error,
            onConnect = { code, remember -> state.error = null; onConnect(a.target, ConnectSecret.Code(code, remember)) },
            onDismiss = { if (busy == null) { asking = null; state.error = null } },
        )
    }
}

/**
 * Asks for a PC's password or its PIN, like RustDesk. A PC with a password takes only that, with "Remember
 * password" so this phone logs straight in next time; a PC without one takes its 6-digit PIN, which changes
 * every time OmniDeck starts, so it can't be remembered. A PC not seen yet gets one box for either.
 */
@Composable
private fun PasswordPrompt(
    name: String,
    mode: PromptMode,
    busy: String?,
    error: String?,
    onConnect: (code: String, remember: Boolean) -> Unit,
    onDismiss: () -> Unit,
) {
    var code by remember { mutableStateOf("") }
    var show by remember { mutableStateOf(false) }
    var rememberIt by remember { mutableStateOf(true) }
    val pinOnly = mode == PromptMode.PIN
    val canConnect = busy == null && if (pinOnly) code.length == 6 else code.length >= MIN_PASSWORD
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Connect to $name", maxLines = 1, overflow = TextOverflow.Ellipsis) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedTextField(
                    value = code,
                    onValueChange = { code = if (pinOnly) it.filter(Char::isDigit).take(6) else it.trim() },
                    modifier = Modifier.fillMaxWidth(),
                    label = { Text(when (mode) { PromptMode.PASSWORD -> "Password"; PromptMode.PIN -> "PIN"; PromptMode.EITHER -> "PIN or password" }) },
                    supportingText = {
                        Text(when (mode) {
                            PromptMode.PASSWORD -> "The password set on the PC in Settings › Network"
                            PromptMode.PIN -> "The 6-digit PIN on the PC's screen"
                            PromptMode.EITHER -> "The password set on the PC, or the 6-digit PIN on its screen if it has no password"
                        })
                    },
                    singleLine = true,
                    enabled = busy == null,
                    visualTransformation = if (show) VisualTransformation.None else PasswordVisualTransformation(),
                    trailingIcon = { TextButton(onClick = { show = !show }) { Text(if (show) "Hide" else "Show") } },
                    keyboardOptions = KeyboardOptions(keyboardType = if (pinOnly) KeyboardType.NumberPassword else KeyboardType.Password, imeAction = ImeAction.Go),
                    keyboardActions = KeyboardActions(onGo = { if (canConnect) onConnect(code, rememberIt && !pinOnly) }),
                )
                if (!pinOnly) {
                    Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.clickable(enabled = busy == null) { rememberIt = !rememberIt }) {
                        Checkbox(checked = rememberIt, onCheckedChange = { rememberIt = it }, enabled = busy == null)
                        Text("Remember password (always log in with one tap)", style = MaterialTheme.typography.bodyMedium)
                    }
                }
                busy?.let { Text(it, color = MaterialTheme.colorScheme.primary, style = MaterialTheme.typography.bodyMedium) }
                error?.let { Text(it, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodyMedium) }
            }
        },
        confirmButton = { Button(onClick = { onConnect(code, rememberIt && !pinOnly) }, enabled = canConnect) { Text("Connect") } },
        dismissButton = { TextButton(onClick = onDismiss, enabled = busy == null) { Text("Cancel") } },
    )
}

private const val TAB_RECENT = 0
private const val TAB_FAVORITES = 1
private const val TAB_NEARBY = 2

/** Card colours, picked from the PC's ID so each PC keeps its own. */
private val CardPalettes = listOf(
    Color(0xFF1F6F8B) to Color(0xFF0E2236),
    Color(0xFF6A3FA0) to Color(0xFF1A1236),
    Color(0xFFB0476B) to Color(0xFF331028),
    Color(0xFF2E8B6A) to Color(0xFF0E2A26),
    Color(0xFFC07A2C) to Color(0xFF34200E),
    Color(0xFF3456C8) to Color(0xFF0F1838),
)

/**
 * A PC as a full-width row, as in RustDesk: a coloured tile of its own with a monitor, a dot that's green when
 * it's on, its name and ID, "One tap" when its password is saved, a star, and a menu.
 */
@Composable
private fun PcRow(
    name: String,
    label: String,
    seed: String,
    online: Boolean?,
    favorite: Boolean?,
    hasPassword: Boolean,
    onClick: () -> Unit,
    onStar: (() -> Unit)?,
    menu: (@Composable (close: () -> Unit) -> Unit)?,
) {
    val (light, dark) = CardPalettes[Math.floorMod(seed.hashCode(), CardPalettes.size)]
    Row(
        Modifier.fillMaxWidth().clip(RoundedCornerShape(16.dp)).background(MaterialTheme.colorScheme.surface)
            .clickable(onClick = onClick).padding(start = 12.dp, top = 12.dp, bottom = 12.dp, end = 4.dp)
            .semantics(mergeDescendants = true) { contentDescription = "$name, $label" + if (online == true) ", online" else "" },
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            Modifier.size(52.dp).clip(RoundedCornerShape(12.dp)).background(Brush.linearGradient(listOf(light, dark))),
            contentAlignment = Alignment.Center,
        ) { MonitorGlyph(28.dp) }
        Column(Modifier.weight(1f).padding(start = 14.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                if (online != null) {
                    Box(Modifier.size(9.dp).clip(CircleShape).background(if (online) Color(0xFF3DDC84) else Color(0xFFFF9A3C)))
                    Spacer(Modifier.width(7.dp))
                }
                Text(name, style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold, maxLines = 1,
                    overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f, fill = false))
                if (hasPassword) {
                    Text(
                        "One tap", fontSize = 10.sp, fontWeight = FontWeight.SemiBold, color = MaterialTheme.colorScheme.primary,
                        modifier = Modifier.padding(start = 8.dp).clip(RoundedCornerShape(50))
                            .background(MaterialTheme.colorScheme.primary.copy(alpha = .14f)).padding(horizontal = 7.dp, vertical = 2.dp),
                    )
                }
            }
            Text(label, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1,
                modifier = Modifier.padding(top = 2.dp))
        }
        if (favorite != null && onStar != null) {
            Text(
                if (favorite) "★" else "☆", fontSize = 22.sp,
                color = if (favorite) Color(0xFFFFC83D) else MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.clip(CircleShape).clickable(onClick = onStar).padding(10.dp)
                    .semantics { contentDescription = if (favorite) "Remove from favorites" else "Add to favorites" },
            )
        }
        if (menu != null) {
            var open by remember { mutableStateOf(false) }
            Box {
                Text(
                    "⋮", fontSize = 22.sp, fontWeight = FontWeight.Bold,
                    modifier = Modifier.clip(CircleShape).clickable { open = true }.padding(horizontal = 14.dp, vertical = 8.dp)
                        .semantics { contentDescription = "More for $name" },
                )
                DropdownMenu(expanded = open, onDismissRequest = { open = false }) { menu { open = false } }
            }
        }
    }
}

private enum class Glyph { CLOCK, STAR, WIFI, GEAR, CLEAR, ARROW }

/** A round icon button drawn in code (the app has no icon library). */
@Composable
private fun GlyphButton(glyph: Glyph, description: String, onClick: () -> Unit) = GlyphButton(glyph, description, true, false, onClick)

@Composable
private fun GlyphButton(glyph: Glyph, description: String, enabled: Boolean = true, accent: Boolean = false, onClick: () -> Unit) {
    val color = when {
        !enabled -> MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = .35f)
        accent -> MaterialTheme.colorScheme.primary
        else -> MaterialTheme.colorScheme.onSurfaceVariant
    }
    Box(
        Modifier.size(52.dp).clip(CircleShape).clickable(enabled = enabled, onClick = onClick).semantics { contentDescription = description },
        contentAlignment = Alignment.Center,
    ) { GlyphIcon(glyph, color, if (glyph == Glyph.ARROW) 30.dp else 24.dp) }
}

/** A tab: its icon, underlined while it's chosen. */
@Composable
private fun TabGlyph(glyph: Glyph, description: String, selected: Boolean, onClick: () -> Unit) {
    val color = if (selected) MaterialTheme.colorScheme.onSurface else MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = .7f)
    Column(
        Modifier.clip(RoundedCornerShape(10.dp)).clickable(onClick = onClick).padding(horizontal = 14.dp, vertical = 8.dp)
            .semantics { contentDescription = description; this.selected = selected },
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        GlyphIcon(glyph, color, 26.dp)
        Spacer(Modifier.height(6.dp))
        Box(Modifier.size(width = 36.dp, height = 3.dp).clip(RoundedCornerShape(2.dp))
            .background(if (selected) MaterialTheme.colorScheme.primary else Color.Transparent))
    }
}

@Composable
private fun GlyphIcon(glyph: Glyph, color: Color, size: androidx.compose.ui.unit.Dp) {
    Canvas(Modifier.size(size)) {
        val w = this.size.width
        val sw = w * .09f
        val c = Offset(w / 2, w / 2)
        when (glyph) {
            Glyph.CLOCK -> {
                drawCircle(color, w * .42f, c)
                drawLine(Color.Black.copy(alpha = .75f), c, Offset(w * .5f, w * .24f), sw, cap = androidx.compose.ui.graphics.StrokeCap.Round)
                drawLine(Color.Black.copy(alpha = .75f), c, Offset(w * .68f, w * .6f), sw, cap = androidx.compose.ui.graphics.StrokeCap.Round)
            }
            Glyph.STAR -> {
                val path = androidx.compose.ui.graphics.Path()
                for (i in 0 until 10) {
                    val r = if (i % 2 == 0) w * .46f else w * .19f
                    val a = Math.toRadians(-90.0 + i * 36.0)
                    val p = Offset(c.x + r * Math.cos(a).toFloat(), c.y + r * Math.sin(a).toFloat() + w * .03f)
                    if (i == 0) path.moveTo(p.x, p.y) else path.lineTo(p.x, p.y)
                }
                path.close()
                drawPath(path, color)
            }
            Glyph.WIFI -> {
                val base = Offset(w / 2, w * .82f)
                for ((i, r) in listOf(.62f, .42f, .22f).withIndex()) {
                    drawArc(color, 225f, 90f, false, topLeft = Offset(base.x - w * r, base.y - w * r), size = Size(w * r * 2, w * r * 2),
                        style = Stroke(sw * 1.1f, cap = androidx.compose.ui.graphics.StrokeCap.Round))
                    if (i == 2) drawCircle(color, sw * .9f, base)
                }
            }
            Glyph.GEAR -> {
                for (i in 0 until 8) {
                    val a = Math.toRadians(i * 45.0)
                    drawLine(color, c, Offset(c.x + w * .46f * Math.cos(a).toFloat(), c.y + w * .46f * Math.sin(a).toFloat()), w * .16f)
                }
                drawCircle(color, w * .34f, c)
                drawCircle(Color.Black.copy(alpha = .8f), w * .13f, c)
            }
            Glyph.CLEAR -> {
                drawLine(color, Offset(w * .22f, w * .22f), Offset(w * .78f, w * .78f), sw, cap = androidx.compose.ui.graphics.StrokeCap.Round)
                drawLine(color, Offset(w * .78f, w * .22f), Offset(w * .22f, w * .78f), sw, cap = androidx.compose.ui.graphics.StrokeCap.Round)
            }
            Glyph.ARROW -> {
                drawLine(color, Offset(w * .12f, w * .5f), Offset(w * .86f, w * .5f), sw, cap = androidx.compose.ui.graphics.StrokeCap.Round)
                drawLine(color, Offset(w * .58f, w * .22f), Offset(w * .88f, w * .5f), sw, cap = androidx.compose.ui.graphics.StrokeCap.Round)
                drawLine(color, Offset(w * .58f, w * .78f), Offset(w * .88f, w * .5f), sw, cap = androidx.compose.ui.graphics.StrokeCap.Round)
            }
        }
    }
}

/** A small monitor outline. */
@Composable
private fun MonitorGlyph(glyphSize: androidx.compose.ui.unit.Dp = 20.dp) {
    Canvas(Modifier.size(glyphSize)) {
        val stroke = 1.6.dp.toPx()
        val w = size.width
        val h = size.height
        drawRoundRect(Color.White, topLeft = Offset(stroke / 2, h * .12f), size = Size(w - stroke, h * .58f),
            cornerRadius = CornerRadius(2.dp.toPx()), style = Stroke(stroke))
        drawLine(Color.White, Offset(w * .5f, h * .7f), Offset(w * .5f, h * .86f), stroke)
        drawLine(Color.White, Offset(w * .28f, h * .88f), Offset(w * .72f, h * .88f), stroke)
    }
}
