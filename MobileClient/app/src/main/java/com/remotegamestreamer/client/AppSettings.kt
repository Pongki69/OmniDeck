package com.remotegamestreamer.client

import android.content.Context
import com.remotegamestreamer.client.input.HudLayout
import com.remotegamestreamer.client.net.Protocol
import com.remotegamestreamer.client.net.SecretBox
import java.util.Base64

/** Everything the Settings screen and layout editor save. */
class AppSettings(context: Context) {
    private val prefs = context.getSharedPreferences("settings", Context.MODE_PRIVATE)

    init {
        // There used to be one camera setting for both directions. Up/down starts from it.
        if (!prefs.contains("cameraSensitivityY")) prefs.edit().putInt("cameraSensitivityY", cameraSensitivityPercent).apply()
    }

    var maxHeight: Int
        get() = prefs.getInt("maxHeight", 1080)
        set(v) = prefs.edit().putInt("maxHeight", v).apply()

    /** Any rate from [MIN_FPS] to [MAX_FPS]: the PC streams at most as fast as its monitor refreshes. */
    var fps: Int
        get() = prefs.getInt("fps", 60).coerceIn(MIN_FPS, MAX_FPS)
        set(v) = prefs.edit().putInt("fps", v.coerceIn(MIN_FPS, MAX_FPS)).apply()

    var bitrateMbps: Int
        get() = prefs.getInt("bitrate", 30).coerceIn(MIN_BITRATE, MAX_BITRATE)
        set(v) = prefs.edit().putInt("bitrate", v.coerceIn(MIN_BITRATE, MAX_BITRATE)).apply()

    /** A resolution of your own instead of [maxHeight] (both above 0). The PC keeps its picture's shape inside it. */
    var customWidth: Int
        get() = prefs.getInt("customWidth", 0)
        set(v) = prefs.edit().putInt("customWidth", v).apply()

    var customHeight: Int
        get() = prefs.getInt("customHeight", 0)
        set(v) = prefs.edit().putInt("customHeight", v).apply()

    val useCustomResolution: Boolean get() = customWidth > 0 && customHeight > 0

    /** Protocol.VIDEO_*: H.264, HEVC, AV1, or HEVC / AV1 in 10 bits. Older versions stored only an HEVC switch. */
    var videoCodec: Int
        get() = prefs.getInt("videoCodec", if (prefs.getBoolean("hevc", false)) Protocol.VIDEO_HEVC else Protocol.VIDEO_H264)
        set(v) = prefs.edit().putInt("videoCodec", v).apply()

    /** Protocol.PROFILE_*: how the PC trades latency against quality. */
    var streamingMode: Int
        get() = prefs.getInt("streamingMode", Protocol.PROFILE_BALANCED)
        set(v) = prefs.edit().putInt("streamingMode", v).apply()

    /** True spaces frames evenly for up to one frame of extra delay; false shows each one at once. */
    var smoothPlayback: Boolean
        get() = prefs.getBoolean("smoothPlayback", true)
        set(v) = prefs.edit().putBoolean("smoothPlayback", v).apply()

    /** Steadier playback while the phone records its screen: smooth playback and at most 60 FPS. */
    var recordingMode: Boolean
        get() = prefs.getBoolean("recordingMode", false)
        set(v) = prefs.edit().putBoolean("recordingMode", v).apply()

    /** This phone's own performance overlay, over the stream. */
    var performanceOverlay: Boolean
        get() = prefs.getBoolean("performanceOverlay", false)
        set(v) = prefs.edit().putBoolean("performanceOverlay", v).apply()

    /**
     * The overlay on the PC's own screen, set from here: [PC_OVERLAY_LEAVE] keeps whatever the PC has,
     * [PC_OVERLAY_ON] or [PC_OVERLAY_OFF] sets it when the stream starts (and when it's changed mid-stream).
     */
    var pcOverlay: Int
        get() = prefs.getInt("pcOverlay", PC_OVERLAY_LEAVE)
        set(v) = prefs.edit().putInt("pcOverlay", v).apply()

    /** True keeps more audio buffered to avoid crackling on weak Wi-Fi, at a little more delay. */
    var stabilizedAudio: Boolean
        get() = prefs.getBoolean("stabilizedAudio", false)
        set(v) = prefs.edit().putBoolean("stabilizedAudio", v).apply()

    var streamVolumePercent: Int
        get() = prefs.getInt("streamVolume", 100)
        set(v) = prefs.edit().putInt("streamVolume", v.coerceIn(0, 150)).apply()

    /**
     * Accent colour name, one of [OmniDeckAccent.choices]: the same choices as the PC app.
     * Set from this phone's settings: also marks it to be sent to the PC on the next connect.
     */
    var themeColor: String
        get() = prefs.getString("themeColor", "Mint") ?: "Mint"
        set(v) = prefs.edit().putString("themeColor", v).putBoolean("themeColorPending", true).apply()

    /** Changed on this phone since the PC last confirmed it. Otherwise the PC's colour is copied here. */
    val themeColorPending: Boolean get() = prefs.getBoolean("themeColorPending", false)

    /** The PC told us the colour both use (after taking ours, if one was pending). */
    fun syncThemeColor(fromPc: String) =
        prefs.edit().putString("themeColor", fromPc).putBoolean("themeColorPending", false).apply()

    /** Ticks and clicks in the app's menus (the controller wheel, selections). */
    var menuSounds: Boolean
        get() = prefs.getBoolean("menuSounds", true)
        set(v) = prefs.edit().putBoolean("menuSounds", v).apply()

    /** The intro's soundtrack when the app opens, at media volume. Separate from [menuSounds]. */
    var startupSound: Boolean
        get() = prefs.getBoolean("startupSound", true)
        set(v) = prefs.edit().putBoolean("startupSound", v).apply()

    /** B confirms and A goes back in the PC's menus (Nintendo style). Sent to the PC so both match. */
    /**
     * Video and sound on the same connection as the controls (needed through routers and over the internet).
     * Off goes back to separate connections, as before; PCs too old for it do that by themselves.
     */
    var singleSocket: Boolean
        get() = prefs.getBoolean("singleSocket", true)
        set(v) = prefs.edit().putBoolean("singleSocket", v).apply()

    /** Set from this phone's settings: also marks it to be sent to the PC on the next connect. */
    var confirmWithB: Boolean
        get() = prefs.getBoolean("confirmWithB", false)
        set(v) = prefs.edit().putBoolean("confirmWithB", v).putBoolean("confirmWithBPending", true).apply()

    /** Changed on this phone since the PC last confirmed it. Otherwise the PC's choice is kept and copied here. */
    val confirmWithBPending: Boolean get() = prefs.getBoolean("confirmWithBPending", false)

    /** The PC told us its choice (after taking ours, if one was pending). */
    fun syncConfirmWithB(fromPc: Boolean) =
        prefs.edit().putBoolean("confirmWithB", fromPc).putBoolean("confirmWithBPending", false).apply()

    /** The logo intro when the app opens. */
    var introAnimation: Boolean
        get() = prefs.getBoolean("introAnimation", true)
        set(v) = prefs.edit().putBoolean("introAnimation", v).apply()

    var sound: Boolean
        get() = prefs.getBoolean("sound", true)
        set(v) = prefs.edit().putBoolean("sound", v).apply()

    var displayScalePercent: Int
        get() = prefs.getInt("displayScale", 100)
        set(v) = prefs.edit().putInt("displayScale", v.coerceIn(50, 100)).apply()

    var stretchToFill: Boolean
        get() = prefs.getBoolean("stretchToFill", false)
        set(v) = prefs.edit().putBoolean("stretchToFill", v).apply()

    var stickLocked: Boolean
        get() = prefs.getBoolean("stickLocked", true)
        set(v) = prefs.edit().putBoolean("stickLocked", v).apply()

    /** True uses touch dragging for the camera; false reserves it for a physical right stick. */
    /** The Mouse button's touch style: false = Mouse (double-tap right-clicks, hold drags), true = Trackpad (laptop gestures). */
    /**
     * Controller and mouse together: the PC keeps the virtual Xbox controller connected while the phone's mouse
     * and keyboard are used, for games that don't switch by themselves. Null until set here: the PC's
     * "One input at a time" switch decides.
     */
    var controllerWithMouse: Boolean?
        get() = if (prefs.contains("controllerWithMouse")) prefs.getBoolean("controllerWithMouse", false) else null
        set(v) = prefs.edit().apply { if (v == null) remove("controllerWithMouse") else putBoolean("controllerWithMouse", v) }.apply()

    /** The Stats chart's main colour as "#RRGGBB", for the most-played game. Null: the usual blue. */
    var chartColor: String?
        get() = prefs.getString("chartColor", null)?.takeIf { parseHexColor(it) != null }
        set(v) = prefs.edit().apply { if (v == null) remove("chartColor") else putString("chartColor", v) }.apply()

    /** Stats colours chosen per game: game key to "#RRGGBB". Games without one use the chart's defaults. */
    var gameColors: Map<String, String>
        get() = runCatching {
            val json = org.json.JSONObject(prefs.getString("gameColors", null) ?: "{}")
            json.keys().asSequence().associateWith { json.getString(it) }
        }.getOrDefault(emptyMap())
        set(v) = prefs.edit().putString("gameColors", org.json.JSONObject(v).toString()).apply()

    var trackpadStyle: Boolean
        get() = prefs.getBoolean("trackpadStyle", false)
        set(v) = prefs.edit().putBoolean("trackpadStyle", v).apply()

    var touchDragCamera: Boolean
        get() = prefs.getBoolean("touchDragCamera", true)
        set(v) = prefs.edit().putBoolean("touchDragCamera", v).apply()

    /** The PC key toolbar stays on screen while the phone keyboard is closed. */
    var keyBarPinned: Boolean
        get() = prefs.getBoolean("keyBarPinned", false)
        set(v) = prefs.edit().putBoolean("keyBarPinned", v).apply()

    /** True: Ctrl, Alt, Shift and Win let go after the next key. False: they stay on until tapped again. */
    var releaseModifiersAfterKey: Boolean
        get() = prefs.getBoolean("releaseModifiersAfterKey", true)
        set(v) = prefs.edit().putBoolean("releaseModifiersAfterKey", v).apply()

    var keyBarHaptics: Boolean
        get() = prefs.getBoolean("keyBarHaptics", true)
        set(v) = prefs.edit().putBoolean("keyBarHaptics", v).apply()

    var cameraSensitivityPercent: Int
        get() = prefs.getInt("cameraSensitivity", 100)
        set(v) = prefs.edit().putInt("cameraSensitivity", v).apply()

    var cameraSensitivityYPercent: Int
        get() = prefs.getInt("cameraSensitivityY", 100)
        set(v) = prefs.edit().putInt("cameraSensitivityY", v).apply()

    var layout: HudLayout
        get() = HudLayout.parse(prefs.getString("layout", null))
        set(v) = prefs.edit().putString("layout", v.serialize()).apply()

    fun savedHudPresetNames(): List<String> = prefs.all.keys
        .filter { it.startsWith(HUD_PRESET_PREFIX) }
        .mapNotNull { key -> runCatching { String(Base64.getUrlDecoder().decode(key.removePrefix(HUD_PRESET_PREFIX)), Charsets.UTF_8) }.getOrNull() }
        .sortedBy(String::lowercase)

    fun saveHudPreset(name: String, layout: HudLayout) {
        val cleanName = name.trim().take(32)
        if (cleanName.isEmpty()) return
        val encodedName = Base64.getUrlEncoder().withoutPadding().encodeToString(cleanName.toByteArray(Charsets.UTF_8))
        prefs.edit().putString(HUD_PRESET_PREFIX + encodedName, layout.serialize()).apply()
    }

    fun deleteHudPreset(name: String) {
        val encodedName = Base64.getUrlEncoder().withoutPadding().encodeToString(name.toByteArray(Charsets.UTF_8))
        prefs.edit().remove(HUD_PRESET_PREFIX + encodedName).apply()
    }

    fun loadHudPreset(name: String): HudLayout? {
        val encodedName = Base64.getUrlEncoder().withoutPadding().encodeToString(name.toByteArray(Charsets.UTF_8))
        return prefs.getString(HUD_PRESET_PREFIX + encodedName, null)?.let(HudLayout::parse)
    }

    /**
     * What to ask the PC for: these settings, with [profile]'s values (a PC's own, from ⋮ › Stream profile) on top.
     * Screen recorders capture at 60 FPS, so streaming faster while recording only adds load.
     */
    fun streamRequest(profile: PcProfile? = null): Protocol.StreamRequest {
        val wantedFps = profile?.fps ?: fps
        val customW = if (profile?.customWidth != null && profile.customHeight != null) profile.customWidth else if (profile?.maxHeight != null) 0 else customWidth
        val customH = if (profile?.customWidth != null && profile.customHeight != null) profile.customHeight else if (profile?.maxHeight != null) 0 else customHeight
        return Protocol.StreamRequest(
            profile?.maxHeight ?: maxHeight, if (recordingMode) minOf(wantedFps, 60) else wantedFps, profile?.bitrateMbps ?: bitrateMbps,
            profile?.videoCodec ?: videoCodec, sound, profile?.streamingMode ?: streamingMode,
            if (confirmWithBPending) confirmWithB else null, singleSocket, customW, customH,
        )
    }

    /** This phone's overlay, or the PC profile's choice. */
    fun phoneOverlayFor(profile: PcProfile?) = profile?.phoneOverlay ?: performanceOverlay

    /** The PC's overlay to send: the profile's choice, then this phone's setting; null leaves the PC's own. */
    fun pcOverlayFor(profile: PcProfile?): Boolean? = profile?.pcOverlay ?: when (pcOverlay) {
        PC_OVERLAY_ON -> true
        PC_OVERLAY_OFF -> false
        else -> null
    }

    /**
     * Picking a streaming mode also sets the matching bitrate and playback, which can still be
     * changed afterwards.
     */
    fun applyStreamingMode(mode: Int) {
        streamingMode = mode
        when (mode) {
            Protocol.PROFILE_ULTRA_LOW -> { bitrateMbps = 20; smoothPlayback = false }
            Protocol.PROFILE_HIGH_QUALITY -> { bitrateMbps = 50; smoothPlayback = true }
            else -> { bitrateMbps = 30; smoothPlayback = true }
        }
    }

    /** Stream, audio and camera settings back to their defaults. Layouts and saved PCs are kept. */
    fun resetToRecommended() {
        maxHeight = 1080
        customWidth = 0
        customHeight = 0
        pcOverlay = PC_OVERLAY_LEAVE
        fps = 60
        applyStreamingMode(Protocol.PROFILE_BALANCED)
        videoCodec = Protocol.VIDEO_H264
        performanceOverlay = false
        sound = true
        stabilizedAudio = false
        streamVolumePercent = 100
        displayScalePercent = 100
        stretchToFill = false
        cameraSensitivityPercent = 100
        cameraSensitivityYPercent = 100
    }

    /** Addresses of PCs this phone has paired with. */
    fun savedHosts(): List<String> = prefs.all.keys.filter { it.startsWith(HOST_KEY_PREFIX) }.map { it.removePrefix(HOST_KEY_PREFIX) }.sorted()

    fun forgetHost(address: String) = prefs.edit().remove(HOST_KEY_PREFIX + address).apply()

    fun hostKey(address: String): String? = prefs.getString(HOST_KEY_PREFIX + address, null)

    fun rememberHostKey(address: String, key: String) = prefs.edit().putString(HOST_KEY_PREFIX + address, key).apply()

    // ---------------- Saved PCs (the connect screen's cards) ----------------

    /** PCs this phone connected to, most recent first. Favourites are shown in their own row. */
    fun savedPcs(): List<SavedPc> {
        val pcs = runCatching {
            val array = org.json.JSONArray(prefs.getString("savedPcs", "[]"))
            (0 until array.length()).map { SavedPc.fromJson(array.getJSONObject(it)) }
        }.getOrDefault(emptyList()).sortedByDescending { it.lastUsed }
        // Password keys saved plain by an older version move into the Keystore. One that can't be moved is kept as it was.
        if (pcs.none { SecretBox.needsUpgrade(it.passwordKey) }) return pcs
        val upgraded = pcs.map { pc -> pc.passwordKey?.let(SecretBox::upgrade)?.let { pc.copy(passwordKey = it) } ?: pc }
        if (upgraded != pcs) writePcs(upgraded)
        return upgraded
    }

    private fun writePcs(pcs: List<SavedPc>) {
        val array = org.json.JSONArray()
        pcs.forEach { array.put(it.toJson()) }
        prefs.edit().putString("savedPcs", array.toString()).apply()
    }

    /** After a connection: adds the PC or refreshes it (new address or name), keeping its star. */
    fun rememberPc(id: Int, name: String, address: String, passwordKey: ByteArray?, keepOldKey: Boolean) {
        val all = savedPcs()
        val old = all.firstOrNull { it.matches(id, address) }
        val pc = SavedPc(
            id = if (id != 0) id else old?.id ?: 0,
            name = if (old?.renamed == true) old.name else name.ifBlank { old?.name ?: address },
            renamed = old?.renamed ?: false,
            profile = old?.profile,
            address = address,
            lastUsed = System.currentTimeMillis(),
            favorite = old?.favorite ?: false,
            // Saved only protected: if the Keystore can't be used, the password is asked for again next time.
            passwordKey = passwordKey?.let(SecretBox::seal)
                ?: if (keepOldKey || passwordKey != null) old?.passwordKey else null, // a failed seal keeps what was there
        )
        writePcs(listOf(pc) + all.filter { it !== old }.take(MAX_SAVED_PCS - 1))
    }

    fun updatePc(pc: SavedPc, change: (SavedPc) -> SavedPc) = writePcs(savedPcs().map { if (it.key == pc.key) change(it) else it })

    fun removePc(pc: SavedPc) = writePcs(savedPcs().filter { it.key != pc.key })

    fun forgetHostKeys() {
        val editor = prefs.edit()
        prefs.all.keys.filter { it.startsWith(HOST_KEY_PREFIX) }.forEach(editor::remove)
        editor.apply()
    }

    companion object {
        /**
         * A typed hex colour ("#33AAFF", "33aaff" or the short "#3AF") as opaque ARGB, or null when it isn't one.
         */
        fun parseHexColor(text: String?): Long? {
            var hex = text?.trim()?.removePrefix("#") ?: return null
            if (hex.length == 3) hex = hex.map { "$it$it" }.joinToString("")
            if (hex.length != 6 || hex.any { Character.digit(it, 16) < 0 }) return null
            return 0xFF000000L or hex.toLong(16)
        }

        /** "#33AAFF". */
        fun formatHexColor(argb: Long): String = "#%06X".format(argb and 0xFFFFFF)

        private const val HOST_KEY_PREFIX = "hostKey_"
        const val MAX_SAVED_PCS = 24
        private const val HUD_PRESET_PREFIX = "hudPreset_"
        const val MIN_CAMERA_SENSITIVITY = 25
        const val MAX_CAMERA_SENSITIVITY = 400
        val RESOLUTIONS = listOf(720, 900, 1080, 1440, 2160)
        val FRAME_RATES = listOf(30, 60, 90, 120, 144, 165, 240)
        /** Frame rates are free to choose; the PC sends at most its monitor's refresh rate (240 Hz phones are coming). */
        const val MIN_FPS = 1
        const val MAX_FPS = 240
        const val MIN_BITRATE = 5
        const val MAX_BITRATE = 1000
        const val PC_OVERLAY_LEAVE = -1
        const val PC_OVERLAY_OFF = 0
        const val PC_OVERLAY_ON = 1
    }
}
