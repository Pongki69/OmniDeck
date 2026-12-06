package com.remotegamestreamer.client.input

import com.remotegamestreamer.client.net.Protocol

/** The toggles on the PC key toolbar. [bit] is the Protocol.MOD_* flag; Fn only changes the key row. */
enum class Modifier(val label: String, val bit: Int) {
    CTRL("Ctrl", Protocol.MOD_CTRL),
    ALT("Alt", Protocol.MOD_ALT),
    SHIFT("Shift", Protocol.MOD_SHIFT),
    WIN("Win", Protocol.MOD_WIN),
    FN("Fn", 0),
}

/**
 * Sticky modifiers, as on a phone keyboard's Shift: tap to latch for the next key, tap again to let
 * go, long-press to lock until tapped. The PC presses and releases them with each key in one go,
 * so a modifier can never stay held on the PC; this only remembers what the next key should carry.
 */
class ModifierLatch(var releaseAfterKey: Boolean = true) {
    enum class State { OFF, LATCHED, LOCKED }

    private val states = Array(Modifier.entries.size) { State.OFF }

    fun state(m: Modifier): State = states[m.ordinal]

    /** OFF to LATCHED; LATCHED or LOCKED to OFF. */
    fun tap(m: Modifier) {
        states[m.ordinal] = if (states[m.ordinal] == State.OFF) State.LATCHED else State.OFF
    }

    /** Long-press: LOCKED, or OFF if it already was. */
    fun toggleLock(m: Modifier) {
        states[m.ordinal] = if (states[m.ordinal] == State.LOCKED) State.OFF else State.LOCKED
    }

    /** Protocol.MOD_* flags of everything on now. */
    val mask: Int
        get() = Modifier.entries.filter { states[it.ordinal] != State.OFF }.fold(0) { acc, m -> acc or m.bit }

    val fnActive: Boolean get() = states[Modifier.FN.ordinal] != State.OFF
    val anyActive: Boolean get() = states.any { it != State.OFF }
    val anyLatched: Boolean get() = states.any { it == State.LATCHED }

    /** The flags for the key being sent now; latched ones then let go (unless the user turned that off). */
    fun consume(): Int {
        val flags = mask
        if (releaseAfterKey) clearLatched()
        return flags
    }

    fun clearLatched() {
        for (i in states.indices) if (states[i] == State.LATCHED) states[i] = State.OFF
    }

    fun clearAll() = states.fill(State.OFF)
}

/** One button on the toolbar: a key (Protocol.KEY_*), a character with modifiers, or modifiers alone. */
data class BarKey(
    val label: String,
    val description: String,
    val key: Int = Protocol.KEY_NONE,
    val char: Char? = null,
    val modifiers: Int = 0,
    /** Held down, it repeats (arrows). */
    val repeats: Boolean = false,
)

/** What the toolbar shows. Lists, so more keys and shortcuts can be added later in one place. */
object KeyBarKeys {
    val NAVIGATION = listOf(
        BarKey("Esc", "Escape", Protocol.KEY_ESCAPE),
        BarKey("Tab", "Tab", Protocol.KEY_TAB),
        BarKey("Home", "Home", Protocol.KEY_HOME),
        BarKey("End", "End", Protocol.KEY_END),
        BarKey("Ins", "Insert", Protocol.KEY_INSERT),
        BarKey("Del", "Delete", Protocol.KEY_DELETE, repeats = true),
        BarKey("PgUp", "Page up", Protocol.KEY_PAGE_UP, repeats = true),
        BarKey("PgDn", "Page down", Protocol.KEY_PAGE_DOWN, repeats = true),
        BarKey("PrtScr", "Print screen", Protocol.KEY_PRINT_SCREEN),
        BarKey("ScrLk", "Scroll lock", Protocol.KEY_SCROLL_LOCK),
        BarKey("Pause", "Pause", Protocol.KEY_PAUSE),
        BarKey("Menu", "Context menu", Protocol.KEY_MENU),
        BarKey("Enter", "Enter", Protocol.KEY_ENTER),
    )

    val FUNCTION = (1..12).map { BarKey("F$it", "F$it", Protocol.KEY_F1 + it - 1) }

    val QUICK = listOf(
        BarKey("◀", "Left arrow", Protocol.KEY_LEFT, repeats = true),
        BarKey("▲", "Up arrow", Protocol.KEY_UP, repeats = true),
        BarKey("▼", "Down arrow", Protocol.KEY_DOWN, repeats = true),
        BarKey("▶", "Right arrow", Protocol.KEY_RIGHT, repeats = true),
        BarKey("Ctrl+C", "Copy", char = 'c', modifiers = Protocol.MOD_CTRL),
        BarKey("Ctrl+V", "Paste", char = 'v', modifiers = Protocol.MOD_CTRL),
        BarKey("Ctrl+S", "Save", char = 's', modifiers = Protocol.MOD_CTRL),
        BarKey("Ctrl+Z", "Undo", char = 'z', modifiers = Protocol.MOD_CTRL),
        BarKey("Ctrl+A", "Select all", char = 'a', modifiers = Protocol.MOD_CTRL),
        BarKey("Alt+Tab", "Switch window", Protocol.KEY_TAB, modifiers = Protocol.MOD_ALT),
        BarKey("Start", "Open the Start menu", modifiers = Protocol.MOD_WIN),
    )

    /** Older PC versions (no extended keys in the Welcome) know only these. */
    val LEGACY = listOf(
        BarKey("Tab", "Tab", Protocol.KEY_TAB),
        BarKey("Enter", "Enter", Protocol.KEY_ENTER),
    )

    /** The key row for the current Fn state. */
    fun mainRow(extendedKeys: Boolean, fn: Boolean) = when {
        !extendedKeys -> LEGACY
        fn -> FUNCTION
        else -> NAVIGATION
    }

    /** Modifiers for a press: the button's own, plus whatever is latched (Fn is never sent). */
    fun combine(key: BarKey, latched: Int): Int = (key.modifiers or latched) and Protocol.MOD_ALL
}
