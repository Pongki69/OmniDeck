package com.remotegamestreamer.client.net

import com.remotegamestreamer.client.input.ControllerState
import java.nio.ByteBuffer
import java.nio.ByteOrder
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/** Wire format shared with HostServer/Network/Protocol.cs. All integers little-endian. */
object Protocol {
    const val TYPE_HELLO: Byte = 0x01
    const val TYPE_WELCOME: Byte = 0x02
    const val TYPE_INPUT: Byte = 0x03
    const val TYPE_BYE: Byte = 0x04
    const val TYPE_KEYBOARD: Byte = 0x05
    const val TYPE_KEYBOARD_ACK: Byte = 0x06
    const val TYPE_KEY_REQUEST: Byte = 0x07
    const val TYPE_KEY_REPLY: Byte = 0x08
    const val TYPE_SECURE_HELLO: Byte = 0x09
    const val TYPE_PING: Byte = 0x0C
    const val TYPE_PONG: Byte = 0x0D
    /** Shared preferences (the theme colour), sent once after connecting. Older PCs don't answer it. */
    const val TYPE_PREFS: Byte = 0x0E
    const val TYPE_PREFS_REPLY: Byte = 0x0F
    const val TYPE_VIDEO: Byte = 0x10
    const val TYPE_AUDIO: Byte = 0x11
    const val TYPE_SEALED: Byte = 0x20
    /** Phone to PC: keep the virtual controller connected while the mouse and keyboard are used, or not. Older PCs don't answer. */
    const val TYPE_INPUT_MODE: Byte = 0x12
    const val TYPE_INPUT_MODE_ACK: Byte = 0x13
    const val INPUT_MODE_SIZE = 9      // hdr | token u32 | mode u8
    const val INPUT_MODE_ACK_SIZE = 5  // hdr | mode u8
    const val INPUT_MODE_ONE_AT_A_TIME = 0
    const val INPUT_MODE_TOGETHER = 1

    const val HELLO_SIZE = 20
    const val WELCOME_SIZE = 20

    /** Hello features byte: we understand the playback hint in the Welcome flags (OmniDeck 1.1). */
    const val FEATURE_PLAYBACK_HINT: Byte = 0x01

    /** Hello features byte: we may send the extended keys and modifiers below. */
    const val FEATURE_EXTENDED_KEYS: Byte = 0x02

    /** Hello features byte: we say which button confirms in the PC's menus (with [FEATURE_CONFIRM_WITH_B]). */
    const val FEATURE_CONFIRM_CHOICE: Byte = 0x04

    /** Hello features byte, with [FEATURE_CONFIRM_CHOICE]: B confirms and A goes back. */
    const val FEATURE_CONFIRM_WITH_B: Byte = 0x08

    /** Welcome flags bit: the PC understands extended keys and modifiers. Older PCs leave it clear. */
    const val WELCOME_EXTENDED_KEYS = 0x08

    /** Single-socket mode: sealed video and audio, told apart from control replies (TYPE_SEALED) by this type. */
    const val TYPE_SEALED_VIDEO: Byte = 0x21
    const val TYPE_SEALED_AUDIO: Byte = 0x22
    /** Hello features bit: send video and audio back on the socket the hello came from (works through routers). */
    const val FEATURE_SINGLE_SOCKET = 0x10
    /** Welcome flags bit: the PC took single-socket mode. Older PCs leave it clear and use the separate ports. */
    const val WELCOME_SINGLE_SOCKET = 0x40

    const val TYPE_LOOKUP: Byte = 0x0A
    const val TYPE_LOOKUP_REPLY: Byte = 0x0B
    const val LOOKUP_SIZE = 40
    const val MAX_LOOKUP_NAME = 30
    const val LOOKUP_HAS_PASSWORD = 0x01
    /** The PIN sent with the access password instead (no real PIN is this large). */
    const val PASSWORD_PIN = -1

    /** Welcome flags bit: the PC states its confirm button (bit [WELCOME_CONFIRM_WITH_B]). Older PCs leave both clear. */
    const val WELCOME_CONFIRM_CHOICE = 0x10
    const val WELCOME_CONFIRM_WITH_B = 0x20

    /** Welcome playback hint from a PC game profile: keep the phone setting, smooth, or lowest latency. */
    const val PLAYBACK_HINT_NONE = 0
    const val PLAYBACK_HINT_SMOOTH = 1
    const val PLAYBACK_HINT_LOWEST_LATENCY = 2
    const val INPUT_SIZE = 12 + ControllerState.SIZE
    const val BYE_SIZE = 8
    const val KEYBOARD_HEADER_SIZE = 14
    const val MAX_KEYBOARD_CHARS = 256
    const val KEYBOARD_ACK_SIZE = 9
    const val KEY_REQUEST_SIZE = 69
    const val KEY_REPLY_SIZE = 69
    const val SEALED_HEADER_SIZE = 12
    const val PING_SIZE = 12
    const val PONG_SIZE = 8
    const val PREFS_SIZE = 10        // hdr | token u32 | theme u8 | flags u8
    const val PREFS_REPLY_SIZE = 6   // hdr | theme u8 | reserved u8
    /** Prefs flag: the theme was changed on this phone, so the PC adopts it. */
    const val PREFS_THEME_CHANGED = 0x01
    /** Prefs flags: the performance overlay is on, these options are present, playback is smooth. The PC copies them. */
    const val PREFS_OVERLAY_ON = 0x02
    const val PREFS_HAS_OPTIONS = 0x04
    const val PREFS_SMOOTH_PLAYBACK = 0x08
    /** Prefs flags: this phone has its own overlay and one for the PC (bit 4); set the PC's (bit 6) to bit 5. */
    const val PREFS_SEPARATE_OVERLAYS = 0x10
    const val PREFS_PC_OVERLAY_ON = 0x20
    const val PREFS_SET_PC_OVERLAY = 0x40
    private const val HEADER_SIZE = 4

    const val KEY_NONE = 0
    const val KEY_BACKSPACE = 1
    const val KEY_TAB = 2
    const val KEY_ENTER = 3

    // Extended keys: only sent when the Welcome says the PC understands them. Same numbers as the PC.
    const val KEY_ESCAPE = 4
    const val KEY_HOME = 5
    const val KEY_END = 6
    const val KEY_INSERT = 7
    const val KEY_DELETE = 8
    const val KEY_PAGE_UP = 9
    const val KEY_PAGE_DOWN = 10
    const val KEY_PRINT_SCREEN = 11
    const val KEY_SCROLL_LOCK = 12
    const val KEY_PAUSE = 13
    const val KEY_MENU = 14
    const val KEY_LEFT = 15
    const val KEY_UP = 16
    const val KEY_RIGHT = 17
    const val KEY_DOWN = 18
    const val KEY_SPACE = 19
    const val KEY_F1 = 20 // F1 to F12 are 20 to 31
    const val KEY_F12 = 31

    /** Keyboard message byte 13: modifiers the PC holds for this one key or character, then releases. */
    const val MOD_CTRL = 0x01
    const val MOD_ALT = 0x02
    const val MOD_SHIFT = 0x04
    const val MOD_WIN = 0x08
    const val MOD_ALL = MOD_CTRL or MOD_ALT or MOD_SHIFT or MOD_WIN

    const val STATUS_OK = 0
    const val STATUS_BAD_PIN = 1
    const val STATUS_BUSY = 2
    const val STATUS_LOCKED = 3

    fun hasHeader(d: ByteArray, length: Int, type: Byte): Boolean =
        length >= 4 && d[0] == 'O'.code.toByte() && d[1] == 'D'.code.toByte() && d[2] == type && d[3] == 1.toByte()

    private fun ByteBuffer.putHeader(type: Byte) {
        put('O'.code.toByte())
        put('D'.code.toByte())
        put(type)
        put(1)
    }

    private fun buffer(size: Int) = ByteBuffer.allocate(size).order(ByteOrder.LITTLE_ENDIAN)

    /** What the phone asks the host to stream. */
    data class StreamRequest(
        val maxHeight: Int,
        val fps: Int,
        val bitrateMbps: Int,
        val codec: Int,
        val sound: Boolean,
        val profile: Int = PROFILE_BALANCED,
        /**
         * The PC's menus use B to confirm and A to go back. Games always get the real buttons.
         * null leaves the PC's own choice alone (only sent after it was changed on this phone).
         */
        val confirmWithB: Boolean? = null,
        /** Ask for video and audio on the control socket ([FEATURE_SINGLE_SOCKET]). */
        val singleSocket: Boolean = false,
        /** A resolution of the player's own (both above 0): the PC fits its picture inside it, keeping its shape. */
        val customWidth: Int = 0,
        val customHeight: Int = 0,
    ) {
        val hasCustomResolution: Boolean get() = customWidth > 0 && customHeight > 0
    }

    const val VIDEO_H264 = 0
    const val VIDEO_HEVC = 1
    const val VIDEO_AV1 = 2
    /** HEVC and AV1 in 10 bits per colour: less banding. The PC's Welcome still says HEVC or AV1. */
    const val VIDEO_HEVC_10 = 3
    const val VIDEO_AV1_10 = 4

    /** The codec the decoder needs for a VIDEO_* choice (10-bit is still HEVC or AV1). */
    fun baseCodec(codec: Int) = when (codec) { VIDEO_HEVC_10 -> VIDEO_HEVC; VIDEO_AV1_10 -> VIDEO_AV1; else -> codec }

    /** Extra bytes after the Hello, inside the encryption: customWidth u16 | customHeight u16 | reserved u32. */
    const val HELLO_EXTRA_SIZE = 8

    /** Streaming modes, as the PC numbers them. */
    const val PROFILE_BALANCED = 0
    const val PROFILE_ULTRA_LOW = 1
    const val PROFILE_HIGH_QUALITY = 2

    private const val CODEC_H264: Byte = 1
    private const val CODEC_HEVC: Byte = 2
    private const val CODEC_AV1: Byte = 3
    private const val CODEC_HEVC_10: Byte = 4
    private const val CODEC_AV1_10: Byte = 5

    /** [audioPort] 0 tells the host not to send sound. */
    fun buildHello(pin: Int, videoPort: Int, audioPort: Int, request: StreamRequest): ByteArray =
        buffer(HELLO_SIZE).apply {
            putHeader(TYPE_HELLO)
            putInt(pin)
            putShort(videoPort.toShort())
            putShort(audioPort.toShort())
            putShort(request.maxHeight.toShort())
            put(request.fps.toByte())
            put(request.bitrateMbps.toByte())
            put(when (request.codec) {
                VIDEO_HEVC -> CODEC_HEVC; VIDEO_AV1 -> CODEC_AV1; VIDEO_HEVC_10 -> CODEC_HEVC_10; VIDEO_AV1_10 -> CODEC_AV1_10; else -> CODEC_H264
            })
            put(request.profile.toByte())
            put((request.bitrateMbps shr 8).toByte()) // high byte: bitrates above 255 Mbps
            // Features this app understands, and which button confirms, so the PC's menus match this phone.
            put((FEATURE_PLAYBACK_HINT.toInt() or FEATURE_EXTENDED_KEYS.toInt() or
                (if (request.confirmWithB != null) FEATURE_CONFIRM_CHOICE.toInt() else 0) or
                (if (request.confirmWithB == true) FEATURE_CONFIRM_WITH_B.toInt() else 0) or
                (if (request.singleSocket) FEATURE_SINGLE_SOCKET else 0)).toByte())
        }.array()

    fun buildKeyRequest(): ByteArray = buffer(KEY_REQUEST_SIZE).apply { putHeader(TYPE_KEY_REQUEST) }.array()

    fun parseKeyReply(d: ByteArray, length: Int): ByteArray? =
        if (length == KEY_REPLY_SIZE && hasHeader(d, length, TYPE_KEY_REPLY)) d.copyOfRange(HEADER_SIZE, KEY_REPLY_SIZE) else null

    /** Encrypts [hello], and with it the PIN, to the key shared with the PC. */
    /**
     * [passwordKey], when given, follows the hello inside the encryption: the PC's access password
     * (see [AccessKey]) instead of the PIN. Then the hello's PIN field holds [PASSWORD_PIN].
     */
    /** The custom resolution after the Hello: only for a request that has one, so older PCs never see it. */
    fun buildHelloExtra(request: StreamRequest): ByteArray? = if (!request.hasCustomResolution) null else
        buffer(HELLO_EXTRA_SIZE).apply {
            putShort(request.customWidth.coerceIn(0, 65535).toShort())
            putShort(request.customHeight.coerceIn(0, 65535).toShort())
        }.array()

    fun buildSecureHello(clientPublic: ByteArray, helloKey: ByteArray, hello: ByteArray, passwordKey: ByteArray? = null, extra: ByteArray? = null): ByteArray {
        val prefix = buffer(HEADER_SIZE + clientPublic.size).apply {
            putHeader(TYPE_SECURE_HELLO)
            put(clientPublic)
        }.array()
        val cipher = Cipher.getInstance(StreamCipher.TRANSFORMATION)
        cipher.init(Cipher.ENCRYPT_MODE, SecretKeySpec(helloKey, "AES"), GCMParameterSpec(StreamCipher.TAG_BITS, ByteArray(StreamCipher.NONCE_SIZE)))
        cipher.updateAAD(prefix)
        // Hello | extra (custom resolution) | password key: the PC tells them apart by length.
        return prefix + cipher.doFinal(hello + (extra ?: ByteArray(0)) + (passwordKey ?: ByteArray(0)))
    }

    /** "Which OmniDeck PC has this ID?" ([id] 0: every OmniDeck PC that hears it). Padded to the reply's size. */
    fun buildLookup(id: Int): ByteArray = buffer(LOOKUP_SIZE).apply {
        putHeader(TYPE_LOOKUP)
        putInt(id)
    }.array()

    /** A PC answering a lookup: its ID, its name, and whether it has an access password. */
    data class PcInfo(val id: Int, val name: String, val hasPassword: Boolean)

    fun parseLookupReply(d: ByteArray, length: Int): PcInfo? {
        if (length != LOOKUP_SIZE || !hasHeader(d, length, TYPE_LOOKUP_REPLY)) return null
        val b = ByteBuffer.wrap(d).order(ByteOrder.LITTLE_ENDIAN)
        val nameLength = (d[9].toInt() and 0xFF).coerceAtMost(MAX_LOOKUP_NAME)
        return PcInfo(
            id = b.getInt(4),
            name = String(d, 10, nameLength, Charsets.UTF_8),
            hasPassword = (d[8].toInt() and LOOKUP_HAS_PASSWORD) != 0,
        )
    }

    fun buildBye(token: Int): ByteArray =
        buffer(BYE_SIZE).apply {
            putHeader(TYPE_BYE)
            putInt(token)
        }.array()

    /**
     * [text] is typed first, then [key] is pressed. With [modifiers] (MOD_*), the PC holds them for
     * [key], or for a single character of [text] (Ctrl+C), and releases them in the same moment.
     */
    fun buildKeyboard(token: Int, id: Int, text: String, key: Int, modifiers: Int = 0): ByteArray {
        require(text.length <= MAX_KEYBOARD_CHARS)
        return buffer(KEYBOARD_HEADER_SIZE + text.length * 2).apply {
            putHeader(TYPE_KEYBOARD)
            putInt(token)
            putInt(id)
            put(key.toByte())
            put((modifiers and MOD_ALL).toByte())
            for (c in text) putShort(c.code.toShort())
        }.array()
    }

    data class KeyboardAck(val id: Int, val accepted: Boolean)

    fun parseKeyboardAck(d: ByteArray, length: Int): KeyboardAck? {
        if (length != KEYBOARD_ACK_SIZE || !hasHeader(d, length, TYPE_KEYBOARD_ACK)) return null
        val b = ByteBuffer.wrap(d).order(ByteOrder.LITTLE_ENDIAN)
        return KeyboardAck(b.getInt(4), b.get(8).toInt() == 1)
    }

    fun buildPing(token: Int, id: Int): ByteArray =
        buffer(PING_SIZE).apply {
            putHeader(TYPE_PING)
            putInt(token)
            putInt(id)
        }.array()

    /** The echoed ping id, or null if this isn't a pong. */
    fun parsePong(d: ByteArray, length: Int): Int? =
        if (length == PONG_SIZE && hasHeader(d, length, TYPE_PONG)) ByteBuffer.wrap(d).order(ByteOrder.LITTLE_ENDIAN).getInt(4) else null

    /** [theme] is an index into the colours both apps share (OmniDeckAccent.choices). */
    /** [pcOverlay]: the overlay on the PC's own screen; null leaves it as it's set there. */
    fun buildPrefs(token: Int, theme: Int, themeChanged: Boolean, overlay: Boolean? = null, smoothPlayback: Boolean? = null,
                   pcOverlay: Boolean? = null): ByteArray =
        buffer(PREFS_SIZE).apply {
            putHeader(TYPE_PREFS)
            putInt(token)
            put(theme.toByte())
            var flags = if (themeChanged) PREFS_THEME_CHANGED else 0
            if (overlay != null && smoothPlayback != null) {
                flags = flags or PREFS_HAS_OPTIONS or (if (overlay) PREFS_OVERLAY_ON else 0) or (if (smoothPlayback) PREFS_SMOOTH_PLAYBACK else 0) or
                    PREFS_SEPARATE_OVERLAYS or (if (pcOverlay != null) PREFS_SET_PC_OVERLAY else 0) or (if (pcOverlay == true) PREFS_PC_OVERLAY_ON else 0)
            }
            put(flags.toByte())
        }.array()

    fun buildInputMode(token: Int, together: Boolean): ByteArray =
        buffer(INPUT_MODE_SIZE).apply {
            putHeader(TYPE_INPUT_MODE)
            putInt(token)
            put((if (together) INPUT_MODE_TOGETHER else INPUT_MODE_ONE_AT_A_TIME).toByte())
        }.array()

    /** The mode the PC now uses (true: together), or null if this isn't an input mode reply. */
    fun parseInputModeAck(d: ByteArray, length: Int): Boolean? =
        if (length == INPUT_MODE_ACK_SIZE && hasHeader(d, length, TYPE_INPUT_MODE_ACK)) d[4].toInt() == INPUT_MODE_TOGETHER else null

    /** The theme the PC says both should use, or null if this isn't a prefs reply. */
    fun parsePrefsReply(d: ByteArray, length: Int): Int? =
        if (length == PREFS_REPLY_SIZE && hasHeader(d, length, TYPE_PREFS_REPLY)) d[4].toInt() and 0xFF else null

    /** Writes a full input datagram into [out], which must be [INPUT_SIZE] bytes. */
    fun writeInput(out: ByteArray, token: Int, seq: Int, s: ControllerState) {
        ByteBuffer.wrap(out).order(ByteOrder.LITTLE_ENDIAN).apply {
            putHeader(TYPE_INPUT)
            putInt(token)
            putInt(seq)
            putShort(s.buttons.toShort())
            put(s.leftTrigger.toByte())
            put(s.rightTrigger.toByte())
            putShort(s.thumbLX)
            putShort(s.thumbLY)
            putShort(s.thumbRX)
            putShort(s.thumbRY)
            putShort(s.mouseDeltaX)
            putShort(s.mouseDeltaY)
            put(s.mouseButtons.toByte())
        }
    }

    data class Welcome(
        val status: Int,
        /** VIDEO_H264, VIDEO_HEVC or VIDEO_AV1: what the PC actually streams. */
        val codec: Int,
        val fps: Int,
        val token: Int,
        val width: Int,
        val height: Int,
        val sampleRate: Int,
        val mouseEnabled: Boolean,
        /** PLAYBACK_HINT_*: the PC's profile asks for smooth or lowest-latency playback. */
        val playbackHint: Int = PLAYBACK_HINT_NONE,
        /** The PC understands extended keys and modifiers (Esc, F1 to F12, Ctrl+C...). */
        val extendedKeys: Boolean = false,
        /** The PC's confirm button after this connect: true B, false A, null an older PC that doesn't say. */
        val confirmWithB: Boolean? = null,
        /** The PC sends video and audio on the control socket ([WELCOME_SINGLE_SOCKET]). */
        val singleSocket: Boolean = false,
    )

    fun parseWelcome(d: ByteArray, length: Int): Welcome? {
        if (length != WELCOME_SIZE || !hasHeader(d, length, TYPE_WELCOME)) return null
        val b = ByteBuffer.wrap(d).order(ByteOrder.LITTLE_ENDIAN)
        return Welcome(
            status = b.get(4).toInt() and 0xFF,
            codec = b.get(5).toInt() and 0xFF,
            fps = b.get(6).toInt() and 0xFF,
            token = b.getInt(8),
            width = b.getShort(12).toInt() and 0xFFFF,
            height = b.getShort(14).toInt() and 0xFFFF,
            sampleRate = b.getInt(16),
            mouseEnabled = (b.get(7).toInt() and 0x01) != 0,
            playbackHint = (b.get(7).toInt() shr 1) and 0x03,
            extendedKeys = (b.get(7).toInt() and WELCOME_EXTENDED_KEYS) != 0,
            confirmWithB = if ((b.get(7).toInt() and WELCOME_CONFIRM_CHOICE) == 0) null
                else (b.get(7).toInt() and WELCOME_CONFIRM_WITH_B) != 0,
            singleSocket = (b.get(7).toInt() and WELCOME_SINGLE_SOCKET) != 0,
        )
    }
}
