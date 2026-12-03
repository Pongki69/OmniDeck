package com.remotegamestreamer.client

/**
 * Connects a running stream to the layout editor opened over it. The stream keeps running while
 * the editor is in front. If the player leaves the app from the editor, the stream is told to
 * end, the same as leaving the app from the stream itself.
 */
object LiveLayoutSession {
    @Volatile var onLeftApp: (() -> Unit)? = null

    fun leftApp() {
        onLeftApp?.invoke()
        onLeftApp = null
    }
}
