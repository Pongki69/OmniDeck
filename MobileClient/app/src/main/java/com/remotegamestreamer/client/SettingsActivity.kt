package com.remotegamestreamer.client

import android.content.Intent
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import com.remotegamestreamer.client.decoder.VideoRenderSurface
import com.remotegamestreamer.client.net.Protocol
import com.remotegamestreamer.client.update.Updater

/**
 * Settings, from the connect screen or over a running stream (the HUD's edit button). Over a
 * stream, the stream keeps running behind it and picks up the changes when the player goes back;
 * leaving the app from here ends the stream, the same as leaving it from the stream itself.
 */
class SettingsActivity : ComponentActivity() {
    companion object {
        /** Open straight on the Account & stats page (the account picture on the main screen). */
        const val EXTRA_OPEN_ACCOUNT = "open_account"
    }

    private var liveSession = false
    /** True while the layout editor is opened from here, so stopping is not leaving the app. */
    private var openedEditor = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        liveSession = intent.getBooleanExtra(LayoutEditorActivity.EXTRA_LIVE_SESSION, false)
        val settings = AppSettings(this)
        // Only codecs this phone can decode are offered.
        val codecs = VideoRenderSurface.decodableCodecs()
        if (settings.videoCodec !in codecs) settings.videoCodec = Protocol.VIDEO_H264
        val updater = Updater(this)

        setContent {
            OmniDeckTheme {
                SettingsScreen(
                    settings = settings,
                    versionLabel = updater.versionLabel,
                    codecs = codecs,
                    onBack = ::finish,
                    onEditLayout = {
                        openedEditor = true
                        startActivity(Intent(this, LayoutEditorActivity::class.java).putExtra(LayoutEditorActivity.EXTRA_LIVE_SESSION, liveSession))
                    },
                    onCheckUpdates = { updater.check(quiet = false) },
                    openAccount = intent.getBooleanExtra(EXTRA_OPEN_ACCOUNT, false),
                    liveNote = if (liveSession) "Your game keeps streaming. Changes apply when you go back; video changes ask to reconnect." else null,
                )
            }
        }
    }

    override fun onRestart() {
        super.onRestart()
        openedEditor = false
        // The player left the app from the layout editor, which ended the stream: nothing to return to.
        if (liveSession && LiveLayoutSession.onLeftApp == null) finish()
    }

    override fun onStop() {
        super.onStop()
        if (liveSession && !openedEditor && !LiveLayoutSession.systemPickerOpen && !isFinishing && !isChangingConfigurations) {
            LiveLayoutSession.leftApp()
            finish()
        }
    }
}
