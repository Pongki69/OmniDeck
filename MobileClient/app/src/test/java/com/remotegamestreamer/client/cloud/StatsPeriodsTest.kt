package com.remotegamestreamer.client.cloud

import org.junit.Assert.assertEquals
import org.junit.Test
import java.time.LocalDate
import java.time.ZoneOffset

class StatsPeriodsTest {
    private val zone = ZoneOffset.ofHours(8)
    // Wednesday 9 December 2026.
    private val today = LocalDate.of(2026, 12, 9)

    private fun day(d: String, name: String, seconds: Long) = DayPlay(LocalDate.parse(d), name.lowercase(), name, seconds)

    @Test
    fun weeksStartOnMondayAndMonthsAndYearsOnTheFirst() {
        assertEquals(LocalDate.of(2026, 12, 7) to LocalDate.of(2026, 12, 14), StatsPeriods.range(StatsPeriod.WEEK, today))
        assertEquals(LocalDate.of(2026, 12, 1) to LocalDate.of(2027, 1, 1), StatsPeriods.range(StatsPeriod.MONTH, today))
        assertEquals(LocalDate.of(2026, 1, 1) to LocalDate.of(2027, 1, 1), StatsPeriods.range(StatsPeriod.YEAR, today))
        assertEquals(today to today.plusDays(1), StatsPeriods.range(StatsPeriod.DAY, today))
    }

    @Test
    fun aSessionOverMidnightCountsOnBothDays() {
        val game = StatsGame("a", "Halo", sessions = listOf(
            StatsSession("2026-12-08T23:00:00+08:00", "2026-12-09T01:00:00+08:00", 7200, 7000, false)))
        val days = StatsPeriods.fromSessions(listOf(game), zone).sortedBy { it.date }
        assertEquals(listOf(LocalDate.of(2026, 12, 8), LocalDate.of(2026, 12, 9)), days.map { it.date })
        assertEquals(listOf(3600L, 3600L), days.map { it.seconds })
        assertEquals("halo", days[0].key)
    }

    @Test
    fun theSameDayFromTwoSourcesCountsOnce() {
        val cloud = listOf(day("2026-12-09", "Halo", 3600))
        val file = listOf(day("2026-12-09", "HALO", 1800), day("2026-12-08", "Halo", 600))
        val combined = StatsPeriods.combine(cloud, file).sortedBy { it.date }
        assertEquals(listOf(600L, 3600L), combined.map { it.seconds })
    }

    @Test
    fun summarizesAWeekWithRankingBucketsAndLastWeek() {
        val days = listOf(
            day("2026-12-07", "Halo", 3600), day("2026-12-09", "Halo", 1800), day("2026-12-09", "Forza", 1800),
            day("2026-12-01", "Halo", 900), // last week
            day("2026-11-30", "Forza", 100), // last week too (Monday)
            day("2026-12-14", "Halo", 999), // next week: ignored
        )
        val s = StatsPeriods.summarize(StatsPeriod.WEEK, days, today)
        assertEquals(7200L, s.totalSeconds)
        assertEquals(1000L, s.previousSeconds)
        assertEquals(2, s.activeDays)
        assertEquals(7200L / 3, s.dailyAverageSeconds) // Monday to Wednesday so far
        assertEquals(listOf("Halo", "Forza"), s.ranking.map { it.name })
        assertEquals(.75f, s.ranking[0].share, 1e-4f)
        assertEquals(7, s.buckets.size)
        assertEquals(listOf(3600L, 0L, 3600L, 0L, 0L, 0L, 0L), s.buckets.map { it.seconds })
        assertEquals(mapOf("halo" to 1800L, "forza" to 1800L), s.buckets[2].games)
    }

    @Test
    fun monthHasADayPerBucketAndYearAMonthPerBucket() {
        val days = listOf(day("2026-12-09", "Halo", 60), day("2026-03-02", "Halo", 120))
        val month = StatsPeriods.summarize(StatsPeriod.MONTH, days, today)
        assertEquals(31, month.buckets.size)
        assertEquals(60L, month.buckets[8].seconds)
        val year = StatsPeriods.summarize(StatsPeriod.YEAR, days, today)
        assertEquals(12, year.buckets.size)
        assertEquals(120L, year.buckets[2].seconds)
        assertEquals(180L, year.totalSeconds)
        assertEquals(0, StatsPeriods.summarize(StatsPeriod.DAY, days, today).buckets.size)
    }

    @Test
    fun stepsBackToEarlierPeriodsAndAveragesThemOverEveryDay() {
        assertEquals(LocalDate.of(2025, 12, 9), StatsPeriods.shift(StatsPeriod.YEAR, today, -1))
        assertEquals(LocalDate.of(2026, 11, 9), StatsPeriods.shift(StatsPeriod.MONTH, today, -1))
        assertEquals(LocalDate.of(2026, 12, 2), StatsPeriods.shift(StatsPeriod.WEEK, today, -1))
        val days = listOf(day("2026-11-03", "Halo", 3000), day("2026-12-09", "Halo", 60))
        val november = StatsPeriods.summarize(StatsPeriod.MONTH, days, StatsPeriods.shift(StatsPeriod.MONTH, today, -1), now = today)
        assertEquals(3000L, november.totalSeconds)
        assertEquals(100L, november.dailyAverageSeconds) // all 30 days of November
        assertEquals(60L, StatsPeriods.summarize(StatsPeriod.MONTH, days, today).totalSeconds)
    }

    @Test
    fun arrowsSkipYearsWithNoPlay() {
        val days = listOf(day("2026-03-01", "Halo", 60), day("2025-05-01", "Halo", 60), day("2023-07-01", "Halo", 60))
        assertEquals(-1 to null, StatsPeriods.neighbours(StatsPeriod.YEAR, today, days, 0))   // 2026 -> 2025; nothing later
        assertEquals(-3 to 0, StatsPeriods.neighbours(StatsPeriod.YEAR, today, days, -1))     // 2025 -> 2023 (2024 skipped); later -> now
        assertEquals(null to -1, StatsPeriods.neighbours(StatsPeriod.YEAR, today, days, -3))  // 2023: no older; later -> 2025
        assertEquals(null to null, StatsPeriods.neighbours(StatsPeriod.YEAR, today, listOf(day("2026-01-01", "Halo", 60)), 0))
    }
}
