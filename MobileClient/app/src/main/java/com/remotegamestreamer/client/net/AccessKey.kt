package com.remotegamestreamer.client.net

import javax.crypto.SecretKeyFactory
import javax.crypto.spec.PBEKeySpec

/**
 * The PC's access password, turned into the 32-byte key the PC stores (PcAccess.Derive on the PC).
 * Only this key is sent (encrypted) and saved on the phone; the password itself never is.
 */
object AccessKey {
    const val SIZE = 32
    const val ITERATIONS = 120_000

    /** Slow on purpose (about a third of a second): call it off the main thread. */
    fun derive(password: String, pcId: Int): ByteArray {
        val spec = PBEKeySpec(password.toCharArray(), "OmniDeck access ${formatRaw(pcId)}".toByteArray(Charsets.UTF_8), ITERATIONS, SIZE * 8)
        return try {
            SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256").generateSecret(spec).encoded
        } finally {
            spec.clearPassword()
        }
    }

    /** "482913075": nine digits, as the PC salts with. */
    fun formatRaw(id: Int): String = "%09d".format(id.toLong() and 0xFFFFFFFFL)

    /** "482 913 075", as the PC shows it. */
    fun format(id: Int): String = formatRaw(id).let { "${it.substring(0, 3)} ${it.substring(3, 6)} ${it.substring(6)}" }

    /** The ID in what was typed ("482 913 075", "482913075"), or null if it isn't one. */
    fun parseId(text: String): Int? {
        val trimmed = text.trim()
        if (trimmed.isEmpty() || !trimmed.all { it.isDigit() || it == ' ' || it == '-' }) return null
        val digits = trimmed.filter(Char::isDigit)
        return if (digits.length == 9 && digits[0] != '0') digits.toInt() else null
    }
}
