package com.remotegamestreamer.client

import com.remotegamestreamer.client.input.KeyBarKeys
import com.remotegamestreamer.client.input.Modifier
import com.remotegamestreamer.client.input.ModifierLatch
import com.remotegamestreamer.client.net.Protocol
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class KeyBarModelTest {
    @Test
    fun tapLatchesForOneKeyThenLetsGo() {
        val latch = ModifierLatch()
        latch.tap(Modifier.CTRL)
        assertEquals(ModifierLatch.State.LATCHED, latch.state(Modifier.CTRL))
        assertEquals(Protocol.MOD_CTRL, latch.consume())
        assertEquals(0, latch.consume())
        assertFalse(latch.anyActive)
    }

    @Test
    fun tappingAgainTurnsItOff() {
        val latch = ModifierLatch()
        latch.tap(Modifier.ALT)
        latch.tap(Modifier.ALT)
        assertEquals(0, latch.mask)
    }

    @Test
    fun longPressLocksUntilTapped() {
        val latch = ModifierLatch()
        latch.toggleLock(Modifier.SHIFT)
        assertEquals(Protocol.MOD_SHIFT, latch.consume())
        assertEquals(Protocol.MOD_SHIFT, latch.consume())
        latch.tap(Modifier.SHIFT)
        assertEquals(0, latch.mask)
    }

    @Test
    fun withoutAutoReleaseLatchedModifiersStay() {
        val latch = ModifierLatch(releaseAfterKey = false)
        latch.tap(Modifier.WIN)
        assertEquals(Protocol.MOD_WIN, latch.consume())
        assertEquals(Protocol.MOD_WIN, latch.consume())
    }

    @Test
    fun clearingReleasesEverythingIncludingLocked() {
        val latch = ModifierLatch()
        latch.toggleLock(Modifier.CTRL)
        latch.tap(Modifier.FN)
        latch.clearLatched()
        assertTrue(latch.anyActive)
        assertFalse(latch.fnActive)
        latch.clearAll()
        assertFalse(latch.anyActive)
    }

    @Test
    fun fnSwapsTheRowAndIsNeverSentToThePc() {
        val latch = ModifierLatch()
        latch.tap(Modifier.FN)
        latch.tap(Modifier.CTRL)
        assertEquals(Protocol.MOD_CTRL, latch.mask)
        assertEquals(KeyBarKeys.FUNCTION, KeyBarKeys.mainRow(extendedKeys = true, fn = latch.fnActive))
        assertEquals(KeyBarKeys.NAVIGATION, KeyBarKeys.mainRow(extendedKeys = true, fn = false))
        assertEquals(KeyBarKeys.LEGACY, KeyBarKeys.mainRow(extendedKeys = false, fn = true))
    }

    @Test
    fun functionKeysAreF1ToF12InOrder() {
        assertEquals(12, KeyBarKeys.FUNCTION.size)
        assertEquals(Protocol.KEY_F1, KeyBarKeys.FUNCTION.first().key)
        assertEquals(Protocol.KEY_F12, KeyBarKeys.FUNCTION.last().key)
        assertEquals("F12", KeyBarKeys.FUNCTION.last().label)
    }

    @Test
    fun defaultRowMatchesTheSpecifiedKeys() {
        assertEquals(
            listOf("Esc", "Tab", "Home", "End", "Ins", "Del", "PgUp", "PgDn", "PrtScr", "ScrLk", "Pause", "Menu", "Enter"),
            KeyBarKeys.NAVIGATION.map { it.label },
        )
    }

    @Test
    fun everyKeyIsOneThePcKnows() {
        val all = KeyBarKeys.NAVIGATION + KeyBarKeys.FUNCTION + KeyBarKeys.QUICK + KeyBarKeys.LEGACY
        for (key in all) {
            assertTrue("${key.label} has nothing to send", key.key != Protocol.KEY_NONE || key.char != null || key.modifiers != 0)
            assertTrue("${key.label} uses an unknown key code", key.key in Protocol.KEY_NONE..Protocol.KEY_F12)
        }
    }

    @Test
    fun shortcutsAddLatchedModifiers() {
        val copy = KeyBarKeys.QUICK.first { it.label == "Ctrl+C" }
        assertEquals(Protocol.MOD_CTRL, KeyBarKeys.combine(copy, 0))
        assertEquals(Protocol.MOD_CTRL or Protocol.MOD_SHIFT, KeyBarKeys.combine(copy, Protocol.MOD_SHIFT))
        assertEquals(Protocol.MOD_ALL, KeyBarKeys.combine(copy, 0xFF))
    }
}
