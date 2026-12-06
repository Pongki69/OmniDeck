package com.remotegamestreamer.client.input

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.Handler
import android.os.Looper
import android.util.TypedValue
import android.view.Gravity
import android.view.HapticFeedbackConstants
import android.view.MotionEvent
import android.view.View
import android.widget.HorizontalScrollView
import android.widget.LinearLayout
import android.widget.TextView
import com.remotegamestreamer.client.AppUi
import com.remotegamestreamer.client.net.Protocol

/**
 * PC keys the phone keyboard doesn't have, docked just above it: sticky Ctrl, Alt, Shift, Win and Fn,
 * a row of navigation keys (F1 to F12 while Fn is on), and a quick row of arrows and shortcuts.
 * Nothing here takes focus, so the phone keyboard stays open while it's used.
 */
@SuppressLint("ViewConstructor")
class KeyAccessoryBar(context: Context, private val latch: ModifierLatch) : LinearLayout(context) {
    /** A key or shortcut to send now, with its modifiers already combined. */
    var onSend: ((key: Int, text: String, modifiers: Int) -> Unit)? = null
    var onPinChanged: ((Boolean) -> Unit)? = null
    var onKeyboardToggle: (() -> Unit)? = null

    var haptics = true

    /** The PC understands the extended keys; older PCs get Tab and Enter and a note to update. */
    var extendedKeys = true
        set(value) {
            if (field == value) return
            field = value
            if (!value) latch.clearAll()
            rebuild()
        }

    var pinned = false
        set(value) {
            field = value
            refreshChrome()
        }

    private var quickRowShown = false
    private val density = resources.displayMetrics.density
    private val handler = Handler(Looper.getMainLooper())
    private val modifierRow = LinearLayout(context).apply { orientation = HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
    private val keyRow = LinearLayout(context).apply { orientation = HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
    private val quickRow = LinearLayout(context).apply { orientation = HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
    private val quickScroll = scroller(quickRow)
    private val keyScroll = scroller(keyRow)
    /** F1 to F12 while Fn is on: their own rows, every key the same width, so all twelve show in order and none scroll away. */
    private val functionGrid = LinearLayout(context).apply { orientation = VERTICAL; visibility = View.GONE }
    private var functionColumns = 0
    private val notice = TextView(context).apply {
        text = "Update OmniDeck on the PC for Esc, F1 to F12, Ctrl, Alt and shortcuts."
        setTextColor(AppUi.textSecondary)
        setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f)
        setPadding(dp(8), 0, dp(8), 0)
        maxLines = 2
    }
    private val modifierViews = mutableMapOf<Modifier, TextView>()
    private lateinit var pinButton: TextView
    private lateinit var moreButton: TextView

    /** Latched (not locked) modifiers let go after a while untouched, so a forgotten Ctrl can't surprise anyone. */
    private val idleRelease = Runnable {
        if (latch.anyLatched) {
            latch.clearLatched()
            refreshModifiers()
        }
    }

    init {
        orientation = VERTICAL
        isFocusable = false
        isClickable = true // touches on the bar's gaps don't fall through to the game
        background = GradientDrawable().apply {
            setColor(Color.argb(242, 10, 19, 40))
            setStroke(dp(1), Color.rgb(34, 54, 90))
        }
        setPadding(dp(4), dp(4), dp(4), dp(4))
        val main = LinearLayout(context).apply { orientation = HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
        main.addView(modifierRow, LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT))
        main.addView(keyScroll, LayoutParams(0, LayoutParams.WRAP_CONTENT, 1f))
        val tail = LinearLayout(context).apply { orientation = HORIZONTAL; gravity = Gravity.CENTER_VERTICAL }
        tail.addView(button("⌨", "Show or hide the phone keyboard") { onKeyboardToggle?.invoke() })
        moreButton = button("⋯", "More keys: arrows and shortcuts") {
            quickRowShown = !quickRowShown
            refreshChrome()
        }
        tail.addView(moreButton)
        main.addView(tail)
        addView(functionGrid, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply { bottomMargin = dp(4) })
        addView(main, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT))
        addView(quickScroll, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply { topMargin = dp(4) })
        rebuild()
    }

    /** The modifiers for typed text: called by the activity when a character comes from the phone keyboard. */
    fun consumeModifiers(): Int {
        if (!extendedKeys) return 0
        val flags = latch.consume() and Protocol.MOD_ALL
        refreshModifiers()
        return flags
    }

    /** Lets go of every modifier, locked ones too (the keyboard closed, the app paused, the session ended). */
    fun releaseAll() {
        handler.removeCallbacksAndMessages(null)
        latch.clearAll()
        if (keyRow.childCount > 0) rebuildKeys()
        refreshModifiers()
    }

    /** Opened from the HUD's Fn button: F1 to F12 straight away (Fn locked on until tapped or the bar closes). */
    fun showFunctionKeys() {
        if (!extendedKeys || latch.state(Modifier.FN) == ModifierLatch.State.LOCKED) return
        latch.toggleLock(Modifier.FN)
        afterModifierChange(Modifier.FN)
    }

    private fun rebuild() {
        modifierRow.removeAllViews()
        modifierViews.clear()
        pinButton = button("📌", "Keep the toolbar on screen") {
            pinned = !pinned
            onPinChanged?.invoke(pinned)
        }
        modifierRow.addView(pinButton)
        if (extendedKeys) {
            for (m in Modifier.entries) {
                val view = button(m.label, m.label) { tapModifier(m) }
                view.setOnLongClickListener {
                    latch.toggleLock(m)
                    feedback(it, HapticFeedbackConstants.LONG_PRESS)
                    afterModifierChange(m)
                    true
                }
                modifierViews[m] = view
                modifierRow.addView(view)
            }
        }
        quickRow.removeAllViews()
        for (key in KeyBarKeys.QUICK) quickRow.addView(keyButton(key))
        rebuildKeys()
        refreshModifiers()
        refreshChrome()
    }

    private fun rebuildKeys() {
        keyRow.removeAllViews()
        if (!extendedKeys) keyRow.addView(notice)
        // The navigation keys stay in their row; Fn adds F1 to F12 above it.
        for (key in KeyBarKeys.mainRow(extendedKeys, fn = false)) keyRow.addView(keyButton(key))
        keyScroll.scrollTo(0, 0)
        val fn = extendedKeys && latch.fnActive
        functionGrid.visibility = if (fn) View.VISIBLE else View.GONE
        if (fn) buildFunctionGrid(width)
    }

    /** One row of twelve when there's room for keys at least [MIN_FUNCTION_KEY_DP] wide, otherwise F1–F6 over F7–F12. */
    private fun buildFunctionGrid(barWidth: Int) {
        val usable = barWidth - paddingLeft - paddingRight
        val columns = if (usable <= 0 || usable / KeyBarKeys.FUNCTION.size >= dp(MIN_FUNCTION_KEY_DP)) KeyBarKeys.FUNCTION.size
            else KeyBarKeys.FUNCTION.size / 2
        if (columns == functionColumns && functionGrid.childCount > 0) return
        functionColumns = columns
        functionGrid.removeAllViews()
        KeyBarKeys.FUNCTION.chunked(columns).forEachIndexed { i, keys ->
            val row = LinearLayout(context).apply { orientation = HORIZONTAL }
            keys.forEachIndexed { j, key ->
                row.addView(keyButton(key).apply {
                    minWidth = 0
                    setPadding(0, 0, 0, 0)
                    layoutParams = LayoutParams(0, dp(40), 1f).apply { marginEnd = if (j < keys.lastIndex) dp(4) else 0 }
                })
            }
            functionGrid.addView(row, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply { if (i > 0) topMargin = dp(4) })
        }
    }

    override fun onSizeChanged(w: Int, h: Int, oldw: Int, oldh: Int) {
        super.onSizeChanged(w, h, oldw, oldh)
        // Rotating the phone can change whether twelve fit on one row.
        if (functionGrid.visibility == View.VISIBLE && w != oldw) post { buildFunctionGrid(width) }
    }

    private fun tapModifier(m: Modifier) {
        latch.tap(m)
        afterModifierChange(m)
    }

    private fun afterModifierChange(m: Modifier) {
        if (m == Modifier.FN) rebuildKeys()
        refreshModifiers()
        handler.removeCallbacks(idleRelease)
        if (latch.anyLatched) handler.postDelayed(idleRelease, IDLE_RELEASE_MS)
    }

    private fun refreshModifiers() {
        for ((m, view) in modifierViews) {
            val state = latch.state(m)
            style(view, active = state != ModifierLatch.State.OFF, locked = state == ModifierLatch.State.LOCKED)
            view.contentDescription = when (state) {
                ModifierLatch.State.OFF -> m.label
                ModifierLatch.State.LATCHED -> "${m.label}, on for the next key"
                ModifierLatch.State.LOCKED -> "${m.label}, locked on"
            }
        }
    }

    private fun refreshChrome() {
        if (!::pinButton.isInitialized) return
        style(pinButton, active = pinned, locked = false)
        style(moreButton, active = quickRowShown, locked = false)
        quickScroll.visibility = if (quickRowShown && extendedKeys) View.VISIBLE else View.GONE
        moreButton.visibility = if (extendedKeys) View.VISIBLE else View.GONE
    }

    /** Sends [key] with its modifiers and returns them. [held] repeats a held key with the modifiers it started with. */
    private fun send(key: BarKey, held: Int? = null): Int {
        val flags = held ?: KeyBarKeys.combine(key, if (extendedKeys) latch.consume() else 0)
        val text = key.char?.toString().orEmpty()
        onSend?.invoke(key.key, text, flags)
        val fnWas = latch.fnActive
        refreshModifiers()
        if (fnWas != latch.fnActive) rebuildKeys()
        return flags
    }

    /**
     * A tap sends on release, like any button, so swiping the row to scroll never presses a key (the
     * scroll cancels the touch). TalkBack's double-tap sends it too. Arrows and Delete repeat when held.
     */
    private fun keyButton(key: BarKey): TextView {
        val view = button(key.label, key.description) { send(key) }
        if (key.repeats) attachRepeat(view, key)
        return view
    }

    @SuppressLint("ClickableViewAccessibility")
    private fun attachRepeat(view: TextView, key: BarKey) {
        var repeated = false
        var heldFlags: Int? = null // Shift+arrow keeps selecting while held, even though Shift was "for one key"
        val repeat = object : Runnable {
            override fun run() {
                repeated = true
                feedback(view, HapticFeedbackConstants.KEYBOARD_TAP)
                heldFlags = send(key, heldFlags)
                handler.postDelayed(this, REPEAT_MS)
            }
        }
        view.setOnTouchListener { v, event ->
            when (event.actionMasked) {
                MotionEvent.ACTION_DOWN -> {
                    repeated = false
                    heldFlags = null
                    handler.postDelayed(repeat, FIRST_REPEAT_MS)
                }
                MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                    handler.removeCallbacks(repeat)
                    if (repeated) {
                        // Already sent while held: don't add one more for the release.
                        v.isPressed = false
                        return@setOnTouchListener true
                    }
                }
            }
            false
        }
    }

    private fun button(label: String, description: String, onClick: (View) -> Unit): TextView =
        TextView(context).apply {
            text = label
            contentDescription = description
            gravity = Gravity.CENTER
            isFocusable = false
            setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
            typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
            minWidth = dp(44)
            minHeight = dp(40)
            setPadding(dp(10), 0, dp(10), 0)
            layoutParams = LayoutParams(LayoutParams.WRAP_CONTENT, dp(40)).apply { marginEnd = dp(4) }
            style(this, active = false, locked = false)
            setOnClickListener {
                feedback(it, HapticFeedbackConstants.KEYBOARD_TAP)
                onClick(it)
            }
        }

    private fun style(view: TextView, active: Boolean, locked: Boolean) {
        view.background = GradientDrawable().apply {
            cornerRadius = dp(10).toFloat()
            setColor(if (active) AppUi.accent else AppUi.elevatedSurface)
            setStroke(dp(if (locked) 2 else 1), when {
                locked -> AppUi.textPrimary
                active -> AppUi.accent
                else -> Color.rgb(42, 63, 102)
            })
        }
        view.setTextColor(if (active) Color.rgb(0, 19, 28) else AppUi.textPrimary)
        view.paintFlags = if (locked) view.paintFlags or android.graphics.Paint.UNDERLINE_TEXT_FLAG
        else view.paintFlags and android.graphics.Paint.UNDERLINE_TEXT_FLAG.inv()
    }

    private fun scroller(row: LinearLayout) = HorizontalScrollView(context).apply {
        isFocusable = false
        isHorizontalScrollBarEnabled = false
        isFillViewport = false
        addView(row)
    }

    private fun feedback(view: View, kind: Int) {
        if (haptics) view.performHapticFeedback(kind)
    }

    private fun dp(value: Int) = (value * density).toInt()

    override fun onDetachedFromWindow() {
        handler.removeCallbacksAndMessages(null)
        super.onDetachedFromWindow()
    }

    private companion object {
        const val IDLE_RELEASE_MS = 20_000L
        const val MIN_FUNCTION_KEY_DP = 48
        const val FIRST_REPEAT_MS = 400L
        const val REPEAT_MS = 90L
    }
}
