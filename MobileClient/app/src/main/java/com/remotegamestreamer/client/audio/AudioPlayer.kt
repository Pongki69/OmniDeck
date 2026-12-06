package com.remotegamestreamer.client.audio

import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioTrack
import com.remotegamestreamer.client.net.Protocol
import com.remotegamestreamer.client.net.StreamCipher
import java.net.DatagramPacket
import java.net.InetAddress
import java.net.SocketException
import java.nio.ByteBuffer
import java.nio.ByteOrder

/**
 * Plays the host's raw stereo PCM. [stabilized] keeps a few times more audio buffered to ride out
 * Wi-Fi hiccups without crackling; otherwise the smallest buffer the device allows is used.
 * [gainPercent] is the stream volume, 0 to 150, separate from the phone's media volume.
 */
class AudioPlayer(
    private val socket: com.remotegamestreamer.client.net.PacketChannel,
    private val host: InetAddress,
    sampleRate: Int,
    private val cipher: StreamCipher,
    stabilized: Boolean = false,
    gainPercent: Int = 100,
) {
    private val track: AudioTrack
    private var thread: Thread? = null
    @Volatile private var gain = gainPercent.coerceIn(0, MAX_GAIN_PERCENT) / 100f

    /** Changes the stream volume while playing (Settings opened over the stream). */
    fun setGainPercent(percent: Int) {
        gain = percent.coerceIn(0, MAX_GAIN_PERCENT) / 100f
    }
    @Volatile private var running = false

    init {
        val format = AudioFormat.Builder()
            .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
            .setSampleRate(sampleRate)
            .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO)
            .build()
        val minBuffer = AudioTrack.getMinBufferSize(sampleRate, AudioFormat.CHANNEL_OUT_STEREO, AudioFormat.ENCODING_PCM_16BIT)
        track = AudioTrack.Builder()
            .setAudioAttributes(
                AudioAttributes.Builder()
                    .setUsage(AudioAttributes.USAGE_GAME)
                    .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC)
                    .build(),
            )
            .setAudioFormat(format)
            .setBufferSizeInBytes(minBuffer * if (stabilized) STABILIZED_BUFFER_MULTIPLE else 1)
            .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY)
            .build()
    }

    fun start() {
        running = true
        track.play()
        thread = Thread(::loop, "AudioReceive").apply {
            priority = Thread.MAX_PRIORITY
            start()
        }
    }

    private fun loop() {
        val buffer = ByteArray(2048)
        val packet = DatagramPacket(buffer, buffer.size)
        val plain = ByteArray(2048)
        val header = ByteBuffer.wrap(plain).order(ByteOrder.LITTLE_ENDIAN)
        var lastSeq = 0L

        while (running) {
            try {
                socket.receive(packet, 0)
            } catch (_: SocketException) {
                return // socket closed on teardown
            }
            if (packet.address != host) continue
            val length = cipher.open(buffer, packet.length, plain)
            if (length <= 8 || !Protocol.hasHeader(plain, length, Protocol.TYPE_AUDIO)) continue

            val seq = header.getInt(4).toLong() and 0xFFFFFFFFL
            if (seq <= lastSeq) continue
            lastSeq = seq

            if (gain != 1f) applyGain(plain, 8, length - 8)
            // Non-blocking: when the buffer is full, the excess is dropped so delay cannot grow.
            track.write(plain, 8, length - 8, AudioTrack.WRITE_NON_BLOCKING)
        }
    }

    /** Scales 16-bit little-endian samples in place, clipping instead of wrapping when boosted. */
    private fun applyGain(d: ByteArray, offset: Int, length: Int) {
        var i = offset
        val end = offset + length - 1
        while (i < end) {
            val sample = ((d[i + 1].toInt() shl 8) or (d[i].toInt() and 0xFF)).toShort()
            val scaled = (sample * gain).toInt().coerceIn(Short.MIN_VALUE.toInt(), Short.MAX_VALUE.toInt())
            d[i] = scaled.toByte()
            d[i + 1] = (scaled shr 8).toByte()
            i += 2
        }
    }

    fun stop() {
        running = false
        socket.close() // unblocks receive(), so the thread can't write to a released track
        thread?.join(200)
        thread = null
        track.pause()
        track.flush()
        track.release()
    }

    companion object {
        const val MAX_GAIN_PERCENT = 150
        private const val STABILIZED_BUFFER_MULTIPLE = 4
    }
}
