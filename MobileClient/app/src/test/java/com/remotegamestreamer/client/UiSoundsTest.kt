package com.remotegamestreamer.client

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class UiSoundsTest {
    private fun peak(wav: ByteArray): Int {
        var max = 0
        var i = 44
        while (i + 1 < wav.size) {
            val v = (wav[i].toInt() and 0xFF) or (wav[i + 1].toInt() shl 8)
            max = maxOf(max, kotlin.math.abs(v.toShort().toInt()))
            i += 2
        }
        return max
    }

    @Test
    fun everyCueIsAShortQuietWav() {
        UiSounds.Cue.entries.filter { it != UiSounds.Cue.INTRO }.forEach { cue ->
            val wav = UiSounds.render(cue)
            assertEquals("RIFF", String(wav, 0, 4))
            assertEquals(wav.size - 8, (wav[4].toInt() and 0xFF) or ((wav[5].toInt() and 0xFF) shl 8) or ((wav[6].toInt() and 0xFF) shl 16) or ((wav[7].toInt() and 0xFF) shl 24))
            assertTrue(wav.size < 44 + 44_100 * 2 / 5) // under 0.2 s
            assertTrue(peak(wav) in 1000..Short.MAX_VALUE / 4) // audible, never loud
        }
    }

    @Test
    fun theIntroLastsAsLongAsTheAnimationAndEndsInSilence() {
        val wav = UiSounds.render(UiSounds.Cue.INTRO)
        assertEquals(44 + 44_100 * 5 * 2, wav.size)
        val last = (wav[wav.size - 2].toInt() and 0xFF) or (wav[wav.size - 1].toInt() shl 8)
        assertTrue(kotlin.math.abs(last.toShort().toInt()) < 30)
    }

    @Test
    fun turningUpAndDownSoundDifferent() {
        assertFalse(UiSounds.render(UiSounds.Cue.TICK_UP).contentEquals(UiSounds.render(UiSounds.Cue.TICK_DOWN)))
    }
}
