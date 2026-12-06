package com.remotegamestreamer.client.net

import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.SocketException
import java.net.SocketTimeoutException
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.TimeUnit

/**
 * Where one kind of traffic (video, audio or control replies) is read from: a socket of its own (older PCs),
 * or one lane of the single shared socket ([SharedSocket]).
 */
interface PacketChannel {
    /**
     * Fills [packet] like DatagramSocket.receive. [timeoutMs] 0 waits forever. Throws SocketTimeoutException
     * when the time runs out and SocketException once closed.
     */
    fun receive(packet: DatagramPacket, timeoutMs: Int)

    fun send(packet: DatagramPacket)

    fun close()
}

/** A socket that carries one kind of traffic only (the way older PCs send). */
class SocketChannel(private val socket: DatagramSocket) : PacketChannel {
    override fun receive(packet: DatagramPacket, timeoutMs: Int) {
        socket.soTimeout = timeoutMs
        socket.receive(packet)
    }

    override fun send(packet: DatagramPacket) = socket.send(packet)

    override fun close() = socket.close()
}

/**
 * One socket, connected to the PC's port 9050, carrying everything: the only arrangement that survives a router.
 * The video lane reads the socket itself (one thread, no copying for the heavy traffic) and hands audio and
 * control replies to their lanes by the packet's header type, which is authenticated by the encryption.
 */
class SharedSocket(private val socket: DatagramSocket) {
    private val audioQueue = ArrayBlockingQueue<ByteArray>(256)
    private val controlQueue = ArrayBlockingQueue<ByteArray>(64)
    @Volatile private var videoClosed = false

    val video: PacketChannel = object : PacketChannel {
        override fun receive(packet: DatagramPacket, timeoutMs: Int) = readVideo(packet, timeoutMs)
        override fun send(packet: DatagramPacket) = socket.send(packet)
        override fun close() { videoClosed = true }
    }
    val audio: PacketChannel = QueueLane(audioQueue)
    val control: PacketChannel = QueueLane(controlQueue)

    private fun readVideo(packet: DatagramPacket, timeoutMs: Int) {
        val deadline = if (timeoutMs > 0) System.nanoTime() + timeoutMs * 1_000_000L else Long.MAX_VALUE
        while (true) {
            if (videoClosed || socket.isClosed) throw SocketException("closed")
            val remainingMs = if (deadline == Long.MAX_VALUE) 0L else (deadline - System.nanoTime()) / 1_000_000L
            if (deadline != Long.MAX_VALUE && remainingMs <= 0) throw SocketTimeoutException()
            socket.soTimeout = remainingMs.coerceAtMost(Int.MAX_VALUE.toLong()).toInt()
            packet.setData(packet.data) // full buffer again: receive() shrinks the length to the last datagram
            socket.receive(packet)
            when (route(packet.data, packet.offset, packet.length)) {
                Lane.VIDEO -> return
                Lane.AUDIO -> audioQueue.offer(packet.data.copyOfRange(packet.offset, packet.offset + packet.length)) // full: drop, like a busy socket
                Lane.CONTROL -> controlQueue.offer(packet.data.copyOfRange(packet.offset, packet.offset + packet.length))
                Lane.NONE -> Unit
            }
        }
    }

    private inner class QueueLane(private val queue: ArrayBlockingQueue<ByteArray>) : PacketChannel {
        @Volatile private var closed = false

        override fun receive(packet: DatagramPacket, timeoutMs: Int) {
            val deadline = if (timeoutMs > 0) System.nanoTime() + timeoutMs * 1_000_000L else Long.MAX_VALUE
            while (true) {
                if (closed || socket.isClosed) throw SocketException("closed")
                val waitMs = if (deadline == Long.MAX_VALUE) POLL_MS else minOf(POLL_MS, (deadline - System.nanoTime()) / 1_000_000L)
                if (waitMs <= 0) throw SocketTimeoutException()
                val d = queue.poll(waitMs, TimeUnit.MILLISECONDS) ?: continue
                val n = minOf(d.size, packet.data.size)
                d.copyInto(packet.data, 0, 0, n)
                packet.setData(packet.data, 0, n)
                packet.address = socket.inetAddress
                packet.port = socket.port
                return
            }
        }

        override fun send(packet: DatagramPacket) = socket.send(packet)

        override fun close() {
            closed = true
        }
    }

    enum class Lane { VIDEO, AUDIO, CONTROL, NONE }

    companion object {
        private const val POLL_MS = 200L

        /** Which lane a datagram belongs to, from its 'O' 'D' type header. */
        fun route(d: ByteArray, offset: Int, length: Int): Lane {
            if (length < 4 || d[offset] != 'O'.code.toByte() || d[offset + 1] != 'D'.code.toByte()) return Lane.NONE
            return when (d[offset + 2]) {
                Protocol.TYPE_SEALED_VIDEO -> Lane.VIDEO
                Protocol.TYPE_SEALED_AUDIO -> Lane.AUDIO
                Protocol.TYPE_SEALED -> Lane.CONTROL
                else -> Lane.NONE
            }
        }
    }
}
