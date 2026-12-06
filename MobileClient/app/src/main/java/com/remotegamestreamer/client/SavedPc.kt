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
    }

    companion object {
        fun fromJson(o: JSONObject) = SavedPc(
            id = o.optInt("id"),
            name = o.optString("name"),
            address = o.optString("address"),
            lastUsed = o.optLong("lastUsed"),
            favorite = o.optBoolean("favorite"),
            passwordKey = if (o.has("passwordKey")) o.getString("passwordKey") else null,
        )
    }
}
