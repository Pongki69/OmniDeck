package com.remotegamestreamer.client

import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.keyframes
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.width
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.PathOperation
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.clipPath
import androidx.compose.ui.graphics.drawscope.clipRect
import androidx.compose.ui.graphics.drawscope.translate
import androidx.compose.ui.graphics.drawscope.withTransform
import androidx.compose.ui.graphics.lerp
import androidx.compose.ui.graphics.vector.PathParser
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

/**
 * The OmniDeck logo, drawn the same way as the PC app's (HostServer/UI/BrandLogo.cs, brand sheet panel 06):
 * an O beside a stemless D whose bars end in diagonal cuts, a soft green ribbon crossing the ring into a
 * two-tone play triangle, and "OMNI DECK" as geometric letters with the K glowing where its arms meet.
 * Mark grid 361 × 200; the O is centred at 100,100 (radius 100, hole 58).
 */
object BrandShapes {
    const val MARK_WIDTH = 361f
    const val MARK_HEIGHT = 200f

    private fun svg(d: String): Path = PathParser().parsePathString(d).toPath()

    val ring: Path by lazy {
        val outer = Path().apply { addOval(Rect(0f, 0f, 200f, 200f)) }
        val inner = Path().apply { addOval(Rect(42f, 42f, 158f, 158f)) }
        Path.combine(PathOperation.Difference, outer, inner)
    }
    val d: Path by lazy { svg("M166,0 L261,0 A100,100 0 0 1 261,200 L166,200 L207,158 L261,158 A58,58 0 0 0 261,42 L207,42 Z") }
    val ribbonBack: Path by lazy { svg("M118,194 C142,160 166,104 182,52 L198,52 C184,106 166,158 150,198 Z") }
    val ribbonFront: Path by lazy { svg("M186,52 L198,52 C192,92 184,130 172,164 C168,166 164,167 160,168 C172,130 181,92 186,52 Z") }
    val playUpper: Path by lazy { svg("M196,52 L247,101 L190,101 Z") }
    val playLower: Path by lazy { svg("M190,101 L247,101 L182,152 Z") }
    val lit: Path by lazy {
        val play = Path.combine(PathOperation.Union, playUpper, playLower)
        val front = Path.combine(PathOperation.Union, ribbonFront, play)
        Path.combine(PathOperation.Union, Path.combine(PathOperation.Intersect, ribbonBack, ring), front)
    }

    // Geometric capitals on a 100-unit cap height with 20-unit strokes: width, shape.
    val letters: Map<Char, Pair<Float, Path>> by lazy {
        mapOf(
            'O' to (104f to svg("M52,0 A52,50 0 1 1 51.99,0 Z M52,20 A32,30 0 1 0 52.01,20 Z")),
            'M' to (118f to svg("M0,100 L0,0 L22,0 L59,60 L96,0 L118,0 L118,100 L98,100 L98,38 L67,88 L51,88 L20,38 L20,100 Z")),
            'N' to (98f to svg("M0,100 L0,0 L20,0 L78,66 L78,0 L98,0 L98,100 L78,100 L20,34 L20,100 Z")),
            'I' to (20f to svg("M0,0 L20,0 L20,100 L0,100 Z")),
            'D' to (96f to svg("M0,0 L46,0 A50,50 0 0 1 46,100 L0,100 Z M20,20 L20,80 L46,80 A30,30 0 0 0 46,20 Z")),
            'E' to (84f to svg("M0,0 L82,0 L82,19 L20,19 L20,41 L74,41 L74,59 L20,59 L20,81 L84,81 L84,100 L0,100 Z")),
            'C' to (98f to svg("M95.1,22 A52,50 0 1 0 95.1,78 L78.5,66.8 A32,30 0 1 1 78.5,33.2 Z")),
            'K' to (98f to svg("M0,0 L20,0 L20,46 L68,0 L96,0 L44,50.6 L98,100 L70,100 L30,64.3 L20,74 L20,100 L0,100 Z")),
        )
    }
    const val LETTER_GAP = 14f
    const val LINE_GAP = 30f

    fun wordWidth(word: String) = word.sumOf { letters.getValue(it).first.toDouble() }.toFloat() + LETTER_GAP * (word.length - 1)
    val WORDMARK_WIDTH get() = maxOf(wordWidth("OMNI"), wordWidth("DECK"))
    const val WORDMARK_HEIGHT = 200f + LINE_GAP
}

/** The mark. Its ring glow breathes and a light sweeps up the ribbon every few seconds. */
@Composable
fun OmniDeckMark(modifier: Modifier = Modifier, animated: Boolean = true) {
    val accent = MaterialTheme.colorScheme.primary
    val text = MaterialTheme.colorScheme.onBackground
    val motion = rememberInfiniteTransition(label = "mark")
    val breathe by motion.animateFloat(.65f, 1f, infiniteRepeatable(tween(1600, easing = FastOutSlowInEasing), RepeatMode.Reverse), label = "breathe")
    val sweep by motion.animateFloat(
        0f, 1f,
        infiniteRepeatable(keyframes {
            durationMillis = 4500
            0f at 0 using FastOutSlowInEasing
            1f at 1400
            1f at 4500
        }),
        label = "sweep",
    )
    Canvas(modifier.aspectRatio(BrandShapes.MARK_WIDTH / BrandShapes.MARK_HEIGHT)) {
        val s = size.height / BrandShapes.MARK_HEIGHT
        withTransform({ scale(s, s, Offset.Zero) }) {
            drawMark(accent, text, if (animated) breathe else 1f, if (animated) sweep else 1f)
        }
    }
}

private fun DrawScope.drawMark(accent: Color, text: Color, breathe: Float, sweep: Float) {
    drawMarkGlow(accent)
    drawMarkBody(accent, text, breathe)
    drawMarkRibbon(accent)
    drawMarkPlay(accent)
    drawMarkShimmer(sweep)
}

/** A glow behind the play triangle (stands in for a blur, which older Android can't do cheaply). */
internal fun DrawScope.drawMarkGlow(accent: Color, strength: Float = 1f) {
    drawCircle(Brush.radialGradient(listOf(accent.copy(alpha = .42f * strength), Color.Transparent), Offset(214f, 101f), 70f), 70f, Offset(214f, 101f))
}

/** The O and the D in the main colour, with the accent breathing on the ring. Mark units (361 × 200). */
internal fun DrawScope.drawMarkBody(accent: Color, text: Color, breathe: Float = 1f) {
    val b = BrandShapes
    drawPath(b.ring, text)
    drawPath(b.d, text)
    // The ring picks up the ribbon's colour around the joint: soft stops, no edge, breathing slowly.
    drawPath(
        b.ring,
        Brush.radialGradient(
            0f to accent.copy(alpha = .5f * breathe), .35f to accent.copy(alpha = .28f * breathe),
            .7f to accent.copy(alpha = .09f * breathe), 1f to Color.Transparent,
            center = Offset(160f, 136f), radius = 110f,
        ),
    )
}

/** The ribbon: bright where it turns into the triangle, shading and fading down the ring. */
internal fun DrawScope.drawMarkRibbon(accent: Color) {
    fun shade(a: Float) = lerp(accent, Color.Black, a)
    val b = BrandShapes
    clipPath(b.ring) {
        drawPath(
            b.ribbonBack,
            Brush.linearGradient(
                0f to accent.copy(alpha = .95f), .45f to shade(.45f).copy(alpha = .8f), 1f to Color.Transparent,
                start = Offset(192f, 52f), end = Offset(128f, 198f),
            ),
        )
        // Soft outer edge: darker toward the outside of the band.
        drawPath(
            b.ribbonBack,
            Brush.linearGradient(listOf(shade(.7f).copy(alpha = .55f), Color.Transparent), start = Offset(130f, 140f), end = Offset(172f, 140f)),
        )
    }
    drawPath(
        b.ribbonFront,
        Brush.verticalGradient(
            0f to lerp(accent, Color.White, .3f), .35f to accent, .8f to shade(.4f).copy(alpha = .7f), 1f to Color.Transparent,
            startY = 52f, endY = 168f,
        ),
    )
}

/** The two-tone play triangle. */
internal fun DrawScope.drawMarkPlay(accent: Color) {
    fun shade(a: Float) = lerp(accent, Color.Black, a)
    val b = BrandShapes
    drawPath(b.playUpper, Brush.linearGradient(listOf(lerp(accent, Color.White, .25f), accent), Offset(196f, 52f), Offset(247f, 101f)))
    drawPath(b.playLower, Brush.linearGradient(listOf(shade(.2f), shade(.55f)), Offset(190f, 101f), Offset(182f, 152f)))

}

/** A band of light travelling up the ribbon and over the triangle; [sweep] 0 → 1, 1 = gone. */
internal fun DrawScope.drawMarkShimmer(sweep: Float) {
    val b = BrandShapes
    if (sweep < 1f) {
        val from = Offset(110f, 210f)
        val to = Offset(262f, 40f)
        val along = -0.3f + 1.6f * sweep
        val centre = from + (to - from) * along
        val half = (to - from) * .14f
        clipPath(b.lit) {
            drawRect(
                Brush.linearGradient(listOf(Color.Transparent, Color.White.copy(alpha = .55f), Color.Transparent), centre - half, centre + half),
                Offset(100f, 40f), androidx.compose.ui.geometry.Size(160f, 170f),
            )
        }
    }
}

/** "OMNI" over "DECK", the K glowing in the accent where its arms meet the stem. */
@Composable
fun OmniDeckWordmark(modifier: Modifier = Modifier) {
    val accent = MaterialTheme.colorScheme.primary
    val text = MaterialTheme.colorScheme.onBackground
    Canvas(modifier.aspectRatio(BrandShapes.WORDMARK_WIDTH / BrandShapes.WORDMARK_HEIGHT)) {
        val s = size.height / BrandShapes.WORDMARK_HEIGHT
        withTransform({ scale(s, s, Offset.Zero) }) { drawWordmark(text, accent) }
    }
}

/** "OMNI" over "DECK" in wordmark units (cap height 100, [BrandShapes.WORDMARK_HEIGHT] tall). */
internal fun DrawScope.drawWordmark(text: Color, accent: Color) {
    word("OMNI", 0f, text, accent)
    word("DECK", 100f + BrandShapes.LINE_GAP, text, accent)
}

private fun DrawScope.word(word: String, top: Float, text: Color, accent: Color) {
    var x = 0f
    for (c in word) {
        val (width, path) = BrandShapes.letters.getValue(c)
        translate(x, top) {
            drawPath(path, text)
            if (c == 'K') {
                clipPath(path) {
                    clipRect(20f, 0f, 100f, 100f) {
                        drawRect(
                            Brush.radialGradient(
                                0f to lerp(accent, Color.White, .1f), .35f to accent, 1f to accent.copy(alpha = 0f),
                                center = Offset(41f, 56f), radius = 54f,
                            ),
                        )
                    }
                }
            }
        }
        x += width + BrandShapes.LETTER_GAP
    }
}

/** Mark, divider and wordmark side by side, as on the PC. */
@Composable
fun OmniDeckLockup(height: Dp, modifier: Modifier = Modifier, animated: Boolean = true) {
    Row(modifier, verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(height * .2f)) {
        OmniDeckMark(Modifier.height(height), animated)
        Box(Modifier.width(1.dp).height(height).background(MaterialTheme.colorScheme.onBackground.copy(alpha = .3f)))
        OmniDeckWordmark(Modifier.height(height * .92f))
    }
}

/** "STREAM • PLAY • ANYWHERE", widely spaced, with accent dots. */
@Composable
fun OmniDeckTagline(modifier: Modifier = Modifier) {
    val accent = MaterialTheme.colorScheme.primary
    Text(
        buildAnnotatedString {
            listOf("STREAM", "PLAY", "ANYWHERE").forEachIndexed { i, w ->
                if (i > 0) withStyle(SpanStyle(color = accent)) { append("   •   ") }
                append(w)
            }
        },
        modifier = modifier,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
        fontSize = 12.sp,
        letterSpacing = 3.sp,
    )
}
