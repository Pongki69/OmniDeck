package com.remotegamestreamer.client

import android.app.Activity
import android.content.Context
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.remotegamestreamer.client.cloud.CloudAccount
import com.remotegamestreamer.client.cloud.CloudException
import com.remotegamestreamer.client.cloud.StatsDocument
import com.remotegamestreamer.client.cloud.StatsFileException
import com.remotegamestreamer.client.cloud.StatsGame
import com.remotegamestreamer.client.cloud.StatsJson
import com.remotegamestreamer.client.cloud.DayPlay
import com.remotegamestreamer.client.cloud.PeriodSummary
import com.remotegamestreamer.client.cloud.StatsBucket
import com.remotegamestreamer.client.cloud.StatsPeriod
import com.remotegamestreamer.client.cloud.StatsPeriods
import androidx.compose.foundation.Canvas
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.wrapContentWidth
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.graphics.asImageBitmap
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.time.LocalDate

/**
 * Settings › Account & stats: Google sign-in, the play stats the PCs upload to the account, and
 * Export / Import of the stats file (the same JSON as the PC's). Imported files and the last stats
 * from the account are kept on the phone, so they show without a connection.
 */
@Composable
internal fun AccountSection(modifier: Modifier) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val account = remember { CloudAccount(context) }
    val store = remember { LocalStats(context) }
    var user by remember { mutableStateOf(account.user) }
    var games by remember { mutableStateOf(store.load()) }
    var cloudDays by remember { mutableStateOf(store.loadDays()) }
    var period by rememberSaveable { mutableStateOf(StatsPeriod.WEEK) }
    var status by remember { mutableStateOf<String?>(null) }
    var busy by remember { mutableStateOf(false) }

    fun toast(text: String) = Toast.makeText(context, text, Toast.LENGTH_LONG).show()

    fun refresh() {
        if (busy || account.user == null) return
        busy = true
        status = "Updating…"
        scope.launch {
            try {
                val fetched = account.fetchStats()
                // Stats cached for another account (signed in before) don't mix with this one's.
                val uid = account.user?.uid.orEmpty()
                val cached = if (store.owner == null || store.owner == uid) store.load() else emptyList()
                store.owner = uid
                games = store.save(StatsJson.merge(cached, fetched.games))
                cloudDays = store.saveDays(fetched.days)
                status = "Up to date"
            } catch (e: CloudException) {
                status = e.message
                if (e.message == "Sign in again.") { account.signOut(context); user = null }
            } finally {
                busy = false
            }
        }
    }

    LaunchedEffect(Unit) { refresh() }

    val exportLauncher = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/json")) { uri ->
        LiveLayoutSession.systemPickerOpen = false
        if (uri == null) return@rememberLauncherForActivityResult
        scope.launch {
            val ok = withContext(Dispatchers.IO) {
                runCatching { context.contentResolver.openOutputStream(uri)?.use { it.write(StatsJson.write(StatsDocument(games)).toByteArray()) } != null }.getOrDefault(false)
            }
            toast(if (ok) "Exported stats for ${games.size} game${if (games.size == 1) "" else "s"}" else "Couldn't save the stats file")
        }
    }
    val importLauncher = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        LiveLayoutSession.systemPickerOpen = false
        if (uri == null) return@rememberLauncherForActivityResult
        scope.launch {
            try {
                val text = withContext(Dispatchers.IO) { context.contentResolver.openInputStream(uri)?.use { it.bufferedReader().readText() } }
                    ?: throw StatsFileException("Couldn't read the file.")
                val doc = StatsJson.read(text)
                val before = games.size
                games = store.save(StatsJson.merge(games, doc.games))
                val added = games.size - before
                toast(if (added > 0) "Imported ${doc.games.size} games ($added new)" else "Imported ${doc.games.size} games")
            } catch (e: StatsFileException) {
                toast(e.message ?: "This isn't an OmniDeck stats file.")
            }
        }
    }

    Column(modifier, verticalArrangement = Arrangement.spacedBy(16.dp)) {
        Group("Google account", Modifier.fillMaxWidth()) {
            val signedIn = user
            when {
                !account.configured -> {
                    ActionRow(EditorGlyph.ACCOUNT, "Sign in with Google", "Not set up in this build. Export and Import still work.", enabled = false, chevron = false) {}
                }
                signedIn == null -> {
                    ActionRow(EditorGlyph.ACCOUNT, "Sign in with Google", "See the play stats your PCs save to your account", enabled = !busy) {
                        val activity = context as? Activity ?: return@ActionRow
                        busy = true
                        scope.launch {
                            LiveLayoutSession.systemPickerOpen = true
                            try {
                                user = account.signIn(activity)
                                busy = false
                                refresh()
                            } catch (e: CloudException) {
                                toast(e.message ?: "Couldn't sign in.")
                                busy = false
                            } finally {
                                LiveLayoutSession.systemPickerOpen = false
                            }
                        }
                    }
                }
                else -> {
                    AccountHeader(account, signedIn)
                    ActionRow(EditorGlyph.SYNC, "Refresh", status ?: "Get the latest stats from your account", enabled = !busy) { refresh() }
                    ActionRow(EditorGlyph.SIGN_OUT, "Sign out", "Stats already on this phone stay here", chevron = false) {
                        scope.launch { account.signOut(context); user = null; status = null }
                    }
                }
            }
        }

        Group("Play stats", Modifier.fillMaxWidth()) {
            if (games.isEmpty() && cloudDays.isEmpty()) {
                Caption(if (user != null) "No play stats yet. Play a game on a PC signed in to this account, or import a stats file." else "Sign in, or import a stats file exported from OmniDeck on your PC.")
            } else {
                PeriodTabs(period) { period = it }
                val icons = remember(games) { games.associate { it.name.lowercase() to it.icon } }
                // The same game on two PCs of this account counts once, with both PCs' time.
                val shown = remember(games) { StatsJson.byGame(games) }
                if (period == StatsPeriod.ALL) {
                    Row(Modifier.fillMaxWidth().height(androidx.compose.foundation.layout.IntrinsicSize.Min).padding(vertical = 4.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        StatTile("Total playtime", StatsJson.formatDuration(shown.sumOf { it.seconds }), Modifier.weight(1f))
                        StatTile("Games", shown.size.toString(), Modifier.weight(1f))
                    }
                    val total = shown.sumOf { it.seconds }.coerceAtLeast(1)
                    GameList(shown.map { g ->
                        GameEntry(g.name.lowercase(), g.name, g.icon, g.seconds,
                            listOfNotNull("${g.seconds * 100 / total}%", g.pcName,
                                if (g.sessionCount > 0) "${g.sessionCount} session${if (g.sessionCount == 1) "" else "s"}" else null).joinToString(" · "))
                    })
                } else {
                    val days = remember(games, cloudDays) { StatsPeriods.combine(cloudDays, StatsPeriods.fromSessions(games)) }
                    // 0 = the current week/month/year; -1 the one before, and so on.
                    var offset by rememberSaveable(period) { mutableStateOf(0) }
                    val today = remember { LocalDate.now() }
                    val ref = StatsPeriods.shift(period, today, offset)
                    val summary = remember(days, period, offset) { StatsPeriods.summarize(period, days, ref, now = today) }
                    val settings = remember { AppSettings(context) }
                    var colorVersion by remember { mutableStateOf(0) }
                    var picking by remember { mutableStateOf<String?>(null) }
                    var pickerOpen by remember { mutableStateOf(false) }
                    val chartColor = remember { settings.chartColor?.let { AppSettings.parseHexColor(it) }?.let { Color(it) } }
                    val custom = remember(colorVersion) {
                        settings.gameColors.mapNotNull { (k, v) -> AppSettings.parseHexColor(v)?.let { k to Color(it) } }.toMap()
                    }
                    val colors = remember(days, chartColor, custom) { gameColors(days, chartColor, custom) }
                    PeriodStepper(period, offset, ref, today, days) { offset = it }
                    PeriodView(summary, icons, colors, offset) { key -> picking = key; pickerOpen = true }
                    if (pickerOpen) {
                        // This period's games first, then every other game played.
                        val ranked = (summary.ranking.map { it.key to it.name } + rankedGames(days)).distinctBy { it.first }
                        val items = ranked.map { (key, name) ->
                            val fallback = defaultColor(days, key, chartColor)
                            ColorItem(key, name, custom[key] ?: fallback, fallback, custom.containsKey(key))
                        }
                        GameColorDialog(items, picking, onDismiss = { pickerOpen = false }) { changed ->
                            val map = settings.gameColors.toMutableMap()
                            changed.forEach { (key, c) ->
                                if (c != null) map[key] = AppSettings.formatHexColor(c.toArgb().toLong()) else map.remove(key)
                            }
                            settings.gameColors = map
                            colorVersion++
                        }
                    }
                }
            }
        }

        Group("Stats file", Modifier.fillMaxWidth()) {
            ActionRow(EditorGlyph.UPLOAD, "Export stats", "Save a JSON file you can keep or import on your PC", enabled = games.isNotEmpty()) {
                LiveLayoutSession.systemPickerOpen = true
                exportLauncher.launch("omnideck-stats-${LocalDate.now()}.json")
            }
            ActionRow(EditorGlyph.IMPORT, "Import stats", "Open a stats file. Nothing is counted twice") {
                LiveLayoutSession.systemPickerOpen = true
                importLauncher.launch(arrayOf("application/json", "text/plain", "application/octet-stream"))
            }
        }
    }
}

@Composable
private fun AccountHeader(account: CloudAccount, user: com.remotegamestreamer.client.cloud.AccountUser) {
    val name = user.displayName ?: user.email
    val email = user.email
    Row(Modifier.fillMaxWidth().heightIn(min = 64.dp).padding(vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
        AccountAvatar(account, user, 44.dp)
        Column(Modifier.weight(1f).padding(start = 14.dp)) {
            Text(name, style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
            if (email != name) Text(email, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1)
        }
    }
}

@Composable
private fun StatTile(label: String, value: String, modifier: Modifier, note: String? = null) {
    Column(modifier.fillMaxHeight().clip(RoundedCornerShape(14.dp)).background(MaterialTheme.colorScheme.surfaceVariant).padding(12.dp)) {
        Text(label, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        Text(value, style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold, maxLines = 1)
        if (note != null) Text(note, style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 2)
    }
}

/** Today / This week / This month / This year / All time, as chips that scroll sideways on narrow screens. */
@Composable
private fun PeriodTabs(selected: StatsPeriod, onSelect: (StatsPeriod) -> Unit) {
    Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(top = 4.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        StatsPeriod.entries.forEach { p ->
            val on = p == selected
            androidx.compose.material3.Surface(
                onClick = { onSelect(p) },
                shape = RoundedCornerShape(20.dp),
                color = if (on) MaterialTheme.colorScheme.primary.copy(alpha = .18f) else MaterialTheme.colorScheme.surfaceVariant,
                modifier = Modifier.heightIn(min = 40.dp),
            ) {
                Box(Modifier.padding(horizontal = 16.dp, vertical = 10.dp), contentAlignment = Alignment.Center) {
                    Text(p.label, style = MaterialTheme.typography.labelLarge, fontWeight = if (on) FontWeight.SemiBold else FontWeight.Medium,
                        color = if (on) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
        }
    }
}

/**
 * ‹ 2025 › — steps to earlier periods. Only periods with play count: the back arrow jumps to the
 * nearest earlier one that has data (and is hidden when there's none); forward goes to the next
 * one with data, or back to the current period.
 */
@Composable
private fun PeriodStepper(period: StatsPeriod, offset: Int, ref: LocalDate, today: LocalDate, days: List<DayPlay>, onOffset: (Int) -> Unit) {
    val (earlier, later) = remember(days, period, today, offset) { StatsPeriods.neighbours(period, today, days, offset) }
    Row(Modifier.fillMaxWidth().padding(top = 8.dp), verticalAlignment = Alignment.CenterVertically) {
        StepArrow("‹", "Earlier", earlier != null) { earlier?.let(onOffset) }
        Text(periodName(period, offset, ref, today), style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold,
            textAlign = androidx.compose.ui.text.style.TextAlign.Center, modifier = Modifier.weight(1f))
        StepArrow("›", "Later", later != null) { later?.let(onOffset) }
    }
}

@Composable
private fun StepArrow(glyph: String, label: String, enabled: Boolean, onClick: () -> Unit) {
    androidx.compose.material3.Surface(
        onClick = onClick, enabled = enabled, shape = CircleShape,
        color = if (enabled) MaterialTheme.colorScheme.surfaceVariant else Color.Transparent,
        modifier = Modifier.size(44.dp).semantics { contentDescription = label },
    ) {
        Box(contentAlignment = Alignment.Center) {
            Text(glyph, fontSize = 24.sp, fontWeight = FontWeight.SemiBold,
                color = if (enabled) MaterialTheme.colorScheme.onSurface else Color.Transparent)
        }
    }
}

/** "This year" / "2025", "This month" / "November 2026", "This week" / "23 – 29 Nov", "Today" / "Yesterday" / "Thu 3 Dec". */
private fun periodName(period: StatsPeriod, offset: Int, ref: LocalDate, today: LocalDate): String {
    val loc = java.util.Locale.getDefault()
    fun mon(d: LocalDate) = d.month.getDisplayName(java.time.format.TextStyle.SHORT, loc)
    return when (period) {
        StatsPeriod.DAY -> when (offset) { 0 -> "Today"; -1 -> "Yesterday"
            else -> "${ref.dayOfWeek.getDisplayName(java.time.format.TextStyle.SHORT, loc)} ${ref.dayOfMonth} ${mon(ref)}" + if (ref.year != today.year) " ${ref.year}" else "" }
        StatsPeriod.WEEK -> when (offset) { 0 -> "This week"; -1 -> "Last week"
            else -> StatsPeriods.range(period, ref).let { (a, b) -> val e = b.minusDays(1)
                (if (a.month == e.month) "${a.dayOfMonth}" else "${a.dayOfMonth} ${mon(a)}") + " – ${e.dayOfMonth} ${mon(e)}" + if (e.year != today.year) " ${e.year}" else "" } }
        StatsPeriod.MONTH -> if (offset == 0) "This month" else "${ref.month.getDisplayName(java.time.format.TextStyle.FULL, loc)} ${ref.year}"
        else -> if (offset == 0) "This year (${ref.year})" else "${ref.year}"
    }
}

/** One period: its totals, a bar chart, and the games ranked by time. */
@Composable
private fun PeriodView(summary: PeriodSummary, icons: Map<String, String?>, colors: Map<String, Color>, offset: Int = 0, onColours: (String?) -> Unit = {}) {
    // The game picked in the list; its days light up on the chart.
    var highlight by remember(summary.period, offset) { mutableStateOf<String?>(null) }
    Row(Modifier.fillMaxWidth().height(androidx.compose.foundation.layout.IntrinsicSize.Min).padding(vertical = 4.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
        StatTile("Total playtime", StatsJson.formatDuration(summary.totalSeconds), Modifier.weight(1f), change(summary, offset))
        if (summary.period == StatsPeriod.DAY) StatTile("Games", summary.ranking.size.toString(), Modifier.weight(1f))
        else StatTile("Daily average", StatsJson.formatDuration(summary.dailyAverageSeconds), Modifier.weight(1f), "${summary.activeDays} day${if (summary.activeDays == 1) "" else "s"} played")
    }
    val chart = summary.buckets.isNotEmpty() && summary.totalSeconds > 0
    if (chart) BarChart(summary.period, summary.buckets, summary.ranking, colors, highlight, onClearHighlight = { highlight = null },
        onColours = { onColours(highlight) })
    if (summary.ranking.isEmpty()) {
        Caption(if (offset != 0) "Nothing played in this period." else when (summary.period) {
            StatsPeriod.DAY -> "Nothing played today yet."
            StatsPeriod.WEEK -> "Nothing played this week yet."
            StatsPeriod.MONTH -> "Nothing played this month yet."
            else -> "Nothing played this year yet."
        })
        return
    }
    GameList(
        summary.ranking.map { g -> GameEntry(g.key, g.name, icons[g.key], g.seconds, "${(g.share * 100).toInt()}% of the time", if (chart) colors[g.key] ?: OtherColor else null) },
        highlight = highlight,
        onPick = if (chart) ({ key -> highlight = if (highlight == key) null else key }) else null,
    )
}

/** "2 h 10 m more than last week", or null with nothing to compare. */
private fun change(s: PeriodSummary, offset: Int = 0): String? {
    if (s.previousSeconds == 0L && s.totalSeconds == 0L) return null
    val last = if (offset != 0) when (s.period) { StatsPeriod.DAY -> "the day before"; StatsPeriod.WEEK -> "the week before"; StatsPeriod.MONTH -> "the month before"; else -> "the year before" }
        else when (s.period) { StatsPeriod.DAY -> "yesterday"; StatsPeriod.WEEK -> "last week"; StatsPeriod.MONTH -> "last month"; else -> "last year" }
    val diff = s.totalSeconds - s.previousSeconds
    if (s.previousSeconds == 0L) return "Nothing played $last"
    if (kotlin.math.abs(diff) < 60) return "Same as $last"
    return StatsJson.formatDuration(kotlin.math.abs(diff)) + (if (diff > 0) " more than " else " less than ") + last
}

/** The first four slots of the chart palette (validated on the card colour), then a muted slate for every other game ("Other"). */
private val SeriesColors = listOf(Color(0xFF338CED), Color(0xFFE76624), Color(0xFF00A888), Color(0xFFD28E05))
private val OtherColor = Color(0xFF7C8DA6)

/**
 * A colour per game, by all-time playtime, so a game keeps its colour on every tab. The four
 * most-played get a colour; the rest share grey ("Other").
 */
/** Every game played, most played first (all time), with its name. */
private fun rankedGames(days: List<DayPlay>): List<Pair<String, String>> =
    days.groupBy { it.key }.entries.sortedByDescending { (_, l) -> l.sumOf { it.seconds } }.map { (k, l) -> k to l.first().name }

/** The colour a game gets without one of its own: by its all-time rank, grey past the palette. */
private fun defaultColor(days: List<DayPlay>, key: String, main: Color?): Color {
    val palette = if (main != null) listOf(main) + SeriesColors.drop(1) else SeriesColors
    return palette.getOrNull(rankedGames(days).indexOfFirst { it.first == key }) ?: OtherColor
}

/**
 * [main]: an older single chart colour, for the most-played game. [custom]: colours chosen per game, which win
 * over the palette; games with neither share grey ("Other").
 */
private fun gameColors(days: List<DayPlay>, main: Color? = null, custom: Map<String, Color> = emptyMap()): Map<String, Color> {
    val palette = if (main != null) listOf(main) + SeriesColors.drop(1) else SeriesColors
    val out = LinkedHashMap<String, Color>()
    rankedGames(days).forEachIndexed { i, (key, _) -> (custom[key] ?: palette.getOrNull(i))?.let { out[key] = it } }
    return out
}

/**
 * Bars per day of the week or month, or per month of the year. Each bar is split by game in the
 * games' colours (the list below is the legend), with its time written above. Tapping a bar lists
 * what was played that day.
 */
@Composable
private fun BarChart(period: StatsPeriod, buckets: List<StatsBucket>, ranking: List<com.remotegamestreamer.client.cloud.RankedGame>, colors: Map<String, Color>,
                     highlight: String? = null, onClearHighlight: () -> Unit = {}, onColours: () -> Unit = {}) {
    val track = MaterialTheme.colorScheme.surfaceVariant
    val muted = MaterialTheme.colorScheme.onSurfaceVariant
    val strong = MaterialTheme.colorScheme.onSurface
    val max = (if (highlight != null) buckets.maxOf { it.games[highlight] ?: 0 } else buckets.maxOf { it.seconds }).coerceAtLeast(1)
    val names = remember(ranking) { ranking.associate { it.key to it.name } }
    var selected by remember(buckets) { mutableStateOf(-1) }
    val title = when (period) { StatsPeriod.YEAR -> "Playtime per month"; else -> "Playtime per day" }
    Column(Modifier.fillMaxWidth().padding(top = 12.dp, bottom = 8.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(bottom = 10.dp)) {
            Text(title, style = MaterialTheme.typography.labelLarge, color = muted, modifier = Modifier.weight(1f))
            if (highlight == null) Text("Tap a bar for details", style = MaterialTheme.typography.labelSmall, color = muted)
            // The colour picker, on the game picked in the list (if any).
            Text("Colours", style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.primary,
                modifier = Modifier.padding(start = 10.dp).clip(RoundedCornerShape(8.dp)).clickable(onClick = onColours).padding(horizontal = 6.dp, vertical = 4.dp))
        }
        // Which game the chart is showing, when one is picked in the list.
        if (highlight != null) {
            val hc = colors[highlight] ?: OtherColor
            val days = buckets.count { (it.games[highlight] ?: 0) > 0 }
            Row(Modifier.fillMaxWidth().padding(bottom = 10.dp).clip(RoundedCornerShape(12.dp)).background(track).clickable(onClick = onClearHighlight)
                .padding(horizontal = 12.dp, vertical = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                Box(Modifier.size(10.dp).clip(RoundedCornerShape(3.dp)).background(hc))
                Text("${names[highlight] ?: highlight} · ${if (period == StatsPeriod.YEAR) "$days month" else "$days day"}${if (days == 1) "" else "s"}",
                    style = MaterialTheme.typography.labelLarge, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f).padding(start = 8.dp))
                Text("Show all games", style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.primary)
            }
        }
        androidx.compose.foundation.layout.BoxWithConstraints(Modifier.fillMaxWidth()) {
            val slot = maxWidth / buckets.size
            val barW = minOf(slot * .62f, 28.dp)
            Row(Modifier.fillMaxWidth()) {
                buckets.forEachIndexed { i, b ->
                    // With a game picked, the label is that game's time on the day.
                    val shownSec = if (highlight != null) b.games[highlight] ?: 0 else b.seconds
                    val top = highlight == null && b.seconds == max && b.seconds > 0
                    val on = i == selected
                    val text = when {
                        shownSec <= 0 -> ""
                        slot >= 46.dp -> barTime(shownSec, short = false)
                        slot >= 26.dp -> barTime(shownSec, short = true)
                        top || on || highlight != null -> barTime(shownSec, short = true)
                        else -> ""
                    }
                    Column(
                        Modifier.weight(1f).clickable(enabled = b.seconds > 0, indication = null,
                            interactionSource = remember { androidx.compose.foundation.interaction.MutableInteractionSource() }) { selected = if (on) -1 else i },
                        horizontalAlignment = Alignment.CenterHorizontally,
                    ) {
                        Text(text, style = MaterialTheme.typography.labelSmall, fontWeight = if (top || on) FontWeight.SemiBold else FontWeight.Normal,
                            color = if (top || on || (highlight != null && shownSec > 0)) strong else muted, maxLines = 1, softWrap = false,
                            modifier = Modifier.wrapContentWidth(unbounded = true).padding(bottom = 4.dp))
                        val dim = (selected >= 0 && !on) || highlight != null
                        Box(Modifier.width(barW).height(110.dp).clip(RoundedCornerShape(barW / 2)).background(track), contentAlignment = Alignment.BottomCenter) {
                            if ((if (highlight != null) b.games[highlight] ?: 0 else b.seconds) > 0) {
                                val fraction = ((if (highlight != null) b.games[highlight] ?: 0 else b.seconds).toFloat() / max).coerceIn(0f, 1f)
                                // Coloured games bottom-up in palette order, "Other" on top; 2 dp gaps between.
                                // With a game picked, it sits at the bottom in full colour and the rest fades.
                                val parts: List<Pair<Color, Long>> = if (highlight != null) {
                                    listOf((colors[highlight] ?: OtherColor) to (b.games[highlight] ?: 0))
                                } else {
                                    b.games.entries.groupBy { colors[it.key] ?: OtherColor }
                                        .mapValues { (_, l) -> l.sumOf { it.value } }
                                        .entries.sortedBy { (c, _) -> colors.values.indexOf(c).let { if (it < 0) Int.MAX_VALUE else it } }
                                        .reversed().map { it.key to it.value }
                                }
                                Column(Modifier.fillMaxWidth().heightIn(min = barW).fillMaxHeight(fraction).clip(RoundedCornerShape(barW / 2)),
                                    verticalArrangement = Arrangement.spacedBy(2.dp)) {
                                    parts.forEach { (c, sec) ->
                                        val picked = highlight != null && c != track
                                        val fill = when {
                                            picked -> c
                                            highlight != null -> muted.copy(alpha = .22f)
                                            dim -> c.copy(alpha = .35f)
                                            else -> c
                                        }
                                        Box(Modifier.fillMaxWidth().weight(sec.coerceAtLeast(1).toFloat()).background(fill))
                                    }
                                }
                            }
                        }
                        val show = buckets.size <= 12 || i == 0 || (i + 1) % 5 == 0 || on
                        Text(if (show) b.label else "", style = MaterialTheme.typography.labelSmall, color = if (on) strong else muted, maxLines = 1,
                            softWrap = false, modifier = Modifier.wrapContentWidth(unbounded = true).padding(top = 6.dp))
                    }
                }
            }
        }
        // What the tapped bar is made of.
        buckets.getOrNull(selected)?.let { b ->
            Column(Modifier.fillMaxWidth().padding(top = 12.dp).clip(RoundedCornerShape(14.dp)).background(track).padding(12.dp)) {
                Row {
                    Text(b.title, style = MaterialTheme.typography.labelLarge, fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
                    Text(StatsJson.formatDuration(b.seconds), style = MaterialTheme.typography.labelLarge, fontWeight = FontWeight.SemiBold)
                }
                b.games.entries.sortedByDescending { it.value }.forEach { (key, sec) ->
                    Row(Modifier.padding(top = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                        Box(Modifier.size(10.dp).clip(RoundedCornerShape(3.dp)).background(colors[key] ?: OtherColor))
                        Text(names[key] ?: key, style = MaterialTheme.typography.bodySmall, maxLines = 1, overflow = TextOverflow.Ellipsis,
                            fontWeight = if (key == highlight) FontWeight.Bold else FontWeight.Normal,
                            modifier = Modifier.weight(1f).padding(start = 8.dp))
                        Text(StatsJson.formatDuration(sec), style = MaterialTheme.typography.bodySmall, color = muted)
                    }
                }
            }
        }
    }
}

/** "3h 15m", "45m", or short: "3.3h", "45m". */
private fun barTime(seconds: Long, short: Boolean): String {
    val m = seconds / 60
    return when {
        m < 1 -> "<1m"
        m < 60 -> "${m}m"
        m % 60 == 0L -> "${m / 60}h"
        short -> String.format(java.util.Locale.US, "%.1fh", m / 60.0).replace(".0h", "h")
        else -> "${m / 60}h ${m % 60}m"
    }
}

/** The game's picture from the PC, or its initials on a colour tile when there's none. */
@Composable
private fun GameIcon(icon: String?, name: String) {
    val bitmap = remember(icon) {
        icon?.let { data ->
            runCatching {
                val bytes = android.util.Base64.decode(data, android.util.Base64.DEFAULT)
                android.graphics.BitmapFactory.decodeByteArray(bytes, 0, bytes.size)?.asImageBitmap()
            }.getOrNull()
        }
    }
    val shape = RoundedCornerShape(12.dp)
    if (bitmap != null) {
        androidx.compose.foundation.Image(bitmap, contentDescription = null, modifier = Modifier.size(44.dp).clip(shape), contentScale = androidx.compose.ui.layout.ContentScale.Crop)
    } else {
        val palettes = listOf(Color(0xFF1F6F8B) to Color(0xFF0E2236), Color(0xFF6A3FA0) to Color(0xFF1A1236), Color(0xFFB0476B) to Color(0xFF331028),
            Color(0xFF2E8B6A) to Color(0xFF0E2A26), Color(0xFFC07A2C) to Color(0xFF34200E), Color(0xFF3456C8) to Color(0xFF0F1838))
        val (light, dark) = palettes[Math.floorMod(name.lowercase().hashCode(), palettes.size)]
        val initials = name.split(' ', ':', '-').filter { it.isNotBlank() }.take(2).joinToString("") { it.take(1) }.uppercase()
        Box(Modifier.size(44.dp).clip(shape).background(Brush.linearGradient(listOf(light, dark))), contentAlignment = Alignment.Center) {
            Text(initials, color = Color.White, fontWeight = FontWeight.Bold, fontSize = 15.sp, maxLines = 1)
        }
    }
}

data class GameEntry(val key: String, val name: String, val icon: String?, val seconds: Long, val detail: String, val swatch: Color? = null)

private const val LIST_PREVIEW = 6

/**
 * Every game, ranked: the first six, then "Show all N games". A search box finds any game by
 * name. With [onPick], tapping a game highlights it (on the chart above); tapping it again clears.
 */
@Composable
private fun GameList(entries: List<GameEntry>, highlight: String? = null, onPick: ((String) -> Unit)? = null) {
    var expanded by rememberSaveable { mutableStateOf(false) }
    var query by rememberSaveable { mutableStateOf("") }
    val best = (entries.maxOfOrNull { it.seconds } ?: 1L).coerceAtLeast(1)
    val ranked = entries.withIndex().toList()
    if (entries.size > LIST_PREVIEW) {
        androidx.compose.material3.OutlinedTextField(
            value = query, onValueChange = { query = it }, singleLine = true,
            placeholder = { Text("Search ${entries.size} games") },
            leadingIcon = { SearchGlyph() },
            trailingIcon = if (query.isNotEmpty()) ({ androidx.compose.material3.TextButton(onClick = { query = "" }) { Text("Clear") } }) else null,
            shape = RoundedCornerShape(14.dp),
            modifier = Modifier.fillMaxWidth().padding(top = 8.dp, bottom = 4.dp),
        )
    }
    val searching = query.isNotBlank()
    val shown = when {
        searching -> ranked.filter { it.value.name.contains(query.trim(), ignoreCase = true) }
        expanded -> ranked
        // Keep a picked game in view even when it's past the first six.
        else -> ranked.take(LIST_PREVIEW) + ranked.drop(LIST_PREVIEW).filter { it.value.key == highlight }
    }
    if (searching && shown.isEmpty()) Caption("No game matches \"${query.trim()}\".")
    shown.forEach { (i, e) ->
        GameRow(i + 1, e.name, e.icon, StatsJson.formatDuration(e.seconds), e.detail, e.seconds.toFloat() / best, e.swatch,
            selected = e.key == highlight, onClick = onPick?.let { pick -> { pick(e.key) } })
    }
    if (!searching && entries.size > LIST_PREVIEW) {
        androidx.compose.material3.TextButton(onClick = { expanded = !expanded }, modifier = Modifier.fillMaxWidth()) {
            Text(if (expanded) "Show fewer" else "Show all ${entries.size} games", fontWeight = FontWeight.SemiBold)
        }
    }
    if (onPick != null) Caption("Tap a game to see the days you played it.")
}

/** A small magnifier for the search box, drawn so no icon library is needed. */
@Composable
private fun SearchGlyph() {
    val c = MaterialTheme.colorScheme.onSurfaceVariant
    Canvas(Modifier.size(18.dp)) {
        val r = size.minDimension * .32f
        val center = androidx.compose.ui.geometry.Offset(size.width * .42f, size.height * .42f)
        drawCircle(c, r, center, style = androidx.compose.ui.graphics.drawscope.Stroke(width = 2.dp.toPx()))
        drawLine(c, androidx.compose.ui.geometry.Offset(center.x + r * .72f, center.y + r * .72f),
            androidx.compose.ui.geometry.Offset(size.width * .92f, size.height * .92f), 2.dp.toPx(), androidx.compose.ui.graphics.StrokeCap.Round)
    }
}

/** One game: rank, picture, name, a detail line, its time and a bar against the top game. */
@Composable
private fun GameRow(rank: Int, name: String, icon: String?, time: String, detail: String, fraction: Float, swatch: Color? = null,
                    selected: Boolean = false, onClick: (() -> Unit)? = null) {
    val base = Modifier.fillMaxWidth().clip(RoundedCornerShape(14.dp))
        .then(if (selected) Modifier.background(MaterialTheme.colorScheme.primary.copy(alpha = .12f)) else Modifier)
        .then(if (onClick != null) Modifier.clickable(onClick = onClick) else Modifier)
    Row(base.padding(vertical = 6.dp, horizontal = if (selected) 8.dp else 0.dp), verticalAlignment = Alignment.CenterVertically) {
        Text("$rank", style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.widthIn(min = 22.dp))
        GameIcon(icon, name)
        Column(Modifier.weight(1f).padding(start = 14.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(name, Modifier.weight(1f), style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text(time, style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.primary, modifier = Modifier.padding(start = 8.dp))
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
                if (swatch != null) Box(Modifier.padding(end = 6.dp).size(10.dp).clip(RoundedCornerShape(3.dp)).background(swatch))
                Text(detail, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1)
            }
            Box(Modifier.padding(top = 6.dp).fillMaxWidth().height(4.dp).clip(CircleShape).background(MaterialTheme.colorScheme.surfaceVariant)) {
                Box(Modifier.fillMaxWidth(fraction.coerceIn(0f, 1f)).height(4.dp).clip(CircleShape).background(swatch ?: MaterialTheme.colorScheme.primary))
            }
        }
    }
}

/** The stats kept on the phone: imported files merged with the latest from the account. */
private class LocalStats(context: Context) {
    private val file = File(context.filesDir, "play-stats.json")
    private val ownerFile = File(context.filesDir, "play-stats-owner.txt")

    /** The account (uid) whose stats are cached, or null before the first fetch. */
    var owner: String?
        get() = runCatching { ownerFile.readText().trim().ifEmpty { null } }.getOrNull()
        set(v) { runCatching { ownerFile.writeText(v.orEmpty()) } }

    private val daysFile = File(context.filesDir, "play-days.json")

    /** The account's day-by-day play, as last fetched. */
    fun loadDays(): List<DayPlay> = runCatching {
        val arr = org.json.JSONArray(daysFile.readText())
        (0 until arr.length()).map { i -> arr.getJSONObject(i).let { DayPlay(LocalDate.parse(it.getString("date")), it.getString("key"), it.getString("name"), it.getLong("seconds")) } }
    }.getOrDefault(emptyList())

    fun saveDays(days: List<DayPlay>): List<DayPlay> {
        runCatching {
            val arr = org.json.JSONArray()
            days.forEach { d -> arr.put(org.json.JSONObject().put("date", d.date.toString()).put("key", d.key).put("name", d.name).put("seconds", d.seconds)) }
            daysFile.writeText(arr.toString())
        }
        return days
    }

    fun load(): List<StatsGame> = runCatching { StatsJson.read(file.readText()).games.sortedByDescending { it.seconds } }.getOrDefault(emptyList())

    fun save(games: List<StatsGame>): List<StatsGame> {
        runCatching { file.writeText(StatsJson.write(StatsDocument(games))) }
        return games
    }
}
