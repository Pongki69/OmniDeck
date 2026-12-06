package com.remotegamestreamer.client

import com.remotegamestreamer.client.net.AccessKey
import com.remotegamestreamer.client.net.Protocol
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class AccessKeyTest {
    private fun hex(s: String) = ByteArray(s.length / 2) { s.substring(it * 2, it * 2 + 2).toInt(16).toByte() }
    private fun ByteArray.toHex() = joinToString("") { "%02X".format(it) }

    @Test
    fun passwordKeyMatchesThePc() {
        // HostServer.Tests Password_key_derivation_matches_the_phone asserts the same value (and Python's hashlib agrees).
        assertEquals("04B538AF9BBDF8C8E585834EA1A72E10CCFBF0D8A4387E64DBBBCA791E1407A4", AccessKey.derive("correct horse", 482_913_075).toHex())
    }

    @Test
    fun idsAreTypedAndShownLikeThePc() {
        assertEquals("482 913 075", AccessKey.format(482_913_075))
        assertEquals(482_913_075, AccessKey.parseId(" 482 913 075 "))
        assertEquals(482_913_075, AccessKey.parseId("482913075"))
        assertNull(AccessKey.parseId("192.168.1.20"))
        assertNull(AccessKey.parseId("12345"))
        assertNull(AccessKey.parseId("012345678"))
    }

    @Test
    fun lookupMatchesThePc() {
        assertEquals("4F440A0133ABC81C" + "00".repeat(32), Protocol.buildLookup(482_913_075).toHex())
        // The PC's reply, byte for byte (HostServer.Tests Lookup_answers_its_own_id_or_any_but_only_on_the_local_network).
        val reply = hex("4F440B0133ABC81C0109" + "GAMING-PC".toByteArray().toHex() + "00".repeat(21))
        val info = Protocol.parseLookupReply(reply, reply.size)!!
        assertEquals(482_913_075, info.id)
        assertEquals("GAMING-PC", info.name)
        assertTrue(info.hasPassword)
        assertNull(Protocol.parseLookupReply(reply, 20))
    }

    @Test
    fun passwordHelloIsThePcsLongerSize() {
        val hello = Protocol.buildHello(Protocol.PASSWORD_PIN, 1, 2, Protocol.StreamRequest(1080, 60, 30, Protocol.VIDEO_H264, true))
        val withPassword = Protocol.buildSecureHello(ByteArray(65), ByteArray(16), hello, ByteArray(AccessKey.SIZE))
        assertEquals(137, withPassword.size) // the PC's SecureHelloPasswordSize
        assertEquals(105, Protocol.buildSecureHello(ByteArray(65), ByteArray(16), hello).size)
    }
}
