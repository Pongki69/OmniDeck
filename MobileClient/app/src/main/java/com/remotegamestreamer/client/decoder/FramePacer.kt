package com.remotegamestreamer.client.decoder

import android.media.MediaCodec
import android.os.Handler
import android.os.HandlerThread
import android.os.Process
import android.view.Choreographer

/**
 * Shows decoded frames in step with the phone's display. Frames arrive over Wi-Fi unevenly (two
 * close together, then a gap); showing each the moment it is decoded makes the screen skip one
 * frame and repeat another even at a steady 60 FPS. This keeps up to [MAX_QUEUED] frames and shows
 * exactly one per stream frame interval, on a display refresh, for about one frame of extra delay.
 */
class FramePacer(
    private val decoder: MediaCodec,
    streamFps: Int,
    displayRefreshRate: Float,
) : Choreographer.FrameCallback {
    private val queue = ArrayDeque<Int>() // decoded output buffer indexes, guarded by "this"
    private val thread = HandlerThread("FramePacer", Process.THREAD_PRIORITY_DISPLAY).apply { start() }
    private val handler = Handler(thread.looper)
    private var choreographer: Choreographer? = null
    @Volatile private var running = true

    private val streamIntervalNanos = 1_000_000_000L / streamFps.coerceAtLeast(1)
    private val refreshNanos = (1_000_000_000L / displayRefreshRate.coerceIn(24f, 240f)).toLong()
    private var lastShownNanos = 0L

    init {
        handler.post {
            choreographer = Choreographer.getInstance().also { it.postFrameCallback(this) }
        }
    }

    /** Called by the decoder's output thread for each decoded frame. */
    fun offer(index: Int) {
        val dropped = synchronized(this) {
            // Never more than a couple of frames behind: if the PC runs slightly faster than the
            // display, the oldest frame goes rather than the delay creeping up.
            val old = if (queue.size >= MAX_QUEUED) queue.removeFirst() else null
            queue.addLast(index)
            old
        }
        if (dropped != null) release(dropped, render = false)
    }

    override fun doFrame(frameTimeNanos: Long) {
        if (!running) return
        // On a 120 Hz display a 60 FPS stream shows a frame every second refresh.
        if (frameTimeNanos - lastShownNanos >= streamIntervalNanos - refreshNanos / 2) {
            val index = synchronized(this) { queue.removeFirstOrNull() }
            if (index != null) {
                release(index, render = true)
                lastShownNanos = frameTimeNanos
            }
        }
        choreographer?.postFrameCallback(this)
    }

    private fun release(index: Int, render: Boolean) {
        try {
            decoder.releaseOutputBuffer(index, render)
        } catch (_: IllegalStateException) {
            // The decoder was stopped while this frame was waiting.
        }
    }

    /** Call before stopping the decoder: queued buffers belong to it. */
    fun stop() {
        running = false
        handler.post { choreographer?.removeFrameCallback(this) }
        thread.quitSafely()
        synchronized(this) { queue.clear() }
    }

    private companion object {
        const val MAX_QUEUED = 2
    }
}
