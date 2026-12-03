package com.remotegamestreamer.client

import android.content.Intent
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import com.remotegamestreamer.client.decoder.VideoRenderSurface
import com.remotegamestreamer.client.net.Protocol
import com.remotegamestreamer.client.update.Updater

class SettingsActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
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
                    onEditLayout = { startActivity(Intent(this, LayoutEditorActivity::class.java)) },
                    onCheckUpdates = { updater.check(quiet = false) },
                )
            }
        }
    }
}
