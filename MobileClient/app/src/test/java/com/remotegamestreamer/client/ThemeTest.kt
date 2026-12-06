package com.remotegamestreamer.client

import androidx.compose.ui.graphics.Color
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class ThemeTest {
    @Test
    fun accentChoicesMatchThePcApp() {
        // HostServer/UI/Theme.cs: same names, same order, same colours.
        val pc = listOf(
            "Mint" to 0xFF78F0C8, "Sky" to 0xFF6CC4FF, "Violet" to 0xFFB49CFF, "Rose" to 0xFFFF7EB6,
            "Coral" to 0xFFFF9A6E, "Gold" to 0xFFF5CC5C, "Lime" to 0xFFA8EB5E,
        ).map { (name, argb) -> name to Color(argb) }
        assertEquals(pc, OmniDeckAccent.choices)
    }

    @Test
    fun unknownNamesFallBackToMint() {
        assertEquals(Color(0xFF78F0C8), OmniDeckAccent.colorFor("Plaid"))
    }

    @Test
    fun textOnEveryAccentIsDarkAndReadable() {
        OmniDeckAccent.choices.forEach { (_, c) ->
            val on = AccentTokens.onAccent(c)
            assertTrue(on.red + on.green + on.blue < c.red + c.green + c.blue - 1.2f)
        }
    }
}
