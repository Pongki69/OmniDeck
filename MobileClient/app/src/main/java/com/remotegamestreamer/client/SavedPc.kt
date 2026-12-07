package com.remotegamestreamer.client

import com.remotegamestreamer.client.net.AccessKey
import org.json.JSONObject
import com.remotegamestreamer.client.net.SecretBox

/**
 * A PC on the connect screen. [id] is its permanent OmniDeck ID (0 for a PC too old to have one);
 * [passwordKey] is the saved access-password key, protected by the Android Keystore ([SecretBox]),
 * so the card connects with one tap.
 */
data class SavedPc(
    val id: Int,
    val name: String,
    val address: String,
    val lastUsed: Long,
    val favorite: Boolean = false,
    val passwordKey: String? = null,
    /** The name was typed on this phone: what the PC calls itself no longer replaces it. */
    val renamed: Boolean = false,
    /** Stream settings used only for this PC, over the phone's own (⋮ › Profile). Null uses the phone's settings. */
    val profile: PcProfile? = null,
) {
    val key: String get() = if (id != 0) "id:$id" else "ip:$address"

    /** The PC's security key is remembered under this (its ID survives a new address from the router). */
    val hostKeyName: String get() = if (id != 0) "id:$id" else address

    val label: String get() = if (id != 0) AccessKey.format(id) else address

    val hasPassword: Boolean get() = passwordKey != null

    /** Null if there is none, or the Keystore can no longer open it (then the PC asks for the password again). */
    fun passwordKeyBytes(): ByteArray? = SecretBox.open(passwordKey)

    fun matches(otherId: Int, otherAddress: String) = if (id != 0 && otherId != 0) id == otherId else address == otherAddress

    fun toJson(): JSONObject = JSONObject().apply {
        put("id", id)
        put("name", name)
        put("address", address)
        put("lastUsed", lastUsed)
        put("favorite", favorite)
        if (passwordKey != null) put("passwordKey", passwordKey)
        if (renamed) put("renamed", true)
        profile?.let { put("profile", it.toJson()) }
    }

    companion object {
        fun fromJson(o: JSONObject) = SavedPc(
            id = o.optInt("id"),
            name = o.optString("name"),
            address = o.optString("address"),
            lastUsed = o.optLong("lastUsed"),
            favorite = o.optBoolean("favorite"),
            passwordKey = if (o.has("passwordKey")) o.getString("passwordKey") else null,
            renamed = o.optBoolean("renamed"),
            profile = o.optJSONObject("profile")?.let(PcProfile::fromJson),
        )
    }
}

/**
 * One PC's own stream settings. Each value left null follows the phone's Settings, so a profile can change
 * only the resolution for the TV PC, say, and keep everything else in step.
 */
data class PcProfile(
    val maxHeight: Int? = null,
    /** With [customHeight]: a resolution of your own. The PC keeps its picture's shape inside it. */
    val customWidth: Int? = null,
    val customHeight: Int? = null,
    val fps: Int? = null,
    val bitrateMbps: Int? = null,
    val videoCodec: Int? = null,
    val streamingMode: Int? = null,
    /** A saved controller layout (Layout editor › Presets) to use with this PC. */
    val layoutPreset: String? = null,
    val phoneOverlay: Boolean? = null,
    val pcOverlay: Boolean? = null,
) {
    val isEmpty: Boolean get() = this == PcProfile()

    fun toJson(): JSONObject = JSONObject().apply {
        maxHeight?.let { put("maxHeight", it) }
        customWidth?.let { put("customWidth", it) }
        customHeight?.let { put("customHeight", it) }
        fps?.let { put("fps", it) }
        bitrateMbps?.let { put("bitrate", it) }
        videoCodec?.let { put("codec", it) }
        streamingMode?.let { put("mode", it) }
        layoutPreset?.let { put("layout", it) }
        phoneOverlay?.let { put("phoneOverlay", it) }
        pcOverlay?.let { put("pcOverlay", it) }
    }

    companion object {
        private fun JSONObject.int(name: String) = if (has(name)) optInt(name) else null
        private fun JSONObject.bool(name: String) = if (has(name)) optBoolean(name) else null

        fun fromJson(o: JSONObject) = PcProfile(
            maxHeight = o.int("maxHeight"),
            customWidth = o.int("customWidth"),
            customHeight = o.int("customHeight"),
            fps = o.int("fps"),
            bitrateMbps = o.int("bitrate"),
            videoCodec = o.int("codec"),
            streamingMode = o.int("mode"),
            layoutPreset = if (o.has("layout")) o.optString("layout") else null,
            phoneOverlay = o.bool("phoneOverlay"),
            pcOverlay = o.bool("pcOverlay"),
        ).takeUnless { it.isEmpty }
    }
}
