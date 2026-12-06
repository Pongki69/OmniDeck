package com.remotegamestreamer.client.net

import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import java.security.KeyStore
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/**
 * Keeps small secrets (saved PC password keys) encrypted with a key that lives in the Android Keystore and
 * never leaves it. Stored as "ks1:" + Base64(iv + ciphertext). Plain Base64 is what versions before this wrote:
 * still read, and [upgrade] re-saves it protected.
 */
object SecretBox {
    private const val PREFIX = "ks1:"

    /** Does the actual encryption. Swapped in unit tests, which run without a Keystore. */
    interface Engine {
        fun encrypt(plain: ByteArray): ByteArray
        fun decrypt(blob: ByteArray): ByteArray
    }

    @Volatile var engine: Engine = KeystoreEngine

    /** The protected form, or null if the Keystore can't be used (then nothing is saved rather than saving it plain). */
    fun seal(secret: ByteArray): String? =
        runCatching { PREFIX + Base64.getEncoder().encodeToString(engine.encrypt(secret)) }.getOrNull()

    /** The secret, or null when there is none or it can't be read (the Keystore key is gone, or the value is damaged). */
    fun open(stored: String?): ByteArray? {
        if (stored.isNullOrEmpty()) return null
        return runCatching {
            if (stored.startsWith(PREFIX)) engine.decrypt(Base64.getDecoder().decode(stored.substring(PREFIX.length)))
            else Base64.getDecoder().decode(stored) // written by an older version
        }.getOrNull()
    }

    fun needsUpgrade(stored: String?) = !stored.isNullOrEmpty() && !stored.startsWith(PREFIX)

    /** The protected form of an older plain value, or null to keep it as it is: only when it reads back the same. */
    fun upgrade(stored: String): String? {
        if (!needsUpgrade(stored)) return null
        val plain = open(stored) ?: return null
        val sealed = seal(plain) ?: return null
        return sealed.takeIf { open(it)?.contentEquals(plain) == true }
    }

    private object KeystoreEngine : Engine {
        private const val ALIAS = "omnideck_secrets_v1"
        private const val TRANSFORMATION = "AES/GCM/NoPadding"
        private const val IV_SIZE = 12

        private fun key(): SecretKey {
            val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
            (store.getKey(ALIAS, null) as? SecretKey)?.let { return it }
            return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").run {
                init(
                    KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                        .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                        .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                        .setKeySize(256)
                        .build(),
                )
                generateKey()
            }
        }

        override fun encrypt(plain: ByteArray): ByteArray {
            val cipher = Cipher.getInstance(TRANSFORMATION).apply { init(Cipher.ENCRYPT_MODE, key()) }
            return cipher.iv + cipher.doFinal(plain)
        }

        override fun decrypt(blob: ByteArray): ByteArray {
            val cipher = Cipher.getInstance(TRANSFORMATION)
            cipher.init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, blob, 0, IV_SIZE))
            return cipher.doFinal(blob, IV_SIZE, blob.size - IV_SIZE)
        }
    }
}
