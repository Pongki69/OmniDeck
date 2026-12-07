package com.remotegamestreamer.client.decoder

import android.content.Context
import android.media.MediaCodec
import android.media.MediaFormat
import android.os.Build
import android.view.Surface
import android.view.SurfaceHolder
import android.view.SurfaceView

/** Hardware H.264/HEVC decoder rendering straight to a SurfaceView, letterboxed to the stream. */
class VideoRenderSurface(context: Context) : SurfaceView(context), SurfaceHolder.Callback {

    var onDecoderError: ((String) -> Unit)? = null

    private val lock = Object()
    private var codec: MediaCodec? = null
    private var outputThread: Thread? = null
    @Volatile private var pacer: FramePacer? = null
    private var surfaceReady = false

    private var mime: String? = null
    private var streamWidth = 0
    private var streamHeight = 0
    private var streamFps = 60
    private var displayScale = 1f
    private var stretchToFill = false
    private var presentationUs = 0L

    init {
        holder.addCallback(this)
    }

    /**
     * False shows each frame the moment it is decoded (lowest latency). True spaces frames at
     * least one frame apart, which smooths out Wi-Fi bunching for up to one frame of extra delay.
     */
    @Volatile var smoothPacing = false

    // Read by the performance overlay. Frames shown, and decode time summed over the same frames.
    private val framesShown = java.util.concurrent.atomic.AtomicInteger()
    private val decodeNanosTotal = java.util.concurrent.atomic.AtomicLong()
    private val submitTimes = LongArray(SUBMIT_SLOTS)

    /** Switches to smooth playback now, even mid-stream (for example when screen recording starts). */
    fun enableSmoothPacing() {
        synchronized(lock) {
            smoothPacing = true
            val decoder = codec ?: return
            if (pacer == null) pacer = FramePacer(decoder, streamFps, display?.refreshRate ?: 60f)
        }
    }

    /** Frames shown and their average decode time in ms since the last call. */
    fun takeStats(): Pair<Int, Float> {
        val frames = framesShown.getAndSet(0)
        val nanos = decodeNanosTotal.getAndSet(0)
        return frames to if (frames > 0) nanos / frames / 1_000_000f else 0f
    }

    /** Safe to call from any thread, before or after the surface exists. [codec] is a Protocol.VIDEO_* value. */
    fun configure(codec: Int, width: Int, height: Int, fps: Int) {
        synchronized(lock) {
            mime = when (com.remotegamestreamer.client.net.Protocol.baseCodec(codec)) {
                com.remotegamestreamer.client.net.Protocol.VIDEO_HEVC -> MediaFormat.MIMETYPE_VIDEO_HEVC
                com.remotegamestreamer.client.net.Protocol.VIDEO_AV1 -> MIME_AV1
                else -> MediaFormat.MIMETYPE_VIDEO_AVC
            }
            streamWidth = width
            streamHeight = height
            streamFps = fps
            startLocked()
        }
        post { requestLayout() }
    }

    /** Scales the letterboxed stream within the phone display without changing stream resolution. */
    fun setDisplayScale(percent: Int) {
        displayScale = percent.coerceIn(50, 100) / 100f
        requestLayout()
    }

    fun setStretchToFill(enabled: Boolean) {
        stretchToFill = enabled
        requestLayout()
    }

    override fun onMeasure(widthMeasureSpec: Int, heightMeasureSpec: Int) {
        val availableW = (MeasureSpec.getSize(widthMeasureSpec) * displayScale).toInt()
        val availableH = (MeasureSpec.getSize(heightMeasureSpec) * displayScale).toInt()
        if (stretchToFill) {
            setMeasuredDimension(availableW, availableH)
            return
        }
        if (streamWidth == 0 || streamHeight == 0 || availableW == 0 || availableH == 0) {
            setMeasuredDimension(availableW, availableH)
            return
        }
        val fitHeight = availableW * streamHeight / streamWidth
        if (fitHeight <= availableH) setMeasuredDimension(availableW, fitHeight)
        else setMeasuredDimension(availableH * streamWidth / streamHeight, availableH)
    }

    override fun surfaceCreated(holder: SurfaceHolder) {
        synchronized(lock) {
            surfaceReady = true
            startLocked()
        }
    }

    override fun surfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) = Unit

    override fun surfaceDestroyed(holder: SurfaceHolder) {
        synchronized(lock) {
            surfaceReady = false
            stopLocked()
        }
    }

    private fun startLocked() {
        val type = mime ?: return
        if (!surfaceReady || codec != null) return

        try {
            val format = MediaFormat.createVideoFormat(type, streamWidth, streamHeight).apply {
                setInteger(MediaFormat.KEY_PRIORITY, 0) // realtime
                // Asks the decoder to run at full clock instead of pacing itself for playback (as Moonlight does).
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) setInteger(MediaFormat.KEY_OPERATING_RATE, Short.MAX_VALUE.toInt())
                setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, streamWidth * streamHeight * 2) // room for keyframes at very high bitrates
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
                setInteger("vendor.qti-ext-dec-low-latency.enable", 1) // ignored on non-Qualcomm decoders
            }
            // Asks the phone to run its display at the stream's rate (for example 120 Hz).
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                holder.surface.setFrameRate(streamFps.toFloat(), Surface.FRAME_RATE_COMPATIBILITY_FIXED_SOURCE)
            }
            val decoder = MediaCodec.createDecoderByType(type)
            decoder.configure(format, holder.surface, null, 0)
            decoder.start()
            codec = decoder
            pacer = if (smoothPacing) FramePacer(decoder, streamFps, display?.refreshRate ?: 60f) else null
            outputThread = Thread({ outputLoop(decoder) }, "VideoOutput").apply {
                priority = Thread.MAX_PRIORITY
                start()
            }
        } catch (e: Exception) {
            onDecoderError?.invoke("This phone could not start the video decoder: ${e.message}")
        }
    }

    /** Feeds one complete access unit. Called from the receive thread. */
    fun submit(data: ByteArray, length: Int, keyframe: Boolean) {
        synchronized(lock) {
            val decoder = codec ?: return
            try {
                val index = decoder.dequeueInputBuffer(INPUT_TIMEOUT_US)
                if (index < 0) return // decoder busy: drop rather than build up latency
                val buffer = decoder.getInputBuffer(index) ?: return
                if (length > buffer.capacity()) {
                    decoder.queueInputBuffer(index, 0, 0, presentationUs, 0)
                    return
                }
                buffer.clear()
                buffer.put(data, 0, length)
                presentationUs += 16_666
                submitTimes[((presentationUs / 16_666) % SUBMIT_SLOTS).toInt()] = System.nanoTime()
                decoder.queueInputBuffer(index, 0, length, presentationUs, if (keyframe) MediaCodec.BUFFER_FLAG_KEY_FRAME else 0)
            } catch (_: IllegalStateException) {
                // Decoder was stopped underneath us during teardown.
            }
        }
    }

    private fun outputLoop(decoder: MediaCodec) {
        val info = MediaCodec.BufferInfo()
        try {
            while (!Thread.currentThread().isInterrupted) {
                val index = decoder.dequeueOutputBuffer(info, OUTPUT_TIMEOUT_US)
                if (index < 0) continue
                val now = System.nanoTime()
                val submitted = submitTimes[((info.presentationTimeUs / 16_666) % SUBMIT_SLOTS).toInt()]
                if (submitted in 1..now) decodeNanosTotal.addAndGet(now - submitted)
                framesShown.incrementAndGet()
                val framePacer = pacer
                if (framePacer != null) framePacer.offer(index) // shown on a display refresh
                else decoder.releaseOutputBuffer(index, true)     // shown the moment it is decoded
            }
        } catch (_: IllegalStateException) {
            // Normal path when the codec is stopped.
        }
    }

    fun stop() {
        synchronized(lock) {
            mime = null
            stopLocked()
        }
    }

    private fun stopLocked() {
        val decoder = codec ?: return
        codec = null
        outputThread?.interrupt()
        outputThread = null
        pacer?.stop() // before the decoder stops: its queued frames belong to the decoder
        pacer = null
        try {
            decoder.stop()
        } catch (_: IllegalStateException) {
            // Already in an error state: release below still frees it.
        }
        decoder.release()
    }

    companion object {
        private const val INPUT_TIMEOUT_US = 4_000L
        private const val OUTPUT_TIMEOUT_US = 8_000L
        private const val SUBMIT_SLOTS = 64
        const val MIME_AV1 = "video/av01"

        /** Which Protocol.VIDEO_* codecs this phone can decode. */
        fun decodableCodecs(): Set<Int> {
            val types = android.media.MediaCodecList(android.media.MediaCodecList.REGULAR_CODECS).codecInfos
                .filter { !it.isEncoder }.flatMap { it.supportedTypes.map(String::lowercase) }.toSet()
            return buildSet {
                add(com.remotegamestreamer.client.net.Protocol.VIDEO_H264)
                if (MediaFormat.MIMETYPE_VIDEO_HEVC in types) add(com.remotegamestreamer.client.net.Protocol.VIDEO_HEVC)
                if (MIME_AV1 in types) add(com.remotegamestreamer.client.net.Protocol.VIDEO_AV1)
                if (supportsProfile(MediaFormat.MIMETYPE_VIDEO_HEVC, android.media.MediaCodecInfo.CodecProfileLevel.HEVCProfileMain10))
                    add(com.remotegamestreamer.client.net.Protocol.VIDEO_HEVC_10)
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q &&
                    supportsProfile(MIME_AV1, android.media.MediaCodecInfo.CodecProfileLevel.AV1ProfileMain10))
                    add(com.remotegamestreamer.client.net.Protocol.VIDEO_AV1_10)
            }
        }

        /** A decoder on this phone takes [profile] (a 10-bit one, say) for [mime]. */
        private fun supportsProfile(mime: String, profile: Int): Boolean = runCatching {
            android.media.MediaCodecList(android.media.MediaCodecList.REGULAR_CODECS).codecInfos.any { info ->
                !info.isEncoder && info.supportedTypes.any { it.equals(mime, ignoreCase = true) } &&
                    info.getCapabilitiesForType(mime).profileLevels.any { it.profile == profile }
            }
        }.getOrDefault(false)
    }
}
