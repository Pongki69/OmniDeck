package com.remotegamestreamer.client

import com.remotegamestreamer.client.net.SecretBox
import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/** The Keystore isn't there in unit tests, so a plain AES-GCM key stands in for it. */
class SecretBoxTest {
    private val key = SecretKeySpec(ByteArray(32) { it.toByte() }, "AES")
    private val fake = object : SecretBox.Engine {
        override fun encrypt(plain: ByteArray): ByteArray {
            val iv = ByteArray(12) { 7 }
            val c = Cipher.getInstance("AES/GCM/NoPadding").apply { init(Cipher.ENCRYPT_MODE, key, GCMParameterSpec(128, iv)) }
            return iv + c.doFinal(plain)
        }
        override fun decrypt(blob: ByteArray): ByteArray {
            val c = Cipher.getInstance("AES/GCM/NoPadding").apply { init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(128, blob, 0, 12)) }
            return c.doFinal(blob, 12, blob.size - 12)
        }
    }
    private val broken = object : SecretBox.Engine {
        override fun encrypt(plain: ByteArray): ByteArray = throw java.security.GeneralSecurityException("no keystore")
        override fun decrypt(blob: ByteArray): ByteArray = throw java.security.GeneralSecurityException("no keystore")
    }
    private lateinit var real: SecretBox.Engine
    private val secret = ByteArray(32) { (it * 3).toByte() }

    @Before fun swap() { real = SecretBox.engine; SecretBox.engine = fake }
    @After fun restore() { SecretBox.engine = real }

    @Test
    fun sealedSecretsReadBackAndAreNotPlain() {
        val stored = SecretBox.seal(secret)!!
        assertTrue(stored.startsWith("ks1:"))
        assertFalse(stored.contains(Base64.getEncoder().encodeToString(secret)))
        assertArrayEquals(secret, SecretBox.open(stored))
        assertFalse(SecretBox.needsUpgrade(stored))
    }

    @Test
    fun olderPlainKeysStillWorkAndUpgrade() {
        val old = Base64.getEncoder().encodeToString(secret)
        assertArrayEquals(secret, SecretBox.open(old))
        assertTrue(SecretBox.needsUpgrade(old))
        val upgraded = SecretBox.upgrade(old)!!
        assertArrayEquals(secret, SecretBox.open(upgraded))
        assertNull(SecretBox.upgrade(upgraded))
    }

    @Test
    fun withoutAKeystoreNothingIsLostOrSavedPlain() {
        SecretBox.engine = broken
        val old = Base64.getEncoder().encodeToString(secret)
        assertNull(SecretBox.upgrade(old)) // left as it was, still usable
        assertArrayEquals(secret, SecretBox.open(old))
        assertNull(SecretBox.seal(secret)) // never falls back to plain
    }

    @Test
    fun damagedValuesReadAsNoSecret() {
        assertNull(SecretBox.open(null))
        assertNull(SecretBox.open("ks1:AAAA"))
        assertNull(SecretBox.open("not base64 !"))
        assertNull(SecretBox.upgrade("not base64 !"))
    }
}
