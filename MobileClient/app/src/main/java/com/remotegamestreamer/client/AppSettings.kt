package com.remotegamestreamer.client

import android.content.Context
import com.remotegamestreamer.client.input.HudLayout
import com.remotegamestreamer.client.net.Protocol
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

    var fps: Int
        get() = prefs.getInt("fps", 60)
        set(v) = prefs.edit().putInt("fps", v).apply()

    var bitrateMbps: Int
        get() = prefs.getInt("bitrate", 30)
        set(v) = prefs.edit().putInt("bitrate", v).apply()

    /** Protocol.VIDEO_H264, VIDEO_HEVC or VIDEO_AV1. Older versions stored only an HEVC switch. */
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

    var performanceOverlay: Boolean
        get() = prefs.getBoolean("performanceOverlay", false)
        set(v) = prefs.edit().putBoolean("performanceOverlay", v).apply()

    /** True keeps more audio buffered to avoid crackling on weak Wi-Fi, at a little more delay. */
    var stabilizedAudio: Boolean
        get() = prefs.getBoolean("stabilizedAudio", false)
        set(v) = prefs.edit().putBoolean("stabilizedAudio", v).apply()

    var streamVolumePercent: Int
        get() = prefs.getInt("streamVolume", 100)
        set(v) = prefs.edit().putInt("streamVolume", v.coerceIn(0, 150)).apply()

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

    fun loadHudPreset(name: String): HudLayout? {
        val encodedName = Base64.getUrlEncoder().withoutPadding().encodeToString(name.toByteArray(Charsets.UTF_8))
        return prefs.getString(HUD_PRESET_PREFIX + encodedName, null)?.let(HudLayout::parse)
    }

    // Screen recorders capture at 60 FPS; streaming faster while recording only adds load.
    fun streamRequest() = Protocol.StreamRequest(maxHeight, if (recordingMode) minOf(fps, 60) else fps, bitrateMbps, videoCodec, sound, streamingMode)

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

    fun forgetHostKeys() {
        val editor = prefs.edit()
        prefs.all.keys.filter { it.startsWith(HOST_KEY_PREFIX) }.forEach(editor::remove)
        editor.apply()
    }

    companion object {
        private const val HOST_KEY_PREFIX = "hostKey_"
        private const val HUD_PRESET_PREFIX = "hudPreset_"
        const val MIN_CAMERA_SENSITIVITY = 25
        const val MAX_CAMERA_SENSITIVITY = 400
        val RESOLUTIONS = listOf(720, 900, 1080, 1440, 2160)
        val FRAME_RATES = listOf(30, 60, 90, 120, 144)
        const val MIN_BITRATE = 5
        const val MAX_BITRATE = 300
    }
}
