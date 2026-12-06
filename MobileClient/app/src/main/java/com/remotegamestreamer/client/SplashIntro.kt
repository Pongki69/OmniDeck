package com.remotegamestreamer.client

import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.CubicBezierEasing
import androidx.compose.animation.core.Easing
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.PathMeasure
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.clipRect
import androidx.compose.ui.graphics.drawscope.rotate
import androidx.compose.ui.graphics.drawscope.scale
import androidx.compose.ui.graphics.drawscope.translate
import androidx.compose.ui.graphics.drawscope.withTransform
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.drawText
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import kotlinx.coroutines.launch

/**
 * The intro that plays when the app opens: the PC app's (HostServer SplashIntro), building the logo the way
 * the brand sheet shows it. 01 a construction grid and the O's circles draw on; 02 the D's outline follows,
 * with guide arrows; 03 the shapes fill in faintly; 04 they go solid, the ribbon sweeps up the ring, the play
 * triangle pops in and arrows orbit the joint; 05 the mark slides aside as "OMNI DECK" streaks in; 06 the
 * divider and tagline complete the lockup. About five seconds with its own soundtrack; a tap skips it.
 */
@Composable
fun SplashIntro(onFinished: () -> Unit) {
    val context = LocalContext.current
    val clock = remember { Animatable(0f) }
    val fade = remember { Animatable(1f) }
    val scope = rememberCoroutineScope()
    val measurer = rememberTextMeasurer()
    val accent = MaterialTheme.colorScheme.primary
    val text = MaterialTheme.colorScheme.onBackground
    val muted = MaterialTheme.colorScheme.onSurfaceVariant
    val page = MaterialTheme.colorScheme.background

    LaunchedEffect(Unit) {
        UiSounds.play(context, UiSounds.Cue.INTRO)
        clock.animateTo(END, tween((END * 1000).toInt(), easing = LinearEasing))
        fade.animateTo(0f, tween(500, easing = FastOutSlowInEasing))
        onFinished()
    }

    Box(
        Modifier.fillMaxSize()
            .graphicsLayer { alpha = fade.value }
            .background(page)
            .semantics { contentDescription = "OmniDeck intro. Tap to skip." }
            .clickable(remember { MutableInteractionSource() }, indication = null) {
                UiSounds.stop()
                scope.launch {
                    clock.stop()
                    fade.animateTo(0f, tween(250))
                    onFinished()
                }
            },
    ) {
        // A soft pool of the accent behind the logo, on the whole screen: inside the padded logo area it was
        // wider than the space on a phone held upright, so it stopped in hard edges at the left and right.
        Canvas(Modifier.fillMaxSize()) {
            drawRect(Brush.radialGradient(
                0f to accent.copy(alpha = .13f), .55f to accent.copy(alpha = .05f), 1f to Color.Transparent,
                center = center, radius = size.maxDimension * .6f,
            ))
        }
        Canvas(Modifier.fillMaxSize().padding(24.dp)) {
            val s = minOf(size.width / CANVAS_W, size.height / CANVAS_H)
            translate((size.width - CANVAS_W * s) / 2, (size.height - CANVAS_H * s) / 2) {
                scale(s, s, Offset.Zero) {
                    scene(clock.value, accent, text, muted, measurer)
                }
            }
        }
    }
}

private const val CANVAS_W = 1040f
private const val CANVAS_H = 460f
private const val MARK_LEFT = 115f
private const val MARK_TOP = 90f
private const val DIVIDER_LEFT = 525f
private const val WORD_LEFT = 572f
private const val CENTER_SHIFT = (CANVAS_W - BrandShapes.MARK_WIDTH) / 2 - MARK_LEFT
private const val END = 4.7f

private val Smooth = FastOutSlowInEasing
private val EaseOut = CubicBezierEasing(.22f, 1f, .36f, 1f)
private val Pop = CubicBezierEasing(.34f, 1.56f, .64f, 1f) // a little overshoot

/** 0 before [from], 1 after [to], eased between. */
private fun span(t: Float, from: Float, to: Float, easing: Easing = Smooth): Float =
    easing.transform(((t - from) / (to - from)).coerceIn(0f, 1f))

/** Piecewise keys (time, value), eased between each pair. */
private fun keys(t: Float, vararg k: Pair<Float, Float>, easing: Easing = Smooth): Float {
    if (t <= k.first().first) return k.first().second
    for (i in 1 until k.size) {
        val (t0, v0) = k[i - 1]
        val (t1, v1) = k[i]
        if (t <= t1) return v0 + (v1 - v0) * span(t, t0, t1, easing)
    }
    return k.last().second
}

private fun DrawScope.scene(t: Float, accent: Color, text: Color, muted: Color, measurer: androidx.compose.ui.text.TextMeasurer) {
    val shift = CENTER_SHIFT * (1 - span(t, 2.4f, 3.1f))
    val settle = keys(t, 0f to .96f, 3.1f to .96f, 3.6f to 1f)
    withTransform({ scale(settle, settle, Offset(CANVAS_W / 2, CANVAS_H / 2)) }) {
        translate(MARK_LEFT + shift, MARK_TOP) { mark(t, accent, text) }

        // 05 · the wordmark streaks in, with light streaks running ahead of it.
        val wordIn = span(t, 2.5f, 3.1f, EaseOut)
        if (wordIn > 0f) {
            val streak = keys(t, 2.45f to 0f, 2.6f to 1f, 3.0f to 0f)
            if (streak > 0f) for ((i, y) in listOf(70f, 130f, 190f).withIndex()) {
                val x = DIVIDER_LEFT - 40 + (1 - wordIn) * 260 - i * 30
                drawLine(
                    Brush.horizontalGradient(listOf(Color.Transparent, accent.copy(alpha = .7f * streak), Color.Transparent), x, x + 260),
                    Offset(x, MARK_TOP + y), Offset(x + 260, MARK_TOP + y), 2f,
                )
            }
            val k = 200f / BrandShapes.WORDMARK_HEIGHT
            translate(WORD_LEFT + (1 - wordIn) * 70, MARK_TOP) {
                scale(k, k, Offset.Zero) {
                    drawContext.canvas.saveLayer(Rect(-20f, -20f, 460f, 260f), androidx.compose.ui.graphics.Paint().apply { alpha = wordIn })
                    drawWordmark(text, accent)
                    drawContext.canvas.restore()
                }
            }
        }

        // 06 · the divider grows and the tagline fades in.
        val divider = span(t, 2.9f, 3.3f)
        if (divider > 0f) {
            val mid = MARK_TOP + 100
            drawLine(text.copy(alpha = .3f), Offset(DIVIDER_LEFT, mid - 100 * divider), Offset(DIVIDER_LEFT, mid + 100 * divider), 2f)
        }
        val tag = span(t, 3.2f, 3.7f)
        if (tag > 0f) {
            val tagline = buildAnnotatedString {
                listOf("STREAM", "PLAY", "ANYWHERE").forEachIndexed { i, w ->
                    if (i > 0) withStyle(SpanStyle(color = accent)) { append("    •    ") }
                    append(w)
                }
            }
            val layout = measurer.measure(tagline, TextStyle(color = muted, fontSize = 22.sp, letterSpacing = 6.sp), density = androidx.compose.ui.unit.Density(1f))
            drawText(layout, topLeft = Offset((CANVAS_W - layout.size.width) / 2, MARK_TOP + 250 + (1 - tag) * 10), alpha = tag)
        }
    }
}

/** The mark being built, in mark units (361 × 200). */
private fun DrawScope.mark(t: Float, accent: Color, text: Color) {
    val faint = text.copy(alpha = .19f)

    // 01 · construction grid on the mark's own lines.
    val grid = keys(t, 0f to 0f, .4f to 1f, 1.9f to 1f, 2.4f to 0f)
    if (grid > 0f) {
        val dash = PathEffect.dashPathEffect(floatArrayOf(4f, 4f))
        for (y in listOf(0f, 42f, 100f, 158f, 200f)) drawLine(faint.copy(alpha = faint.alpha * grid), Offset(-70f, y), Offset(462f, y), 1f, pathEffect = dash)
        for (x in listOf(0f, 100f, 166f, 207f, 261f, 361f)) drawLine(faint.copy(alpha = faint.alpha * grid), Offset(x, -40f), Offset(x, 240f), 1f, pathEffect = dash)
    }

    // 01 / 02 · outlines draw on: a guide circle, the O's circles, then the D.
    val outlines = keys(t, 1.6f to 1f, 2.15f to 0f)
    if (outlines > 0f) {
        val guideAlpha = keys(t, 1.9f to 1f, 2.3f to 0f)
        drawOn(circle(114f), accent.copy(alpha = .5f * guideAlpha), 1.2f, span(t, .1f, .7f))
        drawOn(circle(100f), text.copy(alpha = outlines), 2f, span(t, .2f, .8f))
        drawOn(circle(58f), text.copy(alpha = outlines), 2f, span(t, .35f, .9f))
        drawOn(BrandShapes.d, text.copy(alpha = outlines), 2f, span(t, .6f, 1.25f))
    }
    // 02 · guide arrows pointing the D into place.
    val arrows = keys(t, .8f to 0f, 1f to 1f, 1.5f to 1f, 1.8f to 0f)
    if (arrows > 0f) {
        val dx = keys(t, .8f to -10f, 1.8f to 16f)
        for (y in listOf(20f, 100f, 180f)) arrow(Offset(430f + dx, y), 26f, text.copy(alpha = .55f * arrows))
    }

    // 03 / 04 · the shapes fill in faintly, then go solid.
    val body = keys(t, 1.15f to 0f, 1.45f to .22f, 1.7f to .22f, 2.1f to 1f)
    if (body > 0f) {
        drawContext.canvas.saveLayer(Rect(-10f, -10f, 380f, 210f), androidx.compose.ui.graphics.Paint().apply { alpha = body })
        drawMarkBody(accent, text)
        drawContext.canvas.restore()
    }

    // 04 · the ribbon sweeps up the ring from the bottom.
    val ribbon = span(t, 1.75f, 2.35f, EaseOut)
    if (ribbon > 0f) {
        val top = 210f - 170f * ribbon
        clipRect(0f, top, 361f, 210f) { drawMarkRibbon(accent) }
    }

    // 04 · the play triangle pops in with a twist, glowing.
    val pop = span(t, 2.05f, 2.45f, Pop)
    if (pop > 0f) {
        val joint = Offset(214f, 101f)
        val glow = keys(t, 2.2f to .8f, 2.8f to 1.8f, 3.5f to 1f)
        drawMarkGlow(accent, glow)
        withTransform({
            rotate(-25f * (1 - span(t, 2.05f, 2.5f, EaseOut)), joint)
            scale(pop, pop, joint)
        }) { drawMarkPlay(accent) }
    }

    // 04 · arrows orbit the joint.
    val orbit = keys(t, 1.75f to 0f, 2.05f to .9f, 2.7f to .9f, 3.05f to 0f)
    if (orbit > 0f) {
        val turn = keys(t, 1.75f to -40f, 3.05f to 160f, easing = EaseOut)
        val hub = Offset(214f, 100f)
        rotate(turn, hub) {
            orbitArc(hub, 140f, 200f, 120f, accent.copy(alpha = .75f * orbit))
            orbitArc(hub, 140f, 20f, 120f, accent.copy(alpha = .75f * orbit))
            orbitArc(hub, 76f, 300f, 100f, accent.copy(alpha = .88f * orbit))
            orbitArc(hub, 76f, 120f, 100f, accent.copy(alpha = .88f * orbit))
        }
    }

    // Once it's all in place, the light starts travelling over the ribbon.
    if (t > 3.0f) drawMarkShimmer(span(t, 3.1f, 4.3f))
}

private fun circle(r: Float) = Path().apply { addOval(Rect(Offset(100f, 100f), r)) }

/** Draws the first [progress] of [path]'s outline, like a pen tracing it. */
private fun DrawScope.drawOn(path: Path, color: Color, width: Float, progress: Float) {
    if (progress <= 0f) return
    val measure = PathMeasure().apply { setPath(path, false) }
    val part = Path()
    measure.getSegment(0f, measure.length * progress, part, true)
    drawPath(part, color, style = Stroke(width, cap = StrokeCap.Round))
}

private fun DrawScope.arrow(tip: Offset, length: Float, color: Color) {
    drawLine(color, Offset(tip.x - length, tip.y), tip, 2f, StrokeCap.Round)
    drawLine(color, tip, Offset(tip.x - 8f, tip.y - 6f), 2f, StrokeCap.Round)
    drawLine(color, tip, Offset(tip.x - 8f, tip.y + 6f), 2f, StrokeCap.Round)
}

/** An arc of [sweep] degrees from [start] round [hub], with an arrowhead at its end. */
private fun DrawScope.orbitArc(hub: Offset, r: Float, start: Float, sweep: Float, color: Color) {
    drawArc(color, start, sweep, false, Offset(hub.x - r, hub.y - r), Size(r * 2, r * 2), style = Stroke(2.5f, cap = StrokeCap.Round))
    val end = Math.toRadians((start + sweep).toDouble())
    val tip = Offset(hub.x + r * kotlin.math.cos(end).toFloat(), hub.y + r * kotlin.math.sin(end).toFloat())
    val back = Math.toRadians((start + sweep - 8).toDouble())
    val base = Offset(hub.x + r * kotlin.math.cos(back).toFloat(), hub.y + r * kotlin.math.sin(back).toFloat())
    val dir = (tip - base) / (tip - base).getDistance()
    val normal = Offset(-dir.y, dir.x)
    drawLine(color, tip, tip - dir * 9f + normal * 6f, 2.5f, StrokeCap.Round)
    drawLine(color, tip, tip - dir * 9f - normal * 6f, 2.5f, StrokeCap.Round)
}
