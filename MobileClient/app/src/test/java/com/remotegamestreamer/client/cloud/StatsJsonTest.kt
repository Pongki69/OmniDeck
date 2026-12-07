package com.remotegamestreamer.client.cloud

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Test

class StatsJsonTest {
    /** As the PC writes it (System.Text.Json, camelCase, 7-digit fractions and the local offset). */
    private val pcFile = """
        {
          "format": "omnideck-stats",
          "version": 1,
          "exportedAt": "2026-12-06T21:00:00.1234567+08:00",
          "app": "pc",
          "games": [
            { "id": "a1", "name": "Halo", "pcId": "482913075", "pcName": "DESK", "playtimeSeconds": 3000, "runSeconds": 3600,
              "sessionCount": 2, "lastPlayed": "2026-12-02T21:00:00+08:00",
              "sessions": [
                { "start": "2026-12-01T20:00:00+08:00", "end": "2026-12-01T20:30:00+08:00", "runSeconds": 1800, "activeSeconds": 1500, "streamed": true },
                { "start": "2026-12-02T20:30:00.0000000+08:00", "end": "2026-12-02T21:00:00+08:00", "runSeconds": 1800, "activeSeconds": 1500, "streamed": false }
              ] },
            { "id": "b2", "name": "  ", "playtimeSeconds": 10 }
          ]
        }
    """.trimIndent()

    @Test
    fun readsThePcsFileAndSkipsNamelessGames() {
        val doc = StatsJson.read(pcFile)
        assertEquals("pc", doc.app)
        val halo = doc.games.single()
        assertEquals("Halo", halo.name)
        assertEquals("482913075", halo.pcId)
        assertEquals(3600L, halo.seconds)
        assertEquals(2, halo.sessions!!.size)
        assertEquals(true, halo.sessions!![0].streamed)
    }

    @Test
    fun writeThenReadKeepsEverything() {
        val doc = StatsJson.read(pcFile)
        assertEquals(doc.games, StatsJson.read(StatsJson.write(doc)).games)
    }

    @Test
    fun mergingTheSameFileTwiceCountsNothingTwice() {
        val games = StatsJson.read(pcFile).games
        val merged = StatsJson.merge(games, games)
        assertEquals(1, merged.size)
        assertEquals(2, merged[0].sessions!!.size)
        assertEquals(3600L, merged[0].runSeconds)
    }

    @Test
    fun sessionsWrittenDifferentlyForTheSameMomentAreOneSession() {
        val a = StatsGame("x", "Halo", sessions = listOf(StatsSession("2026-12-01T12:00:00Z", "2026-12-01T13:00:00Z", 3600, 3600, false)))
        val b = StatsGame("y", "halo", sessions = listOf(StatsSession("2026-12-01T20:00:00.0000000+08:00", "2026-12-01T21:00:00+08:00", 3600, 3600, false)))
        assertEquals(1, StatsJson.merge(listOf(a), listOf(b)).single().sessions!!.size)
    }

    @Test
    fun accountTotalsAndAFileCombineToTheLargerTotals() {
        val fromAccount = StatsGame("a1", "Halo", pcId = "482913075", pcName = "DESK", playtimeSeconds = 9000, runSeconds = 9600, sessionCount = 7)
        val merged = StatsJson.merge(listOf(fromAccount), StatsJson.read(pcFile).games).single()
        assertEquals(9600L, merged.runSeconds)
        assertEquals(7, merged.sessionCount)
        assertEquals(2, merged.sessions!!.size)
    }

    @Test
    fun theSameGameOnTwoPcsOfOneAccountAddsUp() {
        val desk = StatsGame("a1", "Halo", pcId = "111", pcName = "DESK", playtimeSeconds = 3600, sessionCount = 2)
        val laptop = StatsGame("b7", "Halo", pcId = "222", pcName = "LAPTOP", playtimeSeconds = 1800, sessionCount = 1)
        val stored = StatsJson.merge(emptyList(), listOf(desk, laptop))
        assertEquals(2, stored.size) // kept apart, so a later fetch updates each PC's own entry
        // Fetching again doesn't count anything twice.
        assertEquals(2, StatsJson.merge(stored, listOf(desk, laptop)).size)
        val shown = StatsJson.byGame(stored).single()
        assertEquals(5400L, shown.seconds)
        assertEquals(3, shown.sessionCount)
        assertEquals("DESK + LAPTOP", shown.pcName)
    }

    @Test
    fun rejectsFilesThatArentStatsFiles() {
        assertThrows(StatsFileException::class.java) { StatsJson.read("not json") }
        assertThrows(StatsFileException::class.java) { StatsJson.read("""{"format":"other"}""") }
        assertThrows(StatsFileException::class.java) { StatsJson.read("""{"format":"omnideck-stats","version":2}""") }
    }

    @Test
    fun totalsOnlyGamesHaveNoSessions() {
        val doc = StatsJson.read(StatsJson.write(StatsDocument(listOf(StatsGame("a", "Forza", playtimeSeconds = 60)))))
        assertNull(doc.games.single().sessions)
        assertEquals("1 m", StatsJson.formatDuration(60))
        assertEquals("2 h 5 m", StatsJson.formatDuration(7500))
    }

    @Test
    fun keepsTheGamesIconThroughAFileAndAMerge() {
        val written = StatsJson.write(StatsDocument(listOf(StatsGame("a", "Halo", playtimeSeconds = 60, icon = "iVBORw0KGgo="))))
        assertEquals("iVBORw0KGgo=", StatsJson.read(written).games[0].icon)
        val merged = StatsJson.merge(listOf(StatsGame("x", "Halo", playtimeSeconds = 10)), listOf(StatsGame("a", "HALO", playtimeSeconds = 60, icon = "abc=")))
        assertEquals("abc=", merged.single().icon)
        assertNull(StatsJson.read(StatsJson.write(StatsDocument(listOf(StatsGame("b", "Forza"))))).games[0].icon)
    }
}
