package com.remotegamestreamer.client.input

import android.content.Context
import android.text.InputType
import android.view.KeyEvent
import android.view.View
import android.view.inputmethod.BaseInputConnection
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputConnection
import com.remotegamestreamer.client.net.Protocol

/**
 * An invisible text target for the phone's own keyboard. Every key goes straight to the PC as
 * it is typed, so there is no text box or extra buttons on screen.
 */
class RemoteKeyboardView(context: Context) : View(context) {
    /** Text to type on the PC. */
    var onText: ((String) -> Unit)? = null

    /** A special key: one of Protocol.KEY_BACKSPACE, KEY_TAB or KEY_ENTER. */
    var onKey: ((Int) -> Unit)? = null

    init {
        isFocusable = true
        isFocusableInTouchMode = true
    }

    override fun onCheckIsTextEditor() = true

    override fun onCreateInputConnection(outAttrs: EditorInfo): InputConnection {
        // Treated as a password field: keyboards switch to their private mode (no suggestions,
        // autocorrect, learning or, on most keyboards, enlarged key previews), and each key arrives
        // as soon as it is pressed. Nothing typed is ever shown on the phone. No full-screen
        // editing box in landscape.
        outAttrs.inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD or
            InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS
        outAttrs.imeOptions = EditorInfo.IME_ACTION_NONE or EditorInfo.IME_FLAG_NO_EXTRACT_UI or
            EditorInfo.IME_FLAG_NO_FULLSCREEN or EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING
        return Connection()
    }

    private inner class Connection : BaseInputConnection(this, false) {
        /** Text a keyboard is still composing; already typed on the PC and corrected as it changes. */
        private var composing = ""

        override fun commitText(text: CharSequence?, newCursorPosition: Int): Boolean {
            replaceComposing("")
            text?.toString()?.takeIf { it.isNotEmpty() }?.let { typeText(it) }
            return true
        }

        override fun setComposingText(text: CharSequence?, newCursorPosition: Int): Boolean {
            replaceComposing(text?.toString().orEmpty())
            return true
        }

        override fun finishComposingText(): Boolean {
            composing = ""
            return true
        }

        override fun deleteSurroundingText(beforeLength: Int, afterLength: Int): Boolean {
            repeat(beforeLength.coerceAtMost(MAX_DELETE)) { onKey?.invoke(Protocol.KEY_BACKSPACE) }
            return true
        }

        override fun sendKeyEvent(event: KeyEvent): Boolean {
            if (event.action != KeyEvent.ACTION_DOWN) return true
            when (event.keyCode) {
                KeyEvent.KEYCODE_DEL -> onKey?.invoke(Protocol.KEY_BACKSPACE)
                KeyEvent.KEYCODE_ENTER, KeyEvent.KEYCODE_NUMPAD_ENTER -> onKey?.invoke(Protocol.KEY_ENTER)
                KeyEvent.KEYCODE_TAB -> onKey?.invoke(Protocol.KEY_TAB)
                else -> event.unicodeChar.takeIf { it > 0 }?.let { typeText(String(Character.toChars(it))) }
            }
            return true
        }

        override fun performEditorAction(editorAction: Int): Boolean {
            onKey?.invoke(Protocol.KEY_ENTER)
            return true
        }

        /** Types only the difference, so a keyboard that edits its suggestion stays in sync. */
        private fun replaceComposing(next: String) {
            val shared = composing.commonPrefixWith(next).length
            repeat(composing.length - shared) { onKey?.invoke(Protocol.KEY_BACKSPACE) }
            next.substring(shared).takeIf { it.isNotEmpty() }?.let { typeText(it) }
            composing = next
        }

        private fun typeText(text: String) {
            // Newlines become Enter presses; the PC types everything else as text.
            text.split('\n').forEachIndexed { index, part ->
                if (index > 0) onKey?.invoke(Protocol.KEY_ENTER)
                if (part.isNotEmpty()) onText?.invoke(part)
            }
        }
    }

    private companion object {
        const val MAX_DELETE = 64
    }
}
