package com.remotegamestreamer.client

import android.app.Activity
import android.app.AlertDialog
import android.content.Context
import android.content.Intent
import android.graphics.Color
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Bundle
import android.view.Gravity
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.View
import android.view.WindowManager
import android.view.inputmethod.InputMethodManager
import android.widget.Button
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.SeekBar
import android.widget.TextView
import android.widget.Toast
import com.remotegamestreamer.client.audio.AudioPlayer
import com.remotegamestreamer.client.decoder.FrameReassembler
import com.remotegamestreamer.client.decoder.VideoRenderSurface
import com.remotegamestreamer.client.input.KeyAccessoryBar
import com.remotegamestreamer.client.input.KeyboardSender
import com.remotegamestreamer.client.input.ModifierLatch
import com.remotegamestreamer.client.input.HudLayout
import com.remotegamestreamer.client.input.PhysicalGamepadState
import com.remotegamestreamer.client.input.RemoteKeyboardView
import com.remotegamestreamer.client.input.TouchHudOverlay
import com.remotegamestreamer.client.input.UdpInputSender
import com.remotegamestreamer.client.net.BusyException
import com.remotegamestreamer.client.net.Protocol
import com.remotegamestreamer.client.net.SessionClient
import com.remotegamestreamer.client.net.SessionException
import com.remotegamestreamer.client.net.WrongSecretException
import java.net.DatagramPacket
import java.net.SocketException

/** Full-screen session: video under the translucent HUD. Ends whenever the app leaves the foreground. */
class StreamActivity : Activity() {
    private lateinit var settings: AppSettings
    private lateinit var video: VideoRenderSurface
    private lateinit var hud: TouchHudOverlay
    private lateinit var layoutModel: HudLayout
    private lateinit var streamRoot: FrameLayout
    private var liveLayoutTools: View? = null
    private val physicalGamepad = PhysicalGamepadState()

    private var wifiLock: WifiManager.WifiLock? = null
    private var session: SessionClient? = null
    private var sender: UdpInputSender? = null
    @Volatile private var keyboard: KeyboardSender? = null
    @Volatile private var keyboardAllowed = false
    private val videoBytes = java.util.concurrent.atomic.AtomicLong()
    private var remoteKeyboardShown = false
    /** The PC keys toolbar was opened with the HUD's Fn button (it then shows without the phone keyboard). */
    private var pcKeysShown = false
    private lateinit var remoteKeyboard: RemoteKeyboardView
    private lateinit var keyBar: KeyAccessoryBar
    private val modifierLatch = ModifierLatch()
    /** Phone keyboard state from the window insets, and how far up it reaches (0 when unknown). */
    private var imeVisible = false
    private var imeHeight = 0
    private var sideInsetLeft = 0
    private var sideInsetRight = 0
    private var sensitivityDialog: AlertDialog? = null
    private var audio: AudioPlayer? = null
    private var videoThread: Thread? = null
    @Volatile private var closing = false
    private var physicalR3WasDown = false
    private var editorOpen = false
    /** This PC's own stream profile (connect screen › ⋮ › Stream profile), read fresh each time. */
    private val pcProfile: PcProfile?
        get() = settings.savedPcs().firstOrNull { it.matches(intent.getIntExtra(EXTRA_PC_ID, 0), intent.getStringExtra(EXTRA_HOST).orEmpty()) }?.profile
    /** The controller layout preset this PC's profile uses, if it still exists. */
    private fun profileLayoutPreset(): String? = pcProfile?.layoutPreset?.takeIf { settings.loadHudPreset(it) != null }
    private fun profileLayout(): HudLayout = profileLayoutPreset()?.let { settings.loadHudPreset(it) } ?: settings.layout
    /** Layout edits made over the stream go to the profile's preset when this PC uses one. */
    private fun saveLayout(layout: HudLayout) {
        val preset = profileLayoutPreset()
        if (preset != null) settings.saveHudPreset(preset, layout) else settings.layout = layout
    }
    /** [reconnectSettings] when Settings was opened over the stream. */
    private var settingsBefore: List<Any>? = null
    private var overlayView: TextView? = null
    @Volatile private var playbackHint = 0
    private var gamepadPresent = false
    private val inputManager by lazy { getSystemService(Context.INPUT_SERVICE) as android.hardware.input.InputManager }

    /**
     * Android 15+ says when this screen is being recorded. Recording makes the phone copy every
     * frame into a video as well, so showing frames the moment they decode looks jumpy in the
     * recording: switch to smooth playback for the rest of the session.
     */
    private val recordingListener = java.util.function.Consumer<Int> { state ->
        if (Build.VERSION.SDK_INT >= 35 && state == WindowManager.SCREEN_RECORDING_STATE_VISIBLE && !video.smoothPacing) {
            video.enableSmoothPacing()
            Toast.makeText(this, "Screen recording: switched to smooth playback", Toast.LENGTH_SHORT).show()
        }
    }

    /** Bluetooth and USB (OTG) controllers both appear here as standard gamepads. */
    private val gamepadListener = object : android.hardware.input.InputManager.InputDeviceListener {
        override fun onInputDeviceAdded(deviceId: Int) = onGamepadsChanged()
        override fun onInputDeviceRemoved(deviceId: Int) = onGamepadsChanged()
        override fun onInputDeviceChanged(deviceId: Int) = onGamepadsChanged()
    }

    private fun isGamepadConnected(): Boolean = android.view.InputDevice.getDeviceIds().any { id ->
        val device = android.view.InputDevice.getDevice(id) ?: return@any false
        val sources = device.sources
        !device.isVirtual && ((sources and android.view.InputDevice.SOURCE_GAMEPAD) == android.view.InputDevice.SOURCE_GAMEPAD ||
            (sources and android.view.InputDevice.SOURCE_JOYSTICK) == android.view.InputDevice.SOURCE_JOYSTICK)
    }

    /** A connected controller hides the touch controls; disconnecting it brings them back. */
    private fun onGamepadsChanged() {
        val present = isGamepadConnected()
        if (present == gamepadPresent) return
        gamepadPresent = present
        hud.setTouchControlsHidden(present)
        Toast.makeText(
            this,
            if (present) "Controller connected. Touch controls hidden; tap the eye button to show them." else "Controller disconnected. Touch controls are back.",
            Toast.LENGTH_SHORT,
        ).show()
    }

    /**
     * The HUD's edit button: opens Settings over the stream without ending it (Controller layout
     * is one of its rows). Changes apply when the player comes back.
     */
    private fun openLiveSettings() {
        if (editorOpen || isFinishing) return
        editorOpen = true
        settingsBefore = reconnectSettings()
        LiveLayoutSession.onLeftApp = { runOnUiThread { if (!isFinishing) finish() } }
        startActivity(Intent(this, SettingsActivity::class.java).putExtra(LayoutEditorActivity.EXTRA_LIVE_SESSION, true))
    }

    /** Settings the PC only takes when a stream starts: changing one needs a reconnect. */
    private fun reconnectSettings() = listOf(
        settings.streamRequest(pcProfile).copy(confirmWithB = null),
        settings.sound, settings.stabilizedAudio, settings.singleSocket, settings.recordingMode,
    )

    /** Applies, without a reconnect, everything Settings can change mid-stream. */
    private fun applyLiveSettings() {
        OmniDeckAccent.load(this)
        hud.setTouchDragCameraEnabled(settings.touchDragCamera)
        hud.trackpadStyle = settings.trackpadStyle
        video.smoothPacing = pickSmoothPacing()
        audio?.setGainPercent(settings.streamVolumePercent)
        val phoneOverlay = settings.phoneOverlayFor(pcProfile)
        keyboard?.measurePing = phoneOverlay
        if (phoneOverlay && overlayView == null) startPerformanceOverlay()
        if (!phoneOverlay) overlayView?.let { streamRoot.removeView(it); overlayView = null }
        // Theme, overlay and playback go to the PC as well, as they do when the stream starts.
        syncPrefsWithPc()
        syncInputModeWithPc()
    }

    /**
     * A game profile on the PC may pick the playback mode. Recording mode still wins, because
     * without smooth pacing a screen recording stutters.
     */
    private fun pickSmoothPacing() = when {
        settings.recordingMode -> true
        playbackHint == Protocol.PLAYBACK_HINT_SMOOTH -> true
        playbackHint == Protocol.PLAYBACK_HINT_LOWEST_LATENCY -> false
        else -> settings.smoothPlayback
    }

    private fun syncPrefsWithPc() {
        val sender = keyboard ?: return
        // Theme colour: the one picked last wins, on whichever side it was picked.
        val names = OmniDeckAccent.choices.map { it.first }
        val mine = names.indexOf(settings.themeColor).coerceAtLeast(0)
        // The phone's overlay and the PC's are set separately; playback follows the phone.
        val profile = pcProfile
        sender.syncPrefs(mine, settings.themeColorPending, settings.phoneOverlayFor(profile), settings.smoothPlayback,
            settings.pcOverlayFor(profile)) { theme ->
            val name = names.getOrNull(theme) ?: return@syncPrefs
            settings.syncThemeColor(name)
            runOnUiThread { OmniDeckAccent.select(name) }
        }
    }

    /** Controller and mouse together, or one at a time, as set on this phone. Left to the PC until set here. */
    @Volatile private var sentInputMode: Boolean? = null

    private fun syncInputModeWithPc() {
        val sender = keyboard ?: return
        val together = settings.controllerWithMouse ?: return
        if (together == sentInputMode) return
        sentInputMode = together
        sender.setInputMode(together) { confirmed ->
            if (confirmed) return@setInputMode
            sentInputMode = null
            runOnUiThread {
                Toast.makeText(this, "Update OmniDeck on the PC to use \"Controller and mouse together\".", Toast.LENGTH_LONG).show()
            }
        }
    }

    /** Video or audio settings changed in Settings: offer to reconnect so the PC uses them. */
    private fun offerReconnect() {
        android.app.AlertDialog.Builder(this)
            .setTitle("Use the new video settings?")
            .setMessage("Resolution, frame rate, bitrate, codec and audio take effect when the stream reconnects. " +
                "It takes a second or two and doesn't need a new PIN.")
            .setPositiveButton("Reconnect now") { _, _ -> reconnect() }
            .setNegativeButton("Next time", null)
            .setOnDismissListener { hideSystemBars() }
            .show()
    }

    /** Starts a fresh stream to the same PC with the same PIN or password, then closes this one. */
    private fun reconnect() {
        if (isFinishing) return
        startActivity(Intent(intent).putExtra(EXTRA_RECONNECT, true))
        @Suppress("DEPRECATION") overridePendingTransition(0, 0)
        finish()
    }

    override fun onRestart() {
        super.onRestart()
        if (!editorOpen) return
        editorOpen = false
        LiveLayoutSession.onLeftApp = null
        // Pick up whatever was saved in Settings and the editor.
        applyLiveSettings()
        if (settingsBefore != null && settingsBefore != reconnectSettings() && session != null) offerReconnect()
        settingsBefore = null
        layoutModel.copyFrom(profileLayout())
        hud.refreshLayout()
        hud.setCameraSensitivity(settings.cameraSensitivityPercent, settings.cameraSensitivityYPercent)
        video.setDisplayScale(settings.displayScalePercent)
        video.setStretchToFill(settings.stretchToFill)
        if (gamepadPresent) hud.setTouchControlsHidden(true)
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        OmniDeckAccent.load(this) // the accent chosen in Settings, for the views styled by AppUi
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            window.attributes.layoutInDisplayCutoutMode =
                WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES
        }

        settings = AppSettings(this)
        video = VideoRenderSurface(this).apply { onDecoderError = { fail(it) } }
        video.setDisplayScale(settings.displayScalePercent)
        video.setStretchToFill(settings.stretchToFill)
        layoutModel = profileLayout()
        hud = TouchHudOverlay(this, layoutModel, settings.stickLocked, settings.cameraSensitivityPercent, settings.cameraSensitivityYPercent)
        hud.setTouchDragCameraEnabled(settings.touchDragCamera)
        hud.trackpadStyle = settings.trackpadStyle
        hud.onCameraActiveChanged = { active ->
            runOnUiThread { Toast.makeText(this, if (active) "Camera control on" else "Camera control paused", Toast.LENGTH_SHORT).show() }
        }
        hud.onKeyboardRequested = ::toggleRemoteKeyboard
        hud.onPcKeysRequested = ::togglePcKeys
        hud.onCameraSensitivityRequested = ::showCameraSensitivityDialog
        hud.onLayoutEditRequested = ::showLiveLayoutEditor
        hud.onFullEditorRequested = ::openLiveSettings
        hud.onRemoteInputUnavailable = ::showRemoteInputHint
        inputManager.registerInputDeviceListener(gamepadListener, null)
        gamepadPresent = isGamepadConnected()
        if (gamepadPresent) hud.setTouchControlsHidden(true)
        if (Build.VERSION.SDK_INT >= 35) {
            val state = windowManager.addScreenRecordingCallback(mainExecutor, recordingListener)
            recordingListener.accept(state)
        }

        modifierLatch.releaseAfterKey = settings.releaseModifiersAfterKey
        keyBar = KeyAccessoryBar(this, modifierLatch).apply {
            haptics = settings.keyBarHaptics
            pinned = settings.keyBarPinned
            visibility = View.GONE
            onSend = { key, text, modifiers -> keyboard?.send(text, key, modifiers) }
            onPinChanged = { pinned ->
                settings.keyBarPinned = pinned
                updateKeyBar()
            }
            onKeyboardToggle = ::toggleRemoteKeyboard
            // F1 to F12 add a row: keep the touch controls clear of the taller bar.
            addOnLayoutChangeListener { _, _, top, _, bottom, _, oldTop, _, oldBottom ->
                if (bottom - top != oldBottom - oldTop) post { updateKeyBar() }
            }
        }

        remoteKeyboard = RemoteKeyboardView(this).apply {
            onText = ::typeFromPhoneKeyboard
            onKey = { key -> keyboard?.send("", key, keyBar.consumeModifiers()) }
        }

        streamRoot = FrameLayout(this).apply {
            setBackgroundColor(Color.BLACK)
            addView(video, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT, Gravity.CENTER))
            addView(hud, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))
            addView(remoteKeyboard, FrameLayout.LayoutParams(1, 1)) // invisible typing target
            addView(keyBar, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.WRAP_CONTENT, Gravity.BOTTOM))
        }
        setContentView(streamRoot)
        watchPhoneKeyboard()
        // The phone keyboard slides over the game instead of squashing the video.
        window.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_NOTHING)
        if (settings.phoneOverlayFor(pcProfile)) startPerformanceOverlay()
        hideSystemBars()
        acquireWifiLock()

        val host = intent.getStringExtra(EXTRA_HOST).orEmpty()
        val pin = intent.getIntExtra(EXTRA_PIN, 0)
        Thread({ connect(host, pin) }, "Connect").start()
    }

    private fun connect(host: String, pin: Int) {
        val pcId = intent.getIntExtra(EXTRA_PC_ID, 0)
        val passwordKey = intent.getByteArrayExtra(EXTRA_PASSWORD_KEY)
        try {
            val keyName = if (pcId != 0) "id:$pcId" else host
            val request = settings.streamRequest(pcProfile)
            // One box took the PIN or the password: try what was typed as each it could be, in order.
            val tryPin = intent.getBooleanExtra(EXTRA_TRY_PIN, passwordKey == null)
            val attempts = buildList<ByteArray?> {
                if (passwordKey != null && intent.getBooleanExtra(EXTRA_PASSWORD_FIRST, true)) add(passwordKey)
                if (tryPin) add(null)
                if (passwordKey != null && !contains(passwordKey)) add(passwordKey)
            }
            var connected: Pair<SessionClient, Protocol.Welcome>? = null
            var usedPassword: ByteArray? = null
            var refused: WrongSecretException? = null
            for (key in attempts) {
                val c = SessionClient(host, keyName = keyName)
                try {
                    connected = connectRetryingBusy(c, host, keyName, pin, request, key)
                    usedPassword = key
                    break
                } catch (e: WrongSecretException) {
                    c.close()
                    refused = e
                } catch (e: Exception) {
                    c.close()
                    throw e
                }
            }
            if (connected == null) {
                if (passwordKey != null && intent.getBooleanExtra(EXTRA_SAVED_PASSWORD, false)) {
                    // The saved password no longer works (it was changed or removed on the PC): stop offering one tap.
                    settings.savedPcs().firstOrNull { it.matches(pcId, host) }?.let { pc -> settings.updatePc(pc) { it.copy(passwordKey = null) } }
                    throw SessionException("This PC's password has changed. Enter the new one.")
                }
                throw when {
                    attempts.size > 1 -> WrongSecretException("Wrong PIN or password")
                    passwordKey != null -> WrongSecretException("Wrong password")
                    else -> refused ?: SessionException("Connection failed")
                }
            }
            val (client, welcome) = connected
            val wantedSave = intent.getBooleanExtra(EXTRA_SAVE_PASSWORD, false)
            if (wantedSave && usedPassword == null && !intent.getBooleanExtra(EXTRA_RECONNECT, false)) {
                runOnUiThread {
                    Toast.makeText(this, "Connected with the PIN. PINs change, so to log in with one tap, set a password on the PC: Settings › Network › Instant connect.",
                        Toast.LENGTH_LONG).show()
                }
            }
            // Into the connect screen's list, with the password key if the player asked to remember it.
            settings.rememberPc(pcId, intent.getStringExtra(EXTRA_PC_NAME).orEmpty(), host,
                usedPassword.takeIf { wantedSave }, keepOldKey = usedPassword == null)

            synchronized(this) {
                if (closing) {
                    client.close()
                    return
                }
                session = client
                playbackHint = welcome.playbackHint
                video.smoothPacing = pickSmoothPacing()
                welcome.confirmWithB?.let(settings::syncConfirmWithB)
                video.configure(welcome.codec, welcome.width, welcome.height, welcome.fps)
                if (welcome.fps != request.fps) runOnUiThread {
                    // The PC's stream profile or monitor decided the frame rate, not this phone.
                    Toast.makeText(this, "The PC streams at ${welcome.fps} FPS, not your ${request.fps}: its stream profile " +
                        "or monitor sets the limit. Choose \"Phone decides\" on the PC to use yours.", Toast.LENGTH_LONG).show()
                }
                if (welcome.codec != Protocol.baseCodec(request.codec)) {
                    val names = mapOf(Protocol.VIDEO_H264 to "H.264", Protocol.VIDEO_HEVC to "HEVC", Protocol.VIDEO_AV1 to "AV1",
                        Protocol.VIDEO_HEVC_10 to "HEVC 10-bit", Protocol.VIDEO_AV1_10 to "AV1 10-bit")
                    runOnUiThread {
                        Toast.makeText(this, "This PC's GPU can't encode ${names[request.codec]}, so the stream uses ${names[welcome.codec]}.", Toast.LENGTH_LONG).show()
                    }
                }
                runOnUiThread { window.attributes = window.attributes.apply { preferredRefreshRate = welcome.fps.toFloat() } }
                hud.post {
                    hud.touchpadAvailable = welcome.mouseEnabled
                    hud.setStreamConnected(true)
                }

                sender = UdpInputSender(client.control, welcome.token, client.keys.clientToHost) { state ->
                    if (settings.touchDragCamera) {
                        val r3Down = physicalGamepad.isRightStickClickPressed()
                        if (r3Down && !physicalR3WasDown) hud.toggleCameraActive()
                        physicalR3WasDown = r3Down
                        val (rightX, rightY) = physicalGamepad.rightStickAxes()
                        hud.addPhysicalStickCamera(rightX, rightY)
                    } else {
                        physicalR3WasDown = false
                    }
                    hud.sample(state)
                    physicalGamepad.merge(state, includeRightStick = !settings.touchDragCamera)
                }.also { it.start() }
                // Always created: it also times pings for the performance overlay.
                keyboardAllowed = welcome.mouseEnabled

                keyboard = KeyboardSender(client.controlIn, welcome.token, client.keys, ::onKeyboardResult).apply {
                    measurePing = settings.phoneOverlayFor(pcProfile)
                }
                sentInputMode = null // a new session: the PC needs telling again
                syncPrefsWithPc()
                syncInputModeWithPc()
                keyBar.post {
                    keyBar.extendedKeys = welcome.extendedKeys
                    updateKeyBar()
                }
                if (request.sound) {
                    audio = AudioPlayer(client.audioIn, client.host, welcome.sampleRate, client.keys.audio,
                        stabilized = settings.stabilizedAudio, gainPercent = settings.streamVolumePercent).also { it.start() }
                }
                videoThread = Thread({ receiveVideo(client) }, "VideoReceive").apply {
                    priority = Thread.MAX_PRIORITY
                    start()
                }
            }
        } catch (e: SessionException) {
            fail(e.message ?: "Connection failed")
        } catch (e: Exception) {
            fail("Connection failed: ${e.message}")
        }
    }

    /**
     * On a reconnect the PC may still be closing the stream this one replaces, and answers Busy
     * for a moment: try again a few times. A first connection never retries.
     */
    private fun connectRetryingBusy(first: SessionClient, host: String, keyName: String, pin: Int, request: Protocol.StreamRequest, key: ByteArray?): Pair<SessionClient, Protocol.Welcome> {
        if (!intent.getBooleanExtra(EXTRA_RECONNECT, false)) return first to first.connect(pin, request, settings, key)
        var client = first
        var tries = 1
        while (true) {
            try {
                return client to client.connect(pin, request, settings, key)
            } catch (e: BusyException) {
                if (tries++ >= RECONNECT_TRIES) throw e
                client.close()
                Thread.sleep(400)
                client = SessionClient(host, keyName = keyName)
            } catch (e: Exception) {
                // The caller closes [first]; close a replacement made here.
                if (client !== first) client.close()
                throw e
            }
        }
    }

    /** Mouse and Keyboard are off on the PC by default, for safety. Say how to turn them on. */
    private fun showRemoteInputHint() {
        Toast.makeText(
            this,
            "On the PC, tick \"Allow mouse and keyboard from phone\", then reconnect to use the mouse and keyboard.",
            Toast.LENGTH_LONG,
        ).show()
    }

    /** The HUD's Fn button: F1 to F12, Esc, Ctrl, Alt and the rest, like RustDesk's extra keys, with no phone keyboard. */
    private fun togglePcKeys() {
        if (keyboard == null) return
        if (!keyboardAllowed) { showRemoteInputHint(); return }
        pcKeysShown = !pcKeysShown
        updateKeyBar()
        if (pcKeysShown) keyBar.showFunctionKeys()
    }

    /**
     * Opens or closes the phone's own keyboard over the game. Keys go straight to the focused
     * PC window as they are typed; click the field with the mouse button first.
     */
    private fun toggleRemoteKeyboard() {
        if (keyboard == null) return
        if (!keyboardAllowed) { showRemoteInputHint(); return }
        val imm = getSystemService(Context.INPUT_METHOD_SERVICE) as InputMethodManager
        val showing = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R)
            window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == true
        else remoteKeyboardShown
        if (showing) {
            imm.hideSoftInputFromWindow(remoteKeyboard.windowToken, 0)
            remoteKeyboard.clearFocus()
            remoteKeyboardShown = false
        } else {
            remoteKeyboard.requestFocus()
            imm.showSoftInput(remoteKeyboard, InputMethodManager.SHOW_IMPLICIT)
            remoteKeyboardShown = true
        }
        // Older Android doesn't report the phone keyboard through insets; go by what was asked for.
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.R) {
            imeVisible = remoteKeyboardShown
            updateKeyBar()
        }
    }

    /**
     * Text from the phone keyboard. With Ctrl, Alt, Win (or Shift) on in the toolbar, the first
     * character becomes a shortcut such as Ctrl+C and the rest is typed normally.
     */
    private fun typeFromPhoneKeyboard(text: String) {
        val modifiers = keyBar.consumeModifiers()
        val sender = keyboard ?: return
        if (modifiers == 0 || text.isEmpty()) {
            sender.send(text, Protocol.KEY_NONE)
            return
        }
        val first = String(Character.toChars(text.codePointAt(0)))
        sender.send(first, Protocol.KEY_NONE, modifiers)
        text.substring(first.length).takeIf { it.isNotEmpty() }?.let { sender.send(it, Protocol.KEY_NONE) }
    }

    /** Follows the phone keyboard (and rotation) so the toolbar sits right on top of it. */
    private fun watchPhoneKeyboard() {
        streamRoot.setOnApplyWindowInsetsListener { _, insets ->
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                val ime = android.view.WindowInsets.Type.ime()
                imeVisible = insets.isVisible(ime)
                imeHeight = if (imeVisible) insets.getInsets(ime).bottom else 0
                val sides = insets.getInsets(android.view.WindowInsets.Type.displayCutout())
                sideInsetLeft = sides.left
                sideInsetRight = sides.right
            } else {
                @Suppress("DEPRECATION")
                val cutout = insets.displayCutout
                sideInsetLeft = cutout?.safeInsetLeft ?: 0
                sideInsetRight = cutout?.safeInsetRight ?: 0
            }
            updateKeyBar()
            insets
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            // Slide with the keyboard instead of jumping when its animation ends.
            streamRoot.setWindowInsetsAnimationCallback(object : android.view.WindowInsetsAnimation.Callback(DISPATCH_MODE_CONTINUE_ON_SUBTREE) {
                override fun onProgress(insets: android.view.WindowInsets, running: MutableList<android.view.WindowInsetsAnimation>): android.view.WindowInsets {
                    val bottom = insets.getInsets(android.view.WindowInsets.Type.ime()).bottom
                    if (keyBar.visibility == View.VISIBLE && bottom > 0) keyBar.translationY = -bottom.toFloat()
                    return insets
                }
            })
        } else {
            // Before Android 11 the keyboard's height comes from the visible part of the window.
            val frame = android.graphics.Rect()
            streamRoot.viewTreeObserver.addOnGlobalLayoutListener {
                streamRoot.getWindowVisibleDisplayFrame(frame)
                val covered = (streamRoot.rootView.height - frame.bottom).coerceAtLeast(0)
                val height = if (covered > 80 * resources.displayMetrics.density) covered else 0
                if (height != imeHeight) {
                    imeHeight = height
                    updateKeyBar()
                }
            }
        }
    }

    /**
     * Shows the toolbar while the phone keyboard is open (or always, when pinned) and puts it
     * just above the keyboard. Pinned with the keyboard closed, the touch controls move up so
     * the bar never covers them. Closing it lets go of every modifier.
     */
    private fun updateKeyBar() {
        if (!::keyBar.isInitialized) return
        val show = keyboard != null && keyboardAllowed && (imeVisible || keyBar.pinned || pcKeysShown)
        // Typing: clear the game controls off the picture, like Mouse mode does.
        hud.keyboardMode = keyboard != null && keyboardAllowed && (imeVisible || pcKeysShown)
        val hudParams = hud.layoutParams as? FrameLayout.LayoutParams
        if (!show) {
            if (keyBar.visibility == View.VISIBLE) keyBar.releaseAll()
            keyBar.visibility = View.GONE
            if (hudParams != null && hudParams.bottomMargin != 0) hud.layoutParams = hudParams.apply { bottomMargin = 0 }
            return
        }
        if (!imeVisible) modifierLatch.clearLatched()
        keyBar.visibility = View.VISIBLE
        // Keyboard open but its height unknown (some older phones): dock at the top, clear of it.
        val atTop = imeVisible && imeHeight == 0
        val params = keyBar.layoutParams as FrameLayout.LayoutParams
        params.gravity = if (atTop) Gravity.TOP else Gravity.BOTTOM
        params.leftMargin = sideInsetLeft
        params.rightMargin = sideInsetRight
        keyBar.layoutParams = params
        keyBar.translationY = if (atTop) 0f else -imeHeight.toFloat()
        keyBar.post {
            val inset = if (!imeVisible && keyBar.visibility == View.VISIBLE) keyBar.height else 0
            val current = hud.layoutParams as? FrameLayout.LayoutParams ?: return@post
            if (current.bottomMargin != inset) hud.layoutParams = current.apply { bottomMargin = inset }
        }
    }

    /** Stays open without blocking the screen behind it, so the player can swipe to try each setting. */
    private fun showCameraSensitivityDialog() {
        if (sensitivityDialog?.isShowing == true) return

        val padding = (16 * resources.displayMetrics.density).toInt()
        val content = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(padding, padding, padding, 0)
        }

        fun addSlider(
            title: String,
            initial: Int,
            min: Int = AppSettings.MIN_CAMERA_SENSITIVITY,
            upperBound: Int = AppSettings.MAX_CAMERA_SENSITIVITY,
            onChange: (Int) -> Unit,
        ) {
            val label = TextView(this).apply { text = "$title: $initial%" }
            content.addView(label)
            content.addView(SeekBar(this).apply {
                max = upperBound - min
                progress = initial.coerceIn(min, upperBound) - min
                AppUi.styleSlider(this)
                setOnSeekBarChangeListener(object : SeekBar.OnSeekBarChangeListener {
                    override fun onProgressChanged(seekBar: SeekBar?, value: Int, fromUser: Boolean) {
                        if (!fromUser) return
                        label.text = "$title: ${min + value}%"
                        onChange(min + value)
                    }
                    override fun onStartTrackingTouch(seekBar: SeekBar?) = Unit
                    override fun onStopTrackingTouch(seekBar: SeekBar?) = Unit
                })
            })
        }

        addSlider("Left / right", settings.cameraSensitivityPercent) {
            settings.cameraSensitivityPercent = it
            hud.setCameraSensitivity(it, settings.cameraSensitivityYPercent)
        }
        addSlider("Up / down", settings.cameraSensitivityYPercent) {
            settings.cameraSensitivityYPercent = it
            hud.setCameraSensitivity(settings.cameraSensitivityPercent, it)
        }
        addSlider("Stream display size", settings.displayScalePercent, min = 50, upperBound = 100) {
            settings.displayScalePercent = it
            video.setDisplayScale(it)
        }

        content.addView(Button(this).apply {
            text = "Edit layout over game"
            AppUi.styleButton(this, primary = true)
            setOnClickListener {
                sensitivityDialog?.dismiss()
                showLiveLayoutEditor()
            }
        })

        sensitivityDialog = AlertDialog.Builder(this)
            .setView(content)
            .setPositiveButton("Done", null)
            .create()
            .apply {
                setCanceledOnTouchOutside(false)
                window?.setGravity(Gravity.TOP)
                window?.clearFlags(WindowManager.LayoutParams.FLAG_DIM_BEHIND)
                window?.addFlags(WindowManager.LayoutParams.FLAG_NOT_TOUCH_MODAL)
                show()
            }
    }

    /** Edit the HUD over the real stream so control placement and the video bounds can be judged together. */
    private fun showLiveLayoutEditor() {
        if (liveLayoutTools != null || isFinishing) return
        hud.setEditMode(true)

        val title = TextView(this).apply {
            text = "Game view size"
            textSize = 13f
            setTextColor(AppUi.textPrimary)
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(10), 0, dp(6), 0)
        }
        val value = TextView(this).apply {
            text = "${settings.displayScalePercent}%"
            textSize = 13f
            setTextColor(AppUi.textSecondary)
            gravity = Gravity.CENTER
            minWidth = dp(48)
        }
        val size = SeekBar(this).apply {
            max = 50
            progress = settings.displayScalePercent - 50
            AppUi.styleSlider(this)
            setOnSeekBarChangeListener(object : SeekBar.OnSeekBarChangeListener {
                override fun onProgressChanged(seekBar: SeekBar?, progress: Int, fromUser: Boolean) {
                    if (!fromUser) return
                    settings.displayScalePercent = progress + 50
                    value.text = "${progress + 50}%"
                    video.setDisplayScale(progress + 50)
                }
                override fun onStartTrackingTouch(seekBar: SeekBar?) = Unit
                override fun onStopTrackingTouch(seekBar: SeekBar?) = Unit
            })
        }
        val fill = Button(this).apply {
            text = if (settings.stretchToFill) "Fill ✓" else "Fill"
            AppUi.styleButton(this, primary = settings.stretchToFill)
            setOnClickListener {
                settings.stretchToFill = !settings.stretchToFill
                video.setStretchToFill(settings.stretchToFill)
                text = if (settings.stretchToFill) "Fill ✓" else "Fill"
                AppUi.styleButton(this, primary = settings.stretchToFill)
            }
        }
        val done = Button(this).apply {
            text = "Done"
            AppUi.styleButton(this, primary = true)
            setOnClickListener {
                saveLayout(layoutModel)
                hud.setEditMode(false)
                (liveLayoutTools?.parent as? FrameLayout)?.removeView(liveLayoutTools)
                liveLayoutTools = null
            }
        }
        val panel = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(8), dp(4), dp(8), dp(4))
            AppUi.cardBackground(this)
            addView(title)
            addView(size, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
            addView(value)
            addView(fill)
            addView(done)
        }
        liveLayoutTools = panel
        streamRoot.addView(panel, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.WRAP_CONTENT, Gravity.TOP).apply {
            leftMargin = dp(12); rightMargin = dp(12); topMargin = dp(18)
        })
    }

    private fun dp(value: Int) = (value * resources.displayMetrics.density).toInt()

    private fun onKeyboardResult(result: KeyboardSender.Result) {
        val message = when (result) {
            KeyboardSender.Result.REFUSED -> "Turn on \"Allow mouse and keyboard from phone\" on the PC"
            KeyboardSender.Result.NO_ANSWER -> "The PC didn't get that. Check the field and send it again."
            KeyboardSender.Result.SENT -> return
        }
        runOnUiThread { if (!isFinishing) Toast.makeText(this, message, Toast.LENGTH_LONG).show() }
    }

    private fun receiveVideo(client: SessionClient) {
        val reassembler = FrameReassembler { data, length, keyframe -> video.submit(data, length, keyframe) }
        val buffer = ByteArray(1500)
        val plain = ByteArray(1500)
        val packet = DatagramPacket(buffer, buffer.size)
        // The PC sends frames continuously, so a long silence means it ended the stream or the network dropped.
        val source = client.videoIn // the video socket, or the shared one in single-socket mode
        var lastVideo = android.os.SystemClock.elapsedRealtime()

        while (!closing) {
            try {
                source.receive(packet, 1000)
            } catch (_: java.net.SocketTimeoutException) {
                if (android.os.SystemClock.elapsedRealtime() - lastVideo > VIDEO_SILENCE_LIMIT_MS) {
                    fail("The PC ended the stream, or the connection was lost.")
                    return
                }
                continue
            } catch (_: SocketException) {
                return // socket closed on teardown
            }
            if (packet.address != client.host) continue
            val length = client.keys.video.open(buffer, packet.length, plain)
            if (length >= 0) {
                lastVideo = android.os.SystemClock.elapsedRealtime()
                videoBytes.addAndGet(packet.length.toLong())
                reassembler.push(plain, length)
            }
        }
    }

    /** Small FPS / bitrate / decode / ping readout in the top-left corner, updated every second. */
    private fun startPerformanceOverlay() {
        val overlay = TextView(this).also { overlayView = it }.apply {
            setTextColor(Color.WHITE)
            textSize = 11f
            typeface = android.graphics.Typeface.MONOSPACE
            setPadding(dp(8), dp(4), dp(8), dp(4))
            background = android.graphics.drawable.GradientDrawable().apply {
                setColor(Color.argb(170, 8, 12, 18))
                cornerRadius = dp(8).toFloat()
            }
        }
        streamRoot.addView(overlay, FrameLayout.LayoutParams(FrameLayout.LayoutParams.WRAP_CONTENT, FrameLayout.LayoutParams.WRAP_CONTENT, Gravity.TOP or Gravity.START).apply {
            leftMargin = dp(12); topMargin = dp(10)
        })
        var last = android.os.SystemClock.elapsedRealtime()
        val tick = object : Runnable {
            override fun run() {
                if (isFinishing || overlayView !== overlay) return
                val now = android.os.SystemClock.elapsedRealtime()
                val seconds = ((now - last) / 1000f).coerceAtLeast(.001f)
                last = now
                val (frames, decodeMs) = video.takeStats()
                val mbps = videoBytes.getAndSet(0) * 8 / 1_000_000f / seconds
                val ping = keyboard?.pingMs ?: -1
                overlay.text = String.format(java.util.Locale.US, "%3.0f FPS  %5.1f Mbps  decode %4.1f ms  ping %s",
                    frames / seconds, mbps, decodeMs, if (ping >= 0) "$ping ms" else "—")
                overlay.postDelayed(this, 1000)
            }
        }
        overlay.post(tick)
    }

    private fun fail(message: String) {
        runOnUiThread {
            if (!isFinishing) {
                Toast.makeText(this, message, Toast.LENGTH_LONG).show()
                finish()
            }
        }
    }

    private fun acquireWifiLock() {
        val wifi = applicationContext.getSystemService(Context.WIFI_SERVICE) as WifiManager
        val mode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) WifiManager.WIFI_MODE_FULL_LOW_LATENCY
        else @Suppress("DEPRECATION") WifiManager.WIFI_MODE_FULL_HIGH_PERF
        wifiLock = wifi.createWifiLock(mode, "RemoteGameStreamer").apply { acquire() }
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) hideSystemBars()
    }

    override fun onResume() {
        super.onResume()
        if (::settings.isInitialized && ::hud.isInitialized) {
            hud.setTouchDragCameraEnabled(settings.touchDragCamera)
            hud.trackpadStyle = settings.trackpadStyle
        }
        if (::keyBar.isInitialized) {
            modifierLatch.releaseAfterKey = settings.releaseModifiersAfterKey
            keyBar.haptics = settings.keyBarHaptics
        }
    }

    override fun onPause() {
        // Nothing stays switched on while the player is away.
        if (::keyBar.isInitialized) keyBar.releaseAll()
        super.onPause()
    }

    override fun dispatchKeyEvent(event: KeyEvent): Boolean {
        if ((event.action == KeyEvent.ACTION_DOWN || event.action == KeyEvent.ACTION_UP) &&
            physicalGamepad.handleKey(event, event.action == KeyEvent.ACTION_DOWN)) return true
        return super.dispatchKeyEvent(event)
    }

    override fun onGenericMotionEvent(event: MotionEvent): Boolean {
        if (physicalGamepad.handleMotion(event)) return true
        return super.onGenericMotionEvent(event)
    }

    override fun onStop() {
        super.onStop()
        // No background streaming. The layout editor is the one exception: it opens on top and
        // ends the stream itself if the player leaves the app from there.
        if (!editorOpen) finish()
    }

    override fun onDestroy() {
        runCatching { inputManager.unregisterInputDeviceListener(gamepadListener) }
        if (Build.VERSION.SDK_INT >= 35) runCatching { windowManager.removeScreenRecordingCallback(recordingListener) }
        if (editorOpen) LiveLayoutSession.onLeftApp = null
        sensitivityDialog?.dismiss()
        if (::hud.isInitialized) hud.setStreamConnected(false)
        synchronized(this) {
            closing = true
            keyboard?.stop()
            sender?.stop() // sends Bye, so it must run before the sockets close
            audio?.stop()
            video.stop()
            session?.close()
            videoThread?.join(200)
        }
        wifiLock?.let { if (it.isHeld) it.release() }
        super.onDestroy()
    }

    companion object {
        const val EXTRA_HOST = "host"
        const val EXTRA_PIN = "pin"
        /** [EXTRA_PIN] holds what was typed as a PIN (it may also be the password). */
        const val EXTRA_TRY_PIN = "tryPin"
        /** Try [EXTRA_PASSWORD_KEY] before the PIN. */
        const val EXTRA_PASSWORD_FIRST = "passwordFirst"
        const val EXTRA_PC_ID = "pcId"
        /** This stream replaces one being closed to use new settings: the PC may be busy for a moment. */
        const val EXTRA_RECONNECT = "reconnect"
        private const val RECONNECT_TRIES = 8
        const val EXTRA_PC_NAME = "pcName"
        /** The access-password key ([com.remotegamestreamer.client.net.AccessKey]); when set, the PIN is not used. */
        const val EXTRA_PASSWORD_KEY = "passwordKey"
        /** Keep [EXTRA_PASSWORD_KEY] with the saved PC, for one-tap connections. */
        const val EXTRA_SAVE_PASSWORD = "savePassword"
        /** [EXTRA_PASSWORD_KEY] came from the saved PC (so a refusal means it went stale). */
        const val EXTRA_SAVED_PASSWORD = "savedPassword"
        /** No video for this long ends the stream screen. Covers encoder start-up with room to spare. */
        private const val VIDEO_SILENCE_LIMIT_MS = 6000L
    }
}
