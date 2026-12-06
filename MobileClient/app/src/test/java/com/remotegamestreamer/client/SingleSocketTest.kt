package com.remotegamestreamer.client

import com.remotegamestreamer.client.net.Protocol
import com.remotegamestreamer.client.net.SharedSocket
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.SocketTimeoutException

class SingleSocketTest {
    private fun hex(s: String) = ByteArray(s.length / 2) { s.substring(it * 2, it * 2 + 2).toInt(16).toByte() }
    private fun ByteArray.toHex() = joinToString("") { "%02X".format(it) }

    @Test
    fun helloAsksForOneSocket() {
        // The PC reads this exact hello (HostTests Single_socket_phones_get_media_on_the_hello_socket_and_the_welcome_says_so).
        val request = Protocol.StreamRequest(1080, 60, 30, Protocol.VIDEO_HEVC, true, singleSocket = true)
        assertEquals("4F44010140E2010028A029A038043C1E02000013", Protocol.buildHello(123456, 41000, 41001, request).toHex())
    }

    @Test
    fun welcomeSaysWhetherThePcTookIt() {
        fun welcome(flags: String) = Protocol.parseWelcome(hex("4F440201" + "00003C" + flags + "78563412" + "8007" + "3804" + "80BB0000"), 20)!!
        assertTrue(welcome("41").singleSocket)
        assertFalse(welcome("01").singleSocket) // older PC: separate sockets, as before
    }

    @Test
    fun packetsAreRoutedByTheirType() {
        assertEquals(SharedSocket.Lane.VIDEO, SharedSocket.route(hex("4F442101"), 0, 4))
        assertEquals(SharedSocket.Lane.AUDIO, SharedSocket.route(hex("4F442201"), 0, 4))
        assertEquals(SharedSocket.Lane.CONTROL, SharedSocket.route(hex("4F442001"), 0, 4))
        assertEquals(SharedSocket.Lane.NONE, SharedSocket.route(hex("58582101"), 0, 4))
        assertEquals(SharedSocket.Lane.NONE, SharedSocket.route(hex("4F44"), 0, 2))
    }

    @Test
    fun oneRealSocketFeedsAllThreeLanes() {
        val loopback = InetAddress.getLoopbackAddress()
        DatagramSocket(0, loopback).use { pc ->
            DatagramSocket(0, loopback).use { phone ->
                phone.connect(loopback, pc.localPort)
                val shared = SharedSocket(phone)
                fun send(type: Int, tag: Int) {
                    val d = byteArrayOf('O'.code.toByte(), 'D'.code.toByte(), type.toByte(), 1, tag.toByte())
                    pc.send(DatagramPacket(d, d.size, loopback, phone.localPort))
                }
                send(0x22, 1) // audio
                send(0x20, 2) // a control reply (keyboard ack, pong)
                send(0x21, 3) // video

                val packet = DatagramPacket(ByteArray(64), 64)
                shared.video.receive(packet, 2000) // reads past audio and control, handing them on
                assertEquals(3, packet.data[4].toInt())
                shared.audio.receive(packet, 500)
                assertEquals(1, packet.data[4].toInt())
                assertEquals(5, packet.length)
                shared.control.receive(packet, 500)
                assertEquals(2, packet.data[4].toInt())

                val timedOut = runCatching { shared.audio.receive(packet, 50) }.exceptionOrNull()
                assertTrue(timedOut is SocketTimeoutException)
            }
        }
    }
}
