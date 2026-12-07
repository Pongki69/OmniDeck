package com.remotegamestreamer.client

import android.content.Context
import android.content.Intent
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import com.remotegamestreamer.client.net.AccessKey
import com.remotegamestreamer.client.net.FoundPc
import com.remotegamestreamer.client.net.PcFinder
import com.remotegamestreamer.client.update.Updater

class MainActivity : ComponentActivity() {
    private companion object {
        var introPlayed = false
    }

    private val connectState = ConnectState()
    private var refreshKey by mutableIntStateOf(0)
    private var resumed by mutableStateOf(false)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        val preferences = getSharedPreferences("connection", Context.MODE_PRIVATE)
        val settings = AppSettings(this)
        UiSounds.prepare(this) // the intro's soundtrack is ready when it starts
        // The intro plays once each time the app is opened (not again on rotation or coming back to it).
        val playIntro = !introPlayed && settings.introAnimation
        introPlayed = true
        setContent {
            OmniDeckTheme {
                var showIntro by rememberSaveable { mutableStateOf(playIntro) }
                ConnectionScreen(
                    settings = settings,
                    initialTarget = preferences.getString("address", "").orEmpty(),
                    state = connectState,
                    refreshKey = refreshKey,
                    active = resumed,
                    onConnect = { target, secret -> connect(target, secret) },
                    onSettings = { startActivity(Intent(this, SettingsActivity::class.java)) },
                    onAccount = { startActivity(Intent(this, SettingsActivity::class.java).putExtra(SettingsActivity.EXTRA_OPEN_ACCOUNT, true)) },
                )
                if (showIntro) SplashIntro(onFinished = { showIntro = false })
            }
        }

        val isDebugBuild = applicationInfo.flags and android.content.pm.ApplicationInfo.FLAG_DEBUGGABLE != 0
        if (savedInstanceState == null && !isDebugBuild) Updater(this).check(quiet = true)
    }

    override fun onResume() {
        super.onResume()
        resumed = true
        refreshKey++
        connectState.busy = null // back from a stream (or a failed one)
    }

    override fun onPause() {
        resumed = false
        super.onPause()
    }

    private class ConnectFailure(message: String) : Exception(message)

    /**
     * Finds the PC (an ID is looked up on the network, at its last address first; an address is asked who it is),
     * turns a password into its key, then opens the stream. The slow parts run off the main thread.
     */
    private fun connect(target: String, secret: ConnectSecret) {
        if (connectState.busy != null) return
        val settings = AppSettings(this)
        val savedPc = (secret as? ConnectSecret.Saved)?.pc
        val id = savedPc?.id?.takeIf { it != 0 } ?: AccessKey.parseId(target)
        connectState.error = null
        connectState.hint = null
        connectState.busy = if (id != null) "Finding ${AccessKey.format(id)}…" else "Connecting…"
        Thread({
            try {
                val known = settings.savedPcs().filter { pc -> id != null && pc.id == id || savedPc != null && pc.key == savedPc.key }.map { it.address }
                val found: FoundPc? = if (id != null) PcFinder.find(id, known).firstOrNull() else PcFinder.probe(target)
                if (id != null && found == null) {
                    throw ConnectFailure(
                        "Couldn't find PC ${AccessKey.format(id)}. Check that it's on with OmniDeck open, and that this phone is on the same " +
                            "Wi-Fi. Away from home, type its Tailscale address instead.",
                    )
                }
                val address = found?.address ?: savedPc?.address ?: target
                val pcId = found?.id ?: savedPc?.id ?: 0
                val name = found?.name ?: savedPc?.name ?: address
                // A PC with a password takes only the password; a PC without one takes only its PIN (like RustDesk).
                // Only when the PC didn't say (an older OmniDeck) is what was typed tried as both.
                var tryPin = false
                var pin = 0
                var tryPassword = false
                val passwordKey: ByteArray? = when (secret) {
                    is ConnectSecret.Saved -> (secret.pc.passwordKeyBytes()
                        ?: throw ConnectFailure("The saved password for $name couldn't be read. Enter the password again."))
                        .also { tryPassword = true }
                    is ConnectSecret.Code -> {
                        val code = secret.code
                        val looksLikePin = code.length == 6 && code.all(Char::isDigit)
                        when {
                            found?.hasPassword == true -> tryPassword = true
                            found != null || pcId == 0 -> tryPin = looksLikePin
                            else -> { tryPin = looksLikePin; tryPassword = code.length >= 6 }
                        }
                        if (tryPin) pin = code.toInt()
                        if (!tryPin && !tryPassword) throw ConnectFailure("Enter the 6-digit PIN shown on the PC.")
                        if (tryPassword && code.length < 6) throw ConnectFailure("$name's password has at least 6 characters.")
                        if (tryPassword) {
                            runOnUiThread { connectState.busy = "Checking…" }
                            AccessKey.derive(code, pcId)
                        } else null
                    }
                }
                val remember = secret is ConnectSecret.Code && secret.remember
                val save = secret is ConnectSecret.Saved || remember
                val passwordFirst = !tryPin || remember || secret is ConnectSecret.Saved
                runOnUiThread {
                    getSharedPreferences("connection", Context.MODE_PRIVATE).edit().putString("address", target).apply()
                    connectState.busy = "Connecting to $name…"
                    connectState.launched++
                    startActivity(
                        Intent(this, StreamActivity::class.java)
                            .putExtra(StreamActivity.EXTRA_HOST, address)
                            .putExtra(StreamActivity.EXTRA_PIN, pin)
                            .putExtra(StreamActivity.EXTRA_TRY_PIN, tryPin)
                            .putExtra(StreamActivity.EXTRA_PASSWORD_FIRST, passwordFirst && tryPassword)
                            .putExtra(StreamActivity.EXTRA_PC_ID, pcId)
                            .putExtra(StreamActivity.EXTRA_PC_NAME, name)
                            .putExtra(StreamActivity.EXTRA_PASSWORD_KEY, passwordKey.takeIf { tryPassword })
                            .putExtra(StreamActivity.EXTRA_SAVE_PASSWORD, save)
                            .putExtra(StreamActivity.EXTRA_SAVED_PASSWORD, secret is ConnectSecret.Saved),
                    )
                }
            } catch (e: Exception) {
                runOnUiThread {
                    connectState.busy = null
                    connectState.error = e.message ?: "Couldn't connect"
                }
            }
        }, "Find PC").start()
    }
}
