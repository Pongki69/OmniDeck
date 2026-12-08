package com.remotegamestreamer.client.input

import com.remotegamestreamer.client.net.Protocol
import com.remotegamestreamer.client.net.SessionKeys
import java.io.IOException
import java.net.DatagramPacket
import java.net.SocketTimeoutException
import java.util.concurrent.LinkedBlockingQueue

/**
 * Sends typed text to the PC one message at a time, resending until acknowledged, because a
 * lost UDP packet would otherwise silently drop part of a password. The only reader of the
 * control socket once the session has started.
 */
class KeyboardSender(
    private val socket: com.remotegamestreamer.client.net.PacketChannel,
    private val token: Int,
    private val keys: SessionKeys,
    private val onResult: (Result) -> Unit,
) {
    enum class Result { SENT, REFUSED, NO_ANSWER }

    private open class Job(val text: String, val key: Int, val modifiers: Int)
    private class PrefsJob(val theme: Int, val changed: Boolean, val overlay: Boolean, val smooth: Boolean, val pcOverlay: Boolean?, val onReply: (Int) -> Unit) : Job("", 0, 0)

    private class InputModeJob(val together: Boolean, val onReply: (Boolean) -> Unit) : Job("", 0, 0)

    private val queue = LinkedBlockingQueue<Job>()
    @Volatile private var running = true

    /** When true, the round trip to the PC is measured about once a second. */
    @Volatile var measurePing = false

    /** Last measured round trip in milliseconds, or -1 if unknown. */
    @Volatile var pingMs = -1
        private set
    private var pingId = 0
    private val thread = Thread(::loop, "KeyboardSender").apply {
        isDaemon = true
        start()
    }

    /**
     * Long text (a paste) is split to fit one message each; [key] follows the last piece.
     * [modifiers] (Protocol.MOD_*) apply to [key], or to a single character typed with no key.
     */
    fun send(text: String, key: Int, modifiers: Int = 0) {
        val pieces = text.chunked(Protocol.MAX_KEYBOARD_CHARS).ifEmpty { listOf("") }
        pieces.forEachIndexed { i, piece ->
            val last = i == pieces.lastIndex
            queue.add(Job(piece, if (last) key else Protocol.KEY_NONE, if (last) modifiers else 0))
        }
    }

    /**
     * Shares the theme colour with the PC: [changed] says it was picked on this phone, so the PC adopts it.
     * [onReply] gets the colour both should use. Older PCs never answer; then nothing happens.
     */
    /** [pcOverlay]: the PC's own performance overlay, or null to leave it as set on the PC. */
    fun syncPrefs(theme: Int, changed: Boolean, overlay: Boolean, smoothPlayback: Boolean, pcOverlay: Boolean?, onReply: (Int) -> Unit) {
        queue.add(PrefsJob(theme, changed, overlay, smoothPlayback, pcOverlay, onReply))
    }

    /**
     * Controller and mouse together ([together]) or one at a time. [onReply] gets true once the PC confirms;
     * false when it never answers (a PC too old to know the setting).
     */
    fun setInputMode(together: Boolean, onReply: (Boolean) -> Unit) {
        queue.add(InputModeJob(together, onReply))
    }

    private fun loop() {
        var id = 0
        try {
            while (running) {
                // Keys go first; when idle, time a ping if the performance overlay wants one.
                val job = queue.poll(PING_INTERVAL_MS, java.util.concurrent.TimeUnit.MILLISECONDS)
                if (job == null) {
                    if (measurePing) ping()
                    continue
                }
                if (job is InputModeJob) {
                    job.onReply(exchangeInputMode(job.together) == job.together)
                    continue
                }
                if (job is PrefsJob) {
                    exchangePrefs(job)?.let(job.onReply)
                    continue
                }
                val result = deliver(++id, job)
                if (running && result != Result.SENT) onResult(result)
                if (result != Result.SENT) queue.clear() // never type the rest of something that partly failed
            }
        } catch (_: InterruptedException) {
            // Session ended.
        } catch (_: IOException) {
            // Socket closed on teardown.
        }
    }

    private fun deliver(id: Int, job: Job): Result {
        val bytes = keys.clientToHost.seal(Protocol.buildKeyboard(token, id, job.text, job.key, job.modifiers))
        val buffer = ByteArray(128)
        val plain = ByteArray(64)
        val reply = DatagramPacket(buffer, buffer.size)
        repeat(MAX_ATTEMPTS) {
            if (!running) return Result.NO_ANSWER
            socket.send(DatagramPacket(bytes, bytes.size))
            try {
                while (true) {
                    socket.receive(reply, RECEIVE_TIMEOUT_MS)
                    val n = keys.control.open(buffer, reply.length, plain)
                    val ack = (if (n < 0) null else Protocol.parseKeyboardAck(plain, n)) ?: continue
                    if (ack.id == id) return if (ack.accepted) Result.SENT else Result.REFUSED
                }
            } catch (_: SocketTimeoutException) {
                // Lost on the way there or back. Send it again.
            }
        }
        return Result.NO_ANSWER
    }

    private fun exchangePrefs(job: PrefsJob): Int? {
        val bytes = keys.clientToHost.seal(Protocol.buildPrefs(token, job.theme, job.changed, job.overlay, job.smooth, job.pcOverlay))
        val buffer = ByteArray(128)
        val plain = ByteArray(64)
        val reply = DatagramPacket(buffer, buffer.size)
        repeat(PREFS_ATTEMPTS) {
            if (!running) return null
            socket.send(DatagramPacket(bytes, bytes.size))
            try {
                while (true) {
                    socket.receive(reply, PREFS_TIMEOUT_MS)
                    val n = keys.control.open(buffer, reply.length, plain)
                    if (n >= 0) Protocol.parsePrefsReply(plain, n)?.let { return it }
                }
            } catch (_: SocketTimeoutException) {
                // Lost, or a PC too old to answer. Try a few times, then leave it.
            }
        }
        return null
    }

    private fun exchangeInputMode(together: Boolean): Boolean? {
        val bytes = keys.clientToHost.seal(Protocol.buildInputMode(token, together))
        val buffer = ByteArray(128)
        val plain = ByteArray(64)
        val reply = DatagramPacket(buffer, buffer.size)
        repeat(PREFS_ATTEMPTS) {
            if (!running) return null
            socket.send(DatagramPacket(bytes, bytes.size))
            try {
                while (true) {
                    socket.receive(reply, PREFS_TIMEOUT_MS)
                    val n = keys.control.open(buffer, reply.length, plain)
                    if (n >= 0) Protocol.parseInputModeAck(plain, n)?.let { return it }
                }
            } catch (_: SocketTimeoutException) {
                // Lost, or a PC too old to answer. Try a few times, then leave it.
            }
        }
        return null
    }

    private fun ping() {
        val id = ++pingId
        val bytes = keys.clientToHost.seal(Protocol.buildPing(token, id))
        val buffer = ByteArray(128)
        val plain = ByteArray(64)
        val reply = DatagramPacket(buffer, buffer.size)
        val sent = System.nanoTime()
        socket.send(DatagramPacket(bytes, bytes.size))
        try {
            while (true) {
                socket.receive(reply, PING_TIMEOUT_MS)
                val n = keys.control.open(buffer, reply.length, plain)
                if (n >= 0 && Protocol.parsePong(plain, n) == id) {
                    pingMs = ((System.nanoTime() - sent) / 1_000_000).toInt()
                    return
                }
            }
        } catch (_: SocketTimeoutException) {
            pingMs = -1 // lost: shown as unknown rather than a misleading number
        }
    }

    fun stop() {
        running = false
        queue.clear()
        thread.interrupt()
    }

    private companion object {
        const val RECEIVE_TIMEOUT_MS = 150
        const val MAX_ATTEMPTS = 14
        const val PING_INTERVAL_MS = 1_000L
        const val PING_TIMEOUT_MS = 500
        const val PREFS_ATTEMPTS = 5
        const val PREFS_TIMEOUT_MS = 300
    }
}
