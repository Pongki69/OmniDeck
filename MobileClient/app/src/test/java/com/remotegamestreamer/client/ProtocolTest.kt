package com.remotegamestreamer.client

import com.remotegamestreamer.client.decoder.FrameReassembler
import com.remotegamestreamer.client.input.ControlKind
import com.remotegamestreamer.client.input.ControllerState
import com.remotegamestreamer.client.input.HudCatalog
import com.remotegamestreamer.client.input.CameraMotion
import com.remotegamestreamer.client.input.HudLayout
import com.remotegamestreamer.client.input.InputNormalizer
import com.remotegamestreamer.client.net.Crypto
import com.remotegamestreamer.client.net.Protocol
import com.remotegamestreamer.client.net.SessionKeys
import com.remotegamestreamer.client.net.StreamCipher
import com.remotegamestreamer.client.update.UpdateRules
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.math.BigInteger
import java.security.GeneralSecurityException
import java.security.KeyFactory
import java.security.interfaces.ECPublicKey
import java.security.spec.ECPrivateKeySpec

private fun hex(s: String) = ByteArray(s.length / 2) { s.substring(it * 2, it * 2 + 2).toInt(16).toByte() }
private fun ByteArray.toHex() = joinToString("") { "%02X".format(it) }

class ProtocolTest {
    /** Same bytes are asserted by HostTests.cs on the PC side. */
    private val goldenInput = "4F44030178563412020000000102FF803412CDAB00801027F0D800FE03"

    @Test
    fun inputDatagramMatchesHostLayout() {
        val s = ControllerState().apply {
            buttons = 0x0201
            leftTrigger = 255
            rightTrigger = 128
            thumbLX = 0x1234
            thumbLY = 0xABCD.toShort()
            thumbRX = Short.MIN_VALUE
            thumbRY = 10000
            mouseDeltaX = -10000
            mouseDeltaY = -512
            mouseButtons = 3
        }
        val out = ByteArray(Protocol.INPUT_SIZE)
        Protocol.writeInput(out, 0x12345678, 2, s)
        assertEquals(goldenInput, out.toHex())
    }

    @Test
    fun helloMatchesHostLayout() {
        val request = Protocol.StreamRequest(maxHeight = 1080, fps = 60, bitrateMbps = 30, codec = Protocol.VIDEO_HEVC, sound = true)
        assertEquals("4F44010140E2010028A029A038043C1E02000003", Protocol.buildHello(123456, 41000, 41001, request).toHex())
    }

    @Test
    fun helloSaysWhichButtonConfirms() {
        // The PC reads these exact bytes (HostServer.Tests ConfirmButtonTests): 03 = keep the PC's, 07 = A confirms, 0F = B confirms.
        val withB = Protocol.StreamRequest(1080, 60, 30, Protocol.VIDEO_HEVC, true, confirmWithB = true)
        assertEquals("4F44010140E2010028A029A038043C1E0200000F", Protocol.buildHello(123456, 41000, 41001, withB).toHex())
        val withA = Protocol.StreamRequest(1080, 60, 30, Protocol.VIDEO_HEVC, true, confirmWithB = false)
        assertEquals("4F44010140E2010028A029A038043C1E02000007", Protocol.buildHello(123456, 41000, 41001, withA).toHex())
    }

    @Test
    fun welcomeCarriesThePcsConfirmButton() {
        fun flags(f: String) = Protocol.parseWelcome(hex("4F440201" + "00003C" + f + "78563412" + "8007" + "3804" + "80BB0000"), 20)!!.confirmWithB
        assertEquals(null, flags("01"))  // older PC: keep the phone's
        assertEquals(false, flags("11")) // A confirms
        assertEquals(true, flags("31"))  // B confirms
    }

    @Test
    fun bitrateAbove255MatchesHostLayout() {
        val request = Protocol.StreamRequest(1080, 60, 300, Protocol.VIDEO_HEVC, true)
        assertEquals("4F44010140E2010028A029A038043C2C02000103", Protocol.buildHello(123456, 41000, 41001, request).toHex())
    }

    @Test
    fun helloCarriesAv1AndTheStreamingMode() {
        val request = Protocol.StreamRequest(1080, 60, 30, Protocol.VIDEO_AV1, true, Protocol.PROFILE_ULTRA_LOW)
        val hello = Protocol.buildHello(123456, 41000, 41001, request)
        assertEquals(3, hello[16].toInt()) // the PC's CodecAv1
        assertEquals(1, hello[17].toInt()) // the PC's LatencyProfile.UltraLow
    }

    @Test
    fun prefsMatchHostLayoutAndReplyParses() {
        // Same bytes as the PC's Prefs_bytes_match_the_phone.
        assertEquals("4F440E0133ABC81C0201", Protocol.buildPrefs(0x1CC8AB33, 2, true).toHex())
        assertEquals("4F440E0133ABC81C0300", Protocol.buildPrefs(0x1CC8AB33, 3, false).toHex())
        // With the overlay and playback the PC copies: same bytes as the PC's test.
        // The phone's overlay and the PC's are separate (0x10); 0x40 sets the PC's, 0x20 turns it on.
        assertEquals("4F440E0133ABC81C031E", Protocol.buildPrefs(0x1CC8AB33, 3, false, overlay = true, smoothPlayback = true).toHex())
        assertEquals("4F440E0133ABC81C0315", Protocol.buildPrefs(0x1CC8AB33, 3, true, overlay = false, smoothPlayback = false).toHex())
        assertEquals("4F440E0133ABC81C037E", Protocol.buildPrefs(0x1CC8AB33, 3, false, overlay = true, smoothPlayback = true, pcOverlay = true).toHex())
        assertEquals("4F440E0133ABC81C035E", Protocol.buildPrefs(0x1CC8AB33, 3, false, overlay = true, smoothPlayback = true, pcOverlay = false).toHex())
        assertEquals(5, Protocol.parsePrefsReply(hex("4F440F010500"), 6))
        assertEquals(null, Protocol.parsePrefsReply(hex("4F440D010500"), 6))
        assertEquals(null, Protocol.parsePrefsReply(hex("4F440F01050000"), 7))
    }

    @Test
    fun pingMatchesHostLayoutAndPongParses() {
        assertEquals("4F440C01785634122A000000", Protocol.buildPing(0x12345678, 42).toHex())
        assertEquals(42, Protocol.parsePong(hex("4F440D012A000000"), 8))
        assertEquals(null, Protocol.parsePong(hex("4F4406012A000000"), 8))
    }

    @Test
    fun welcomeReportsTheCodecThePcChose() {
        val av1 = Protocol.parseWelcome(hex("4F440201" + "00023C00" + "78563412" + "8007" + "3804" + "80BB0000"), 20)!!
        assertEquals(Protocol.VIDEO_AV1, av1.codec)
    }

    @Test
    fun keyboardMatchesHostLayout() {
        assertEquals(
            "4F440501785634120700000003004100E900",
            Protocol.buildKeyboard(0x12345678, 7, "Aé", Protocol.KEY_ENTER).toHex(),
        )
    }

    @Test
    fun keyboardAckParses() {
        val ack = Protocol.parseKeyboardAck(hex("4F4406010700000001"), 9)!!
        assertEquals(7, ack.id)
        assertTrue(ack.accepted)
        assertEquals(null, Protocol.parseKeyboardAck(hex("4F4402010700000001"), 9))
    }

    @Test
    fun welcomeParses() {
        val w = Protocol.parseWelcome(hex("4F440201" + "00003C00" + "78563412" + "8007" + "3804" + "80BB0000"), 20)!!
        assertEquals(Protocol.STATUS_OK, w.status)
        assertEquals(0x12345678, w.token)
        assertEquals(1920, w.width)
        assertEquals(1080, w.height)
        assertEquals(48000, w.sampleRate)
        assertFalse(w.mouseEnabled)
    }

    @Test
    fun welcomeReportsMouseEnabled() {
        val w = Protocol.parseWelcome(hex("4F440201" + "00003C01" + "78563412" + "8007" + "3804" + "80BB0000"), 20)!!
        assertTrue(w.mouseEnabled)
    }
}

class UpdateRulesTest {
    @Test
    fun onlyHigherVersionsCount() {
        assertTrue(UpdateRules.isNewer("v1.2.3", "1.2.2"))
        assertTrue(UpdateRules.isNewer("v1.10.0", "1.9.9"))
        assertTrue(UpdateRules.isNewer("v2.0.0", "1.99.99"))
        assertFalse(UpdateRules.isNewer("v1.2.3", "1.2.3"))
        assertFalse(UpdateRules.isNewer("v1.2.2", "1.2.3"))
    }

    @Test
    fun malformedVersionsNeverCount() {
        assertFalse(UpdateRules.isNewer("latest", "1.0.0"))
        assertFalse(UpdateRules.isNewer("v2.0", "1.0.0"))
        assertFalse(UpdateRules.isNewer("v2.0.0", ""))
    }

    @Test
    fun onlyThisProjectsReleasesAreTrusted() {
        assertTrue(UpdateRules.isTrustedDownload("https://github.com/Pongki69/OmniDeck/releases/download/v1.0.0/OmniDeck.apk"))
        assertFalse(UpdateRules.isTrustedDownload("https://example.com/OmniDeck.apk"))
        assertFalse(UpdateRules.isTrustedDownload("http://github.com/Pongki69/OmniDeck/releases/download/v1.0.0/OmniDeck.apk"))
    }
}

class CryptoTest {
    // Generated independently with Node's crypto module. The same values are asserted by HostTests.cs.
    private val clientPublic = hex("040217E617F0B6443928278F96999E69A23A4F2C152BDF6D6CDF66E5B80282D4ED194A7DEBCB97712D2DDA3CA85AA8765A56F45FC758599652F2897C65306E5794")
    private val hostPublic = hex("04D65A93977CAA3D1B081852FF57A79E465F1660577304BAEAD505DD3A48589CF350185E895372DF6221EA3A137557E473FDDB6755F05BD507C3C533FCE9C91285")
    private val goldenBye = hex("4F44200101000000000000007C501143F62F97E45E6D40442FA0340A68A2DFDE8D21510A")
    private val hello = hex("4F44010140E2010028A029A038043C1E02000000")

    private val params = (Crypto.newKeyPair().public as ECPublicKey).params

    private fun keys(): SessionKeys {
        val privateKey = KeyFactory.getInstance("EC").generatePrivate(ECPrivateKeySpec(BigInteger("11".repeat(32), 16), params))
        return SessionKeys(Crypto.sharedSecret(privateKey, Crypto.decodePublic(hostPublic, params)), clientPublic, hostPublic)
    }

    private fun label(l: String) = "OmniDeck $l".toByteArray()

    @Test
    fun secureHelloMatchesTheOtherImplementations() {
        assertEquals(
            "4F440901" + clientPublic.toHex() + "93C932B6D50F8C6C0EC2981ECBA93CAEFAED192B466707D1CC174731D1EC65846BDBC60C",
            Protocol.buildSecureHello(clientPublic, keys().helloKey, hello).toHex(),
        )
    }

    @Test
    fun customResolutionRidesInTheHelloExtra() {
        val plain = Protocol.StreamRequest(1080, 60, 30, Protocol.VIDEO_HEVC_10, true)
        assertEquals(null, Protocol.buildHelloExtra(plain))
        val extra = Protocol.buildHelloExtra(plain.copy(customWidth = 2560, customHeight = 1080))!!
        assertEquals(Protocol.HELLO_EXTRA_SIZE, extra.size)
        assertEquals("000A3804", extra.toHex().take(8)) // 2560, 1080 little-endian
        val hello = ByteArray(20)
        assertEquals(113, Protocol.buildSecureHello(ByteArray(65), ByteArray(16), hello, extra = extra).size)
        assertEquals(145, Protocol.buildSecureHello(ByteArray(65), ByteArray(16), hello, ByteArray(32), extra).size)
        assertEquals(Protocol.VIDEO_HEVC, Protocol.baseCodec(Protocol.VIDEO_HEVC_10))
        assertEquals(Protocol.VIDEO_AV1, Protocol.baseCodec(Protocol.VIDEO_AV1_10))
    }

    @Test
    fun sealMatchesTheOtherImplementations() {
        assertEquals(goldenBye.toHex(), keys().clientToHost.seal(hex("4F44040178563412")).toHex())
    }

    @Test
    fun derivedKeysMatchTheOtherImplementations() {
        val privateKey = KeyFactory.getInstance("EC").generatePrivate(ECPrivateKeySpec(BigInteger("11".repeat(32), 16), params))
        val secret = Crypto.sharedSecret(privateKey, Crypto.decodePublic(hostPublic, params))
        val salt = clientPublic + hostPublic
        assertEquals("2E4FD57A1361FA02F748AA4B6F2F33EA0B16B410DBF08B2A7E54E8AC421DB569", Crypto.hkdf(secret, salt, label("video")).toHex())
        assertEquals("64B1858B09A431397EDF739DBD213DCB115D485637087A164C88240B5948A4C4", Crypto.hkdf(secret, salt, label("audio")).toHex())
    }

    @Test
    fun publicKeysRoundTrip() {
        val pair = Crypto.newKeyPair()
        val encoded = Crypto.encodePublic(pair.public)
        assertEquals(Crypto.PUBLIC_KEY_SIZE, encoded.size)
        assertArrayEquals(encoded, Crypto.encodePublic(Crypto.decodePublic(encoded, params)))
    }

    @Test(expected = GeneralSecurityException::class)
    fun pointsOffTheCurveAreRejected() {
        val bad = hostPublic.copyOf()
        bad[64] = (bad[64] + 1).toByte()
        Crypto.decodePublic(bad, params)
    }

    @Test
    fun sealedPacketsOpenAndEachUsesANewCounter() {
        val cipher = StreamCipher(ByteArray(32) { 7 })
        val first = cipher.seal(byteArrayOf(1, 2, 3))
        val second = cipher.seal(byteArrayOf(1, 2, 3))
        assertFalse(first.contentEquals(second))

        val out = ByteArray(16)
        assertEquals(3, cipher.open(first, first.size, out))
        assertArrayEquals(byteArrayOf(1, 2, 3), out.copyOf(3))
    }

    @Test
    fun tamperingAndWrongKeysAreRejected() {
        val cipher = StreamCipher(ByteArray(32) { 7 })
        val packet = cipher.seal(byteArrayOf(1, 2, 3))
        val out = ByteArray(16)

        assertEquals(-1, StreamCipher(ByteArray(32) { 8 }).open(packet, packet.size, out))

        val tampered = packet.copyOf().also { it[13] = (it[13] + 1).toByte() }
        assertEquals(-1, cipher.open(tampered, tampered.size, out))

        val wrongCounter = packet.copyOf().also { it[4] = 9 }
        assertEquals(-1, cipher.open(wrongCounter, wrongCounter.size, out))
    }
}

class FrameReassemblerTest {
    // Frame bytes 01..0A, payload 4, id 7, keyframe. Same shards asserted by HostTests.cs.
    private val s0 = hex("4F441001070000000A00000000000300010001020304")
    private val s1 = hex("4F441001070000000A00000001000300010005060708")
    private val s2 = hex("4F441001070000000A000000020003000100090A")
    private val parity = hex("4F441001070000000A0000000300030003000D0E040C")
    private val expected = ByteArray(10) { (it + 1).toByte() }

    private fun run(vararg shards: ByteArray): List<ByteArray> {
        val out = ArrayList<ByteArray>()
        val r = FrameReassembler(4) { d, n, _ -> out.add(d.copyOf(n)) }
        shards.forEach { r.push(it, it.size) }
        return out
    }

    @Test fun allShards() = assertArrayEquals(expected, run(s0, s1, s2, parity).single())
    @Test fun repairsLostFirst() = assertArrayEquals(expected, run(s1, s2, parity).single())
    @Test fun repairsLostMiddle() = assertArrayEquals(expected, run(parity, s0, s2).single())
    @Test fun repairsLostShortLast() = assertArrayEquals(expected, run(s0, s1, parity).single())
    @Test fun twoLossesCannotComplete() = assertTrue(run(s0, parity).isEmpty())
    @Test fun duplicatesDeliverOnce() = assertEquals(1, run(s0, s0, s1, s1, s2, s2, parity).size)

    private fun frame(id: Int, key: Boolean, vararg body: Byte): ByteArray {
        val h = ByteArray(FrameReassembler.HEADER_SIZE + body.size)
        "OD".toByteArray().copyInto(h)
        h[2] = Protocol.TYPE_VIDEO
        h[3] = 1
        h[4] = id.toByte()
        h[8] = body.size.toByte()
        h[14] = 1
        h[16] = if (key) 1 else 0
        body.copyInto(h, FrameReassembler.HEADER_SIZE)
        return h
    }

    @Test
    fun nothingIsDeliveredBeforeTheFirstKeyframe() {
        val got = run(frame(1, false, 1), frame(2, true, 2), frame(3, false, 3))
        assertEquals(listOf(2.toByte(), 3.toByte()), got.map { it[0] })
    }

    @Test
    fun lateFrameAfterNewerOneIsDropped() {
        val got = run(frame(1, true, 1), frame(3, false, 3), frame(2, false, 2))
        assertEquals(listOf(1.toByte(), 3.toByte()), got.map { it[0] })
    }

    @Test
    fun malformedDatagramsAreIgnored() {
        assertTrue(run(ByteArray(3), ByteArray(40), hex("4F441001070000000A000000090003000100")).isEmpty())
    }
}

class HudLayoutTest {
    @Test
    fun catalogIdsAreUniqueAndSafeToStore() {
        val ids = HudCatalog.controls.map { it.id }
        assertEquals(ids.size, ids.toSet().size)
        assertTrue(ids.none { it.contains(',') || it.contains(';') })
    }

    @Test
    fun everyXboxInputHasAControl() {
        val bits = HudCatalog.controls.fold(0) { acc, c -> acc or c.bit }
        assertEquals((1 shl 15) - 1, bits)
        assertTrue(HudCatalog.controls.any { it.kind == ControlKind.LEFT_TRIGGER })
        assertTrue(HudCatalog.controls.any { it.kind == ControlKind.RIGHT_TRIGGER })
    }

    @Test
    fun layoutSurvivesSaveAndLoad() {
        val a = HudLayout()
        a.move("a", 0.25f, 0.75f)
        a.resize("a", 0.5f)
        a.toggleVisible("l3")

        val b = HudLayout.parse(a.serialize())
        assertEquals(0.25f, b.placement("a").fx, 0.0001f)
        assertEquals(0.75f, b.placement("a").fy, 0.0001f)
        assertEquals(1.5f, b.placement("a").scale, 0.0001f)
        assertFalse(b.placement("l3").visible)
        assertTrue(b.placement("b").visible)
    }

    @Test
    fun positionsAndSizesStayInBounds() {
        val l = HudLayout()
        l.move("a", -3f, 9f)
        l.resize("a", 50f)
        assertEquals(0f, l.placement("a").fx, 0f)
        assertEquals(1f, l.placement("a").fy, 0f)
        assertEquals(HudLayout.MAX_SCALE, l.placement("a").scale, 0f)
    }

    @Test
    fun stickCanBeHiddenAndRestoredFromSavedData() {
        val l = HudLayout()
        l.toggleVisible("stick")
        assertFalse(l.placement("stick").visible)
        assertFalse(HudLayout.parse("stick,0.5,0.5,1.0,0").placement("stick").visible)
    }

    @Test
    fun damagedDataFallsBackToDefaults() {
        val l = HudLayout.parse("nonsense;a,NaN,1,1,1;b,x,y,z,1;unknown,0.1,0.1,1,1;;")
        assertEquals(0.88f, l.placement("a").fx, 0f)
        assertEquals(0.95f, l.placement("b").fx, 0f)
        assertEquals(1f, HudLayout.parse(null).placement("a").scale, 0f)
    }

    @Test
    fun eachControlHasExactlyOneDestination() {
        val l = HudLayout()
        val folder = l.createDrawer("Utility")!!
        assertEquals(HudLayout.MAIN, l.destination("guide"))

        l.setDestination("guide", folder)
        assertEquals(folder, l.destination("guide"))
        assertEquals(listOf("guide"), l.drawerControls(folder))

        l.setDestination("guide", HudLayout.HIDDEN)
        assertEquals(HudLayout.HIDDEN, l.destination("guide"))
        assertTrue(l.drawerControls(folder).isEmpty())

        l.setDestination("guide", HudLayout.MAIN)
        assertTrue(l.placement("guide").visible)
        assertEquals(null, l.placement("guide").drawerId)
    }

    @Test
    fun sticksAndFolderButtonsCannotGoInFolders() {
        val l = HudLayout()
        val folder = l.createDrawer()!!
        l.setDestination("stick", folder)
        l.setDestination(folder, "more")
        assertEquals(HudLayout.MAIN, l.destination("stick"))
        assertEquals(null, l.placement(folder).drawerId)
    }

    @Test
    fun deletingAFolderMovesItsControlsToTheMainHud() {
        val l = HudLayout()
        val folder = l.createDrawer("Utility")!!
        l.setDestination("guide", folder)
        l.setDestination("l3", folder)
        assertTrue(l.deleteDrawer(folder))
        assertEquals(HudLayout.MAIN, l.destination("guide"))
        assertEquals(HudLayout.MAIN, l.destination("l3"))
        assertFalse(folder in l.drawerIds())
        assertFalse(l.deleteDrawer("more"))
    }

    @Test
    fun foldersKeepNameAndAutoCollapseThroughSaveAndLoad() {
        val l = HudLayout()
        val folder = l.createDrawer("Utility", "star")!!
        l.renameDrawer(folder, "Menus")
        l.placement(folder).autoCollapse = false
        l.placement(folder).openDirection = HudLayout.OPEN_LEFT
        l.setDestination("sens", folder)

        val loaded = HudLayout.parse(l.serialize())
        assertEquals("Menus", loaded.drawerName(folder))
        assertEquals("star", loaded.placement(folder).iconPreset)
        assertFalse(loaded.placement(folder).autoCollapse)
        assertEquals(folder, loaded.destination("sens"))
        assertTrue(loaded.placement("more").autoCollapse)
        assertEquals(HudLayout.OPEN_LEFT, loaded.placement(folder).openDirection)
        assertEquals(HudLayout.OPEN_AUTO, loaded.placement("more").openDirection)
        // Layouts saved before the direction existed (16 fields) still load.
        val old = l.serialize().split(';').joinToString(";") { it.substringBeforeLast(',') }
        assertEquals(HudLayout.OPEN_AUTO, HudLayout.parse(old).placement(folder).openDirection)
        assertEquals("Menus", HudLayout.parse(old).drawerName(folder))
    }

    @Test
    fun hideAllKeepsAWayBack() {
        val l = HudLayout()
        l.setAllVisible(false)
        assertTrue(l.placement("hud").visible)
        assertTrue(l.placement("edit").visible)
        assertFalse(l.placement("a").visible)
    }

    @Test
    fun layoutsSavedByOlderVersionsStillLoad() {
        // 15 fields, before folders had the auto-collapse setting.
        val old = "a,0.5,0.5,1.0,1,,0,-1,0,100,,default,,0,"
        val l = HudLayout.parse(old)
        assertEquals(0.5f, l.placement("a").fx, 0f)
        assertTrue(l.placement("more").autoCollapse)
    }

    @Test
    fun resetRestoresDefaults() {
        val l = HudLayout()
        l.move("y", 0.1f, 0.1f)
        l.toggleVisible("y")
        l.reset()
        assertEquals(0.88f, l.placement("y").fx, 0f)
        assertTrue(l.placement("y").visible)
    }
}

class CameraMotionTest {
    private val out = ShortArray(2)

    /** Runs until the stick returns to center and returns total travel in ms of full stick. */
    private fun CameraMotion.drain(): Float {
        var travel = 0f
        repeat(2000) {
            step(5f, out)
            travel += out[0] / 32767f * 5f
        }
        return travel
    }

    private fun swipe(gain: Float, dp: Float): Float = CameraMotion().run {
        add(dp, 0f, gain)
        drain()
    }

    @Test
    fun higherSensitivityGivesMoreTravelForAFastSwipe() {
        val at100 = swipe(0.75f, 200f)
        val at400 = swipe(3f, 200f)
        assertEquals(150f, at100, 8f)
        assertEquals(400f, at400, 8f)
    }

    @Test
    fun stickNeverLeavesItsRangeAndKeepsItsDirection() {
        val motion = CameraMotion()
        motion.add(3000f, 4000f, 3f)
        motion.step(5f, out)
        assertEquals(0.6f, out[0] / 32767f, 0.01f)
        assertEquals(0.8f, out[1] / 32767f, 0.01f)
    }

    @Test
    fun coastingAfterTheFingerStopsIsLimited() {
        val motion = CameraMotion(maxPending = 400f)
        motion.add(100000f, 0f, 3f)
        repeat(110) { motion.step(5f, out) } // 400 ms at full stick, then a short ease back to center
        assertEquals(0.toShort(), out[0])
    }

    @Test
    fun reversingCancelsWhatIsStillPending() {
        val motion = CameraMotion()
        motion.add(100f, 0f, 3f)
        motion.add(-100f, 0f, 3f)
        motion.step(5f, out)
        assertEquals(0.toShort(), out[0])
    }

    @Test
    fun aLongStallCannotOvershootBackwards() {
        val motion = CameraMotion()
        motion.add(1f, 0f, 1f)
        motion.step(5000f, out)
        motion.step(5f, out)
        assertEquals(0.toShort(), out[0])
    }

    @Test
    fun aSmallSwipeStaysSmoothAndStillArrives() {
        val motion = CameraMotion()
        motion.add(10f, 0f, 0.75f) // 7.5 ms of full stick
        motion.step(5f, out)
        assertTrue(out[0] / 32767f < 0.7f)
        assertEquals(7.5f - out[0] / 32767f * 5f, motion.drain(), 0.6f)
    }

    @Test
    fun horizontalAndVerticalSensitivityAreIndependent() {
        val motion = CameraMotion()
        motion.add(1f, 1f, gainX = 2f, gainY = 0.5f)
        motion.step(5f, out)
        assertEquals(4f, out[0].toFloat() / out[1], 0.01f)
    }
}

class InputNormalizerTest {
    @Test
    fun axisCoversFullRange() {
        assertEquals(32767.toShort(), InputNormalizer.axis(1f))
        assertEquals((-32768).toShort(), InputNormalizer.axis(-1f))
        assertEquals(32767.toShort(), InputNormalizer.axis(5f))
        assertEquals(0.toShort(), InputNormalizer.axis(0f))
    }

    @Test
    fun stickUpIsPositiveY() {
        val out = ShortArray(2)
        InputNormalizer.stick(0f, -100f, 100f, out)
        assertEquals(0.toShort(), out[0])
        assertEquals(32767.toShort(), out[1])
    }

    @Test
    fun deadzoneAndClamp() {
        val out = ShortArray(2)
        InputNormalizer.stick(5f, 0f, 100f, out)
        assertEquals(0.toShort(), out[0])

        InputNormalizer.stick(500f, 0f, 100f, out)
        assertEquals(32767.toShort(), out[0])
        assertFalse(out[1] != 0.toShort())
    }
}

class PlaybackHintTest {
    private fun hex(s: String) = ByteArray(s.length / 2) { s.substring(it * 2, it * 2 + 2).toInt(16).toByte() }

    @Test
    fun welcomeFlagsCarryMouseAndPlaybackHint() {
        // Flags 0x05: mouse on (bit 0), playback hint 2 = lowest latency (bits 1-2). Same bytes as the PC test.
        val w = Protocol.parseWelcome(hex("4F440201" + "00003C05" + "78563412" + "8007" + "3804" + "80BB0000"), 20)!!
        assertTrue(w.mouseEnabled)
        assertEquals(Protocol.PLAYBACK_HINT_LOWEST_LATENCY, w.playbackHint)
    }

    @Test
    fun extendedKeysAreAnnouncedInBitThree() {
        // Flags 0x09: mouse on and extended keys. Same bytes as the PC test.
        val w = Protocol.parseWelcome(hex("4F440201" + "00003C09" + "78563412" + "8007" + "3804" + "80BB0000"), 20)!!
        assertTrue(w.mouseEnabled)
        assertTrue(w.extendedKeys)
        assertEquals(Protocol.PLAYBACK_HINT_NONE, w.playbackHint)
        assertEquals(false, Protocol.parseWelcome(hex("4F440201" + "00003C05" + "78563412" + "8007" + "3804" + "80BB0000"), 20)!!.extendedKeys)
    }

    @Test
    fun keyboardCarriesModifiersInByteThirteen() {
        assertEquals(
            "4F44050178563412070000000805",
            Protocol.buildKeyboard(0x12345678, 7, "", Protocol.KEY_DELETE, Protocol.MOD_CTRL or Protocol.MOD_SHIFT).toHex(),
        )
        // Unknown modifier bits never leave the phone.
        assertEquals(Protocol.MOD_ALL.toByte(), Protocol.buildKeyboard(1, 1, "", Protocol.KEY_NONE, 0xFF)[13])
    }

    @Test
    fun oldPcsSendNoHint() {
        val w = Protocol.parseWelcome(hex("4F440201" + "00003C01" + "78563412" + "8007" + "3804" + "80BB0000"), 20)!!
        assertEquals(Protocol.PLAYBACK_HINT_NONE, w.playbackHint)
    }

    @Test
    fun inputModeMatchesThePc() {
        val d = Protocol.buildInputMode(0x01020304, together = true)
        assertArrayEquals(byteArrayOf('O'.code.toByte(), 'D'.code.toByte(), 0x12, 1, 4, 3, 2, 1, 1), d)
        val ack = byteArrayOf('O'.code.toByte(), 'D'.code.toByte(), 0x13, 1, 0)
        assertEquals(false, Protocol.parseInputModeAck(ack, ack.size))
        assertEquals(null, Protocol.parseInputModeAck(ack, 4))
    }

    @Test
    fun hexChartColoursAreRead() {
        assertEquals(0xFF33AAFFL, AppSettings.parseHexColor("#33aaff"))
        assertEquals(0xFF33AAFFL, AppSettings.parseHexColor(" 33AAFF "))
        assertEquals(0xFF33AAFFL, AppSettings.parseHexColor("#3AF"))
        assertEquals(null, AppSettings.parseHexColor("#33AAF"))
        assertEquals(null, AppSettings.parseHexColor("#GGGGGG"))
        assertEquals("#33AAFF", AppSettings.formatHexColor(0xFF33AAFFL))
    }
}
