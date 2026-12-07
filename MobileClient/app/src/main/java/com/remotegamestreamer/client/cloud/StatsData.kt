package com.remotegamestreamer.client.cloud

import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject
import java.time.DayOfWeek
import java.time.Duration
import java.time.LocalDate
import java.time.OffsetDateTime
import java.time.ZoneId
import java.time.format.TextStyle
import java.util.Locale

/*
 * The play-stats file, the same JSON the PC exports and backs up to Google Drive ("omnideck-stats",
 * version 1). Times are ISO 8601 with the UTC offset. A file from the phone may have totals only
 * (the account keeps totals, the PC keeps every session).
 */

data class StatsSession(val start: String, val end: String, val runSeconds: Long, val activeSeconds: Long, val streamed: Boolean)

data class StatsGame(
    val id: String,
    val name: String,
    val pcId: String? = null,
    val pcName: String? = null,
    val playtimeSeconds: Long = 0,
    val runSeconds: Long = 0,
    val sessionCount: Int = 0,
    val lastPlayed: String? = null,
    val sessions: List<StatsSession>? = null,
    /** A small square picture of the game (Base64 PNG) from the PC, or null. */
    val icon: String? = null,
) {
    /** What the PC's rankings count: the program's running time, or the play time for totals-only entries. */
    val seconds: Long get() = maxOf(runSeconds, playtimeSeconds)
}

data class StatsDocument(val games: List<StatsGame>, val app: String = "phone", val exportedAt: String = OffsetDateTime.now().toString())

class StatsFileException(message: String) : Exception(message)

object StatsJson {
    const val FORMAT = "omnideck-stats"
    const val VERSION = 1

    fun write(doc: StatsDocument): String = JSONObject().apply {
        put("format", FORMAT)
        put("version", VERSION)
        put("exportedAt", doc.exportedAt)
        put("app", doc.app)
        put("games", JSONArray().apply {
            doc.games.forEach { g ->
                put(JSONObject().apply {
                    put("id", g.id)
                    put("name", g.name)
                    g.pcId?.let { put("pcId", it) }
                    g.pcName?.let { put("pcName", it) }
                    put("playtimeSeconds", g.playtimeSeconds)
                    put("runSeconds", g.runSeconds)
                    put("sessionCount", g.sessionCount)
                    g.lastPlayed?.let { put("lastPlayed", it) }
                    g.icon?.let { put("icon", it) }
                    g.sessions?.let { list ->
                        put("sessions", JSONArray().apply {
                            list.forEach { s ->
                                put(JSONObject().apply {
                                    put("start", s.start); put("end", s.end); put("runSeconds", s.runSeconds)
                                    put("activeSeconds", s.activeSeconds); put("streamed", s.streamed)
                                })
                            }
                        })
                    }
                })
            }
        })
    }.toString(2)

    /** Reads a stats file; [StatsFileException] says, for the user, why it can't be used. */
    fun read(json: String): StatsDocument {
        val root = try { JSONObject(json) } catch (e: JSONException) { throw StatsFileException("This isn't an OmniDeck stats file.") }
        if (root.optString("format") != FORMAT) throw StatsFileException("This isn't an OmniDeck stats file.")
        if (root.optInt("version", 1) > VERSION) throw StatsFileException("This stats file is from a newer OmniDeck. Update the app to import it.")
        val games = root.optJSONArray("games") ?: JSONArray()
        val list = (0 until games.length()).mapNotNull { i ->
            val g = games.optJSONObject(i) ?: return@mapNotNull null
            val name = g.optString("name").trim()
            if (name.isEmpty()) return@mapNotNull null
            val sessions = g.optJSONArray("sessions")?.let { arr ->
                (0 until arr.length()).mapNotNull { j ->
                    val s = arr.optJSONObject(j) ?: return@mapNotNull null
                    StatsSession(s.optString("start"), s.optString("end"), s.optLong("runSeconds"), s.optLong("activeSeconds"), s.optBoolean("streamed"))
                }
            }
            StatsGame(
                id = g.optString("id"), name = name, pcId = g.optString("pcId").ifEmpty { null }, pcName = g.optString("pcName").ifEmpty { null },
                playtimeSeconds = g.optLong("playtimeSeconds"), runSeconds = g.optLong("runSeconds"),
                sessionCount = g.optInt("sessionCount", sessions?.size ?: 0), lastPlayed = g.optString("lastPlayed").ifEmpty { null },
                sessions = sessions,
                icon = g.optString("icon").ifEmpty { null },
            )
        }
        return StatsDocument(list, root.optString("app", "pc"), root.optString("exportedAt"))
    }

    /**
     * Combines two lists: the same game on the same PC (same PC and id, or the same name where a PC isn't
     * known) becomes one entry with the larger totals and every session once. Importing a file twice, or
     * mixing account totals with a file, never counts anything twice. The same game on two PCs stays two
     * entries: [byGame] adds them up for showing.
     */
    fun merge(base: List<StatsGame>, extra: List<StatsGame>): List<StatsGame> {
        val out = base.toMutableList()
        for (g in extra) {
            val i = out.indexOfFirst {
                (it.id == g.id && it.pcId == g.pcId && g.id.isNotEmpty()) ||
                    (it.name.equals(g.name, ignoreCase = true) && (it.pcId == null || g.pcId == null || it.pcId == g.pcId))
            }
            if (i < 0) { out += g; continue }
            val a = out[i]
            val sessions = when {
                a.sessions == null -> g.sessions
                g.sessions == null -> a.sessions
                else -> (a.sessions + g.sessions).distinctBy { sessionKey(it.start) }.sortedBy { sessionKey(it.start) }
            }
            out[i] = a.copy(
                pcId = a.pcId ?: g.pcId, pcName = a.pcName ?: g.pcName,
                playtimeSeconds = maxOf(a.playtimeSeconds, g.playtimeSeconds),
                runSeconds = maxOf(a.runSeconds, g.runSeconds, sessions?.sumOf { it.runSeconds } ?: 0),
                sessionCount = maxOf(a.sessionCount, g.sessionCount, sessions?.size ?: 0),
                lastPlayed = listOfNotNull(a.lastPlayed, g.lastPlayed).maxByOrNull { sessionKey(it) },
                sessions = sessions,
                icon = a.icon ?: g.icon,
            )
        }
        return out.sortedByDescending { it.seconds }
    }

    /**
     * One entry per game for showing: the same game played on several PCs signed in to one account adds
     * up (playtime, sessions), with the PCs' names together.
     */
    fun byGame(games: List<StatsGame>): List<StatsGame> =
        games.groupBy { it.name.lowercase() }.values.map { same ->
            if (same.size == 1) same[0] else same.reduce { a, g ->
                a.copy(
                    pcId = if (a.pcId == g.pcId) a.pcId else null,
                    pcName = listOfNotNull(a.pcName, g.pcName).distinct().joinToString(" + ").ifEmpty { null },
                    playtimeSeconds = a.playtimeSeconds + g.playtimeSeconds,
                    runSeconds = a.runSeconds + g.runSeconds,
                    sessionCount = a.sessionCount + g.sessionCount,
                    lastPlayed = listOfNotNull(a.lastPlayed, g.lastPlayed).maxByOrNull { sessionKey(it) },
                    sessions = if (a.sessions == null && g.sessions == null) null
                        else ((a.sessions ?: emptyList()) + (g.sessions ?: emptyList())).sortedBy { sessionKey(it.start) },
                    icon = a.icon ?: g.icon,
                )
            }
        }.sortedByDescending { it.seconds }

    /** A session's start as whole epoch seconds, so the PC's and the phone's spellings of a time compare equal. */
    private fun sessionKey(time: String): Long =
        runCatching { OffsetDateTime.parse(time).toEpochSecond() }.getOrElse { time.hashCode().toLong() }

    /** "12 h 40 m", "35 m", "Under a minute". */
    fun formatDuration(seconds: Long): String = when {
        seconds < 60 -> if (seconds <= 0) "Not played" else "Under a minute"
        seconds < 3600 -> "${seconds / 60} m"
        else -> "${seconds / 3600} h ${(seconds % 3600) / 60} m"
    }
}


/** Seconds one game was played on one day. [key] is the name in lower case, so the same game from the account and a file lines up. */
data class DayPlay(val date: LocalDate, val key: String, val name: String, val seconds: Long)

enum class StatsPeriod(val label: String) { DAY("Today"), WEEK("This week"), MONTH("This month"), YEAR("This year"), ALL("All time") }

data class RankedGame(val key: String, val name: String, val seconds: Long, val share: Float)

/** One bar: its axis [label], a fuller [title] ("Tue 1 Dec", "March"), and seconds per game key. */
data class StatsBucket(val label: String, val seconds: Long, val title: String = label, val games: Map<String, Long> = emptyMap())

data class PeriodSummary(
    val period: StatsPeriod,
    val totalSeconds: Long,
    val previousSeconds: Long,
    val activeDays: Int,
    val dailyAverageSeconds: Long,
    val ranking: List<RankedGame>,
    val buckets: List<StatsBucket>,
)

/** Today, this week (from Monday), this month and this year, as the PC's Stats page counts them. */
object StatsPeriods {
    fun range(period: StatsPeriod, today: LocalDate): Pair<LocalDate, LocalDate> = when (period) {
        StatsPeriod.DAY -> today to today.plusDays(1)
        StatsPeriod.WEEK -> today.with(DayOfWeek.MONDAY).let { it to it.plusDays(7) }
        StatsPeriod.MONTH -> today.withDayOfMonth(1).let { it to it.plusMonths(1) }
        StatsPeriod.YEAR, StatsPeriod.ALL -> today.withDayOfYear(1).let { it to it.plusYears(1) }
    }

    private fun previous(period: StatsPeriod, today: LocalDate): Pair<LocalDate, LocalDate> = when (period) {
        StatsPeriod.DAY -> range(period, today.minusDays(1))
        StatsPeriod.WEEK -> range(period, today.minusWeeks(1))
        StatsPeriod.MONTH -> range(period, today.minusMonths(1))
        else -> range(period, today.minusYears(1))
    }

    /**
     * Days from the sessions in a stats file. A session's running time is spread evenly over its
     * span, so one that crosses midnight counts on both days (the PC does the same).
     */
    fun fromSessions(games: List<StatsGame>, zone: ZoneId = ZoneId.systemDefault()): List<DayPlay> {
        val out = HashMap<Pair<LocalDate, String>, DayPlay>()
        for (g in games) for (s in g.sessions.orEmpty()) {
            val start = runCatching { OffsetDateTime.parse(s.start).atZoneSameInstant(zone) }.getOrNull() ?: continue
            val end = runCatching { OffsetDateTime.parse(s.end).atZoneSameInstant(zone) }.getOrNull() ?: start
            val span = Duration.between(start, end).seconds.coerceAtLeast(0)
            val run = s.runSeconds.takeIf { it > 0 } ?: span
            var day = start.toLocalDate()
            while (!day.isAfter(end.toLocalDate())) {
                val from = maxOf(start, day.atStartOfDay(zone))
                val to = minOf(end, day.plusDays(1).atStartOfDay(zone))
                val part = if (span == 0L) run else run * Duration.between(from, to).seconds.coerceAtLeast(0) / span
                if (part > 0) {
                    val key = day to g.name.lowercase()
                    val was = out[key]
                    out[key] = DayPlay(day, key.second, g.name, (was?.seconds ?: 0) + part)
                }
                day = day.plusDays(1)
            }
        }
        return out.values.toList()
    }

    /** The same day and game from two sources (the account and a file) counts once: the larger. */
    fun combine(a: List<DayPlay>, b: List<DayPlay>): List<DayPlay> =
        (a + b).groupBy { it.date to it.key }.map { (_, list) -> list.maxBy { it.seconds } }

    private fun bucket(label: String, title: String, days: List<DayPlay>) =
        StatsBucket(label, days.sumOf { it.seconds }, title, days.groupBy { it.key }.mapValues { (_, l) -> l.sumOf { it.seconds } })

    private fun dayTitle(d: LocalDate) =
        "${d.dayOfWeek.getDisplayName(TextStyle.SHORT, Locale.getDefault())} ${d.dayOfMonth} ${d.month.getDisplayName(TextStyle.SHORT, Locale.getDefault())}"

    /** A day in the period [steps] back from the one holding [today] (0 = current, -1 = the one before). */
    fun shift(period: StatsPeriod, today: LocalDate, steps: Int): LocalDate = when (period) {
        StatsPeriod.DAY -> today.plusDays(steps.toLong())
        StatsPeriod.WEEK -> today.plusWeeks(steps.toLong())
        StatsPeriod.MONTH -> today.plusMonths(steps.toLong())
        else -> today.plusYears(steps.toLong())
    }

    /** How many periods back [date] is from the one holding [today] (0 = same, negative = earlier). */
    fun stepsBetween(period: StatsPeriod, today: LocalDate, date: LocalDate): Int {
        val from = range(period, today).first
        val dFrom = range(period, date).first
        val unit = when (period) {
            StatsPeriod.DAY -> java.time.temporal.ChronoUnit.DAYS
            StatsPeriod.WEEK -> java.time.temporal.ChronoUnit.WEEKS
            StatsPeriod.MONTH -> java.time.temporal.ChronoUnit.MONTHS
            else -> java.time.temporal.ChronoUnit.YEARS
        }
        return unit.between(from, dFrom).toInt()
    }

    /**
     * Where the ‹ › arrows go from [offset]: the nearest earlier and later periods that have play
     * (later falls back to the current period, 0). Null hides the arrow.
     */
    fun neighbours(period: StatsPeriod, today: LocalDate, days: List<DayPlay>, offset: Int): Pair<Int?, Int?> {
        val withData = days.filter { it.seconds > 0 }.map { stepsBetween(period, today, it.date) }.filter { it <= 0 }.toSortedSet()
        val earlier = withData.headSet(offset).lastOrNull()
        val later = withData.tailSet(offset + 1).firstOrNull()?.takeIf { it < 0 } ?: if (offset < 0) 0 else null
        return earlier to later
    }

    /**
     * Totals for the period holding [today]. [now] is the real date: a past period counts all its
     * days for the daily average, the current one only the days so far.
     */
    fun summarize(period: StatsPeriod, days: List<DayPlay>, today: LocalDate, now: LocalDate = today): PeriodSummary {
        val (from, to) = range(period, today)
        val (pFrom, pTo) = previous(period, today)
        val inRange = days.filter { !it.date.isBefore(from) && it.date.isBefore(to) }
        val total = inRange.sumOf { it.seconds }
        val ranking = inRange.groupBy { it.key }.map { (key, list) -> RankedGame(key, list.maxBy { it.seconds }.name, list.sumOf { it.seconds }, 0f) }
            .sortedByDescending { it.seconds }
            .map { it.copy(share = if (total > 0) it.seconds.toFloat() / total else 0f) }
        val activeDays = inRange.map { it.date }.distinct().size
        val elapsed = (java.time.temporal.ChronoUnit.DAYS.between(from, minOf(to, now.plusDays(1)))).coerceAtLeast(1)
        val buckets = when (period) {
            StatsPeriod.DAY -> emptyList()
            StatsPeriod.WEEK -> (0 until 7).map { i -> from.plusDays(i.toLong()).let { d -> bucket(d.dayOfWeek.getDisplayName(TextStyle.SHORT, Locale.getDefault()).take(3), dayTitle(d), inRange.filter { it.date == d }) } }
            StatsPeriod.MONTH -> (0 until from.lengthOfMonth()).map { i -> from.plusDays(i.toLong()).let { d -> bucket("${d.dayOfMonth}", dayTitle(d), inRange.filter { it.date == d }) } }
            else -> (1..12).map { m -> java.time.Month.of(m).let { month -> bucket(month.getDisplayName(TextStyle.SHORT, Locale.getDefault()).take(3), month.getDisplayName(TextStyle.FULL, Locale.getDefault()), inRange.filter { it.date.monthValue == m }) } }
        }
        return PeriodSummary(
            period, total,
            previousSeconds = days.filter { !it.date.isBefore(pFrom) && it.date.isBefore(pTo) }.sumOf { it.seconds },
            activeDays = activeDays, dailyAverageSeconds = total / elapsed, ranking = ranking, buckets = buckets,
        )
    }
}
