package com.remotegamestreamer.client

import android.content.Context
import android.media.AudioAttributes
import android.media.SoundPool
import java.io.ByteArrayOutputStream
import java.io.File
import kotlin.math.PI
import kotlin.math.exp
import kotlin.math.sin

/**
 * Menu sounds for the phone app, made in code like the PC app's (HostServer NavSounds): a short dry tick for
 * each detent of a turning wheel (a little higher turning up, lower turning down) and a soft click to select.
 * Quiet, quick and played through SoundPool so a fast spin can tick without lag. Off with "Menu sounds".
 */
object UiSounds {
    enum class Cue { TICK_UP, TICK_DOWN, SELECT, INTRO }

    private const val RATE = 44_100
    private var pool: SoundPool? = null
    private val ids = mutableMapOf<Cue, Int>()
    private val ready = mutableSetOf<Int>()
    private var enabled = true
    private var lastStream = 0
    // A cue asked for while its sound was still loading plays as soon as it's ready (if that's soon).
    private var pending: Pair<Cue, Long>? = null

    /** Loads the sounds ahead of the first one, so it isn't silent. */
    fun prepare(context: Context) {
        if (pool == null) init(context.applicationContext)
    }

    fun play(context: Context, cue: Cue) {
        if (pool == null) init(context.applicationContext)
        if (!enabled) return
        val id = ids[cue] ?: return
        if (id in ready) lastStream = pool?.play(id, 1f, 1f, 1, 0, 1f) ?: 0
        else pending = cue to android.os.SystemClock.uptimeMillis()
    }

    private var introPlayer: android.media.MediaPlayer? = null

    /**
     * The intro's soundtrack, through MediaPlayer at media volume: menu sounds use the system stream,
     * which silent and vibrate mode mute, and SoundPool could drop a sound this long while it loads.
     * Has its own switch ("Startup sound"), so turning menu sounds off doesn't silence it.
     */
    fun playIntro(context: Context) {
        val app = context.applicationContext
        if (!AppSettings(app).startupSound) return
        runCatching {
            val file = File(File(app.cacheDir, "ui-sounds").apply { mkdirs() }, "intro-v1.wav")
            if (!file.exists()) file.writeBytes(render(Cue.INTRO))
            introPlayer?.release()
            introPlayer = android.media.MediaPlayer().apply {
                setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_GAME).setContentType(AudioAttributes.CONTENT_TYPE_MUSIC).build())
                setDataSource(file.path)
                setOnCompletionListener { it.release(); if (introPlayer === it) introPlayer = null }
                prepare()
                start()
            }
        }
    }

    /** Stops the cue playing now (the intro, when it's skipped). */
    fun stop() {
        pending = null
        if (lastStream != 0) pool?.stop(lastStream)
        introPlayer?.let { runCatching { it.stop() }; it.release() }
        introPlayer = null
    }

    /** Re-reads the "Menu sounds" setting (call after changing it). */
    fun refresh(context: Context) {
        enabled = AppSettings(context).menuSounds
    }

    private fun init(context: Context) {
        enabled = AppSettings(context).menuSounds
        val p = SoundPool.Builder()
            .setMaxStreams(3)
            .setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_ASSISTANCE_SONIFICATION).setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION).build())
            .build()
        p.setOnLoadCompleteListener { pool, sampleId, status ->
            if (status != 0) return@setOnLoadCompleteListener
            ready += sampleId
            val (cue, at) = pending ?: return@setOnLoadCompleteListener
            if (ids[cue] == sampleId) {
                pending = null
                if (android.os.SystemClock.uptimeMillis() - at < 600) lastStream = pool.play(sampleId, 1f, 1f, 1, 0, 1f)
            }
        }
        pool = p
        val dir = File(context.cacheDir, "ui-sounds").apply { mkdirs() }
        Cue.entries.forEach { cue ->
            val file = File(dir, "${cue.name.lowercase()}-v1.wav")
            if (!file.exists()) file.writeBytes(render(cue))
            ids[cue] = p.load(file.path, 1)
        }
    }

    /** The cue as a 16-bit mono WAV, normalised to a quiet peak. Public for tests. */
    fun render(cue: Cue): ByteArray {
        val samples: DoubleArray
        val level: Double
        when (cue) {
            Cue.TICK_UP, Cue.TICK_DOWN -> {
                val pitch = if (cue == Cue.TICK_UP) 1.12 else .89
                samples = DoubleArray((RATE * .03).toInt())
                tok(samples, 2200 * pitch, 1300 * pitch, 1.0, .0035)
                click(samples, .18, 3000.0)
                level = .12
            }
            Cue.SELECT -> {
                samples = DoubleArray((RATE * .09).toInt())
                tok(samples, 1500.0, 760.0, 1.0, .02)
                level = .16
            }
            Cue.INTRO -> {
                samples = intro()
                level = .26
            }
        }
        return wav(samples, level)
    }

    /**
     * The logo intro's soundtrack, the same as the PC's (NavSounds.Intro), timed to [SplashIntro] in seconds:
     * a low pad under everything, ticks as the outlines draw (0.2–0.75), swishes with the fill (0.8, 1.15), the
     * play triangle's click and chime (1.9), a sparkle (2.05–2.5), the wordmark's streak (2.5) and a warm chord as
     * the lockup lands (3.0), ringing out to silence by 5 s.
     */
    private fun intro(): DoubleArray {
        val d3 = 146.83; val a3 = 220.0; val d5 = 587.33; val fs5 = 739.99; val a5 = 880.0
        val d6 = 1174.66; val e6 = 1318.5; val fs6 = 1479.98; val a6 = 1760.0
        val b = DoubleArray((RATE * 5.0).toInt())
        pad(b, 0.0, 4.9, d3, .5, 1.4, 1.6)
        pad(b, .4, 4.4, a3, .32, 1.4, 1.6)
        listOf(.2, .35, .6, .75).forEachIndexed { i, at -> tok(b, 900.0 + i * 180, 500.0 + i * 90, .32, .018, at) }
        swish(b, .8, .3, .35)
        swish(b, 1.15, .45, .45)
        tok(b, 380.0, 190.0, .45, .04, 1.2)
        tok(b, 1500.0, 760.0, .9, .022, 1.9)
        bell(b, 1.92, a5, .45, .25, .2)
        bell(b, 1.98, d6, .4, .3, .2)
        listOf(e6, a6, fs6, d6 * 2).forEachIndexed { i, f -> bell(b, 2.05 + i * .15, f, .16, .12, .1) }
        swish(b, 2.48, .4, .9)
        listOf(d5 to 0.0, fs5 to .04, a5 to .08, d6 to .12).forEach { (f, delay) -> bell(b, 3.0 + delay, f, .42, 1.1, .12) }
        bell(b, 3.0, d3 * 2, .5, 1.4, .05)
        bell(b, 3.35, a6, .12, .3, .1)
        val fade = (RATE * .5).toInt() // ring out to silence, never a click at the end
        for (i in 0 until fade) b[b.size - fade + i] *= 1 - i.toDouble() / fade
        return b
    }

    private fun pad(b: DoubleArray, start: Double, seconds: Double, freq: Double, gain: Double, attack: Double, release: Double) {
        val s0 = (start * RATE).toInt()
        val n = minOf(b.size - s0, (seconds * RATE).toInt())
        for (i in 0 until n) {
            val t = i.toDouble() / RATE
            val env = minOf(1.0, t / attack) * minOf(1.0, (seconds - t) / release)
            val w = 2 * PI * freq * t
            b[s0 + i] += gain * env * (sin(w) + .3 * sin(2.003 * w) + .12 * sin(3 * w + sin(2 * PI * .4 * t)))
        }
    }

    private fun bell(b: DoubleArray, start: Double, freq: Double, gain: Double, decay: Double, brightness: Double) {
        val s0 = (start * RATE).toInt()
        for (i in s0 until b.size) {
            val t = (i - s0).toDouble() / RATE
            val env = minOf(1.0, t / .003) * exp(-t / decay)
            if (env < .0005 && t > .003) break
            val w = 2 * PI * freq * t
            b[i] += gain * env * (sin(w) + brightness * sin(2 * w) * exp(-t / (decay * .5)) + brightness * .3 * sin(3.01 * w) * exp(-t / (decay * .3)))
        }
    }

    private fun swish(b: DoubleArray, start: Double, seconds: Double, gain: Double) {
        val rng = java.util.Random(11)
        val s0 = (start * RATE).toInt()
        val n = minOf(b.size - s0, (RATE * seconds).toInt())
        var low = 0.0
        var band = 0.0
        for (i in 0 until n) {
            val t = i.toDouble() / n
            val f = 2 * sin(PI * (900 + 4200 * t * t) / RATE) // a band-pass sweeping upward
            val x = rng.nextDouble() * 2 - 1
            low += f * band
            val high = x - low - .6 * band
            band += f * high
            b[s0 + i] += gain * band * sin(PI * t)
        }
    }

    /** A rounded "tok": a sine whose pitch falls fast from [from] to [to], with a quick exponential fade. */
    private fun tok(b: DoubleArray, from: Double, to: Double, gain: Double, decay: Double, start: Double = 0.0) {
        var phase = 0.0
        val s0 = (start * RATE).toInt()
        for (i in s0 until b.size) {
            val t = (i - s0).toDouble() / RATE
            val env = minOf(1.0, t / .001) * exp(-t / decay)
            if (env < .0005 && t > .001) break
            phase += 2 * PI * (to + (from - to) * exp(-t / .006)) / RATE
            b[i] += gain * env * (sin(phase) + .18 * sin(2 * phase) * exp(-t / (decay * .4)))
        }
    }

    /** A tiny click: a few ms of high-passed noise, like a physical detent. */
    private fun click(b: DoubleArray, gain: Double, cutoff: Double) {
        val rng = java.util.Random(7)
        val a = exp(-2 * PI * cutoff / RATE)
        var lastIn = 0.0
        var lastOut = 0.0
        for (i in 0 until minOf(b.size, (RATE * .006).toInt())) {
            val x = rng.nextDouble() * 2 - 1
            lastOut = a * (lastOut + x - lastIn)
            lastIn = x
            b[i] += gain * lastOut * exp(-i / (RATE * .0012))
        }
    }

    private fun wav(samples: DoubleArray, peak: Double): ByteArray {
        val max = samples.maxOf { kotlin.math.abs(it) }.takeIf { it > 0 } ?: 1.0
        val data = ByteArray(samples.size * 2)
        samples.forEachIndexed { i, s ->
            val v = (s / max * peak * Short.MAX_VALUE).toInt().coerceIn(Short.MIN_VALUE.toInt(), Short.MAX_VALUE.toInt())
            data[i * 2] = (v and 0xFF).toByte()
            data[i * 2 + 1] = (v shr 8 and 0xFF).toByte()
        }
        val out = ByteArrayOutputStream()
        fun int(v: Int) { out.write(v and 0xFF); out.write(v shr 8 and 0xFF); out.write(v shr 16 and 0xFF); out.write(v shr 24 and 0xFF) }
        fun short(v: Int) { out.write(v and 0xFF); out.write(v shr 8 and 0xFF) }
        out.write("RIFF".toByteArray()); int(36 + data.size); out.write("WAVE".toByteArray())
        out.write("fmt ".toByteArray()); int(16); short(1); short(1); int(RATE); int(RATE * 2); short(2); short(16)
        out.write("data".toByteArray()); int(data.size); out.write(data)
        return out.toByteArray()
    }
}
