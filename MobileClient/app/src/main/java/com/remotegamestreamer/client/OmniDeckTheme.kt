package com.remotegamestreamer.client

import android.content.Context
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Shapes
import androidx.compose.material3.Surface
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.lerp
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import kotlin.math.PI
import kotlin.math.sin

/**
 * The accent colour, shared with the PC app: the same seven choices in the same order
 * (HostServer/UI/Theme.cs). Changing it in Settings recolours every open screen at once.
 */
object OmniDeckAccent {
    val choices: List<Pair<String, Color>> = listOf(
        "Mint" to Color(0xFF78F0C8),
        "Sky" to Color(0xFF6CC4FF),
        "Violet" to Color(0xFFB49CFF),
        "Rose" to Color(0xFFFF7EB6),
        "Coral" to Color(0xFFFF9A6E),
        "Gold" to Color(0xFFF5CC5C),
        "Lime" to Color(0xFFA8EB5E),
    )

    var current by mutableStateOf(choices[0].second)
        private set
    var name by mutableStateOf(choices[0].first)
        private set
    private var loaded = false

    fun colorFor(name: String): Color = choices.firstOrNull { it.first == name }?.second ?: choices[0].second

    /** Reads the saved choice once per process; screens call it before drawing. */
    fun load(context: Context) {
        if (loaded) return
        loaded = true
        select(AppSettings(context).themeColor)
    }

    fun select(name: String) {
        this.name = choices.firstOrNull { it.first == name }?.first ?: choices[0].first
        current = colorFor(this.name)
    }
}

/** The PC's token rules (Theme.Tokens): hover is lighter, the text on the accent and the container are deep tints of it. */
object AccentTokens {
    fun onAccent(c: Color) = lerp(c, Color(0xFF020506), .9f)
    fun container(c: Color) = lerp(c, Color(0xFF0E161F), .85f)
    fun onContainer(c: Color) = lerp(c, Color.White, .75f)
    fun hover(c: Color) = lerp(c, Color.White, .35f)
    fun shade(c: Color, amount: Float) = lerp(c, Color.Black, amount)
}

// The PC app's palette (HostServer/App.xaml): the chosen accent with a deep tint for text on it,
// deep navy-charcoal surfaces in clear steps (page < card < raised), and the PC's text greys.
private fun colorsFor(accent: Color) = darkColorScheme(
    primary = accent,
    onPrimary = AccentTokens.onAccent(accent),
    primaryContainer = AccentTokens.container(accent),
    onPrimaryContainer = AccentTokens.onContainer(accent),
    secondary = Color(0xFFAAB5C3),
    // Selected segments, chips and switches use these: keep them in the accent family, not the purple default.
    secondaryContainer = AccentTokens.container(accent),
    onSecondaryContainer = AccentTokens.onContainer(accent),
    tertiary = accent,
    tertiaryContainer = AccentTokens.container(accent),
    onTertiaryContainer = AccentTokens.onContainer(accent),
    surfaceContainer = Color(0xFF141E29),
    surfaceContainerHigh = Color(0xFF1F2B38),
    surfaceContainerHighest = Color(0xFF263546),
    background = Color(0xFF080C12),
    onBackground = Color(0xFFF3F6F9),
    surface = Color(0xFF141E29),
    onSurface = Color(0xFFF3F6F9),
    surfaceVariant = Color(0xFF1F2B38),
    onSurfaceVariant = Color(0xFFAAB5C3),
    outline = Color(0xFF36485C),
    outlineVariant = Color(0xFF253445),
    scrim = Color(0xFF030506),
    error = Color(0xFFFF8FA6),
)

private val OmniDeckShapes = Shapes(
    small = androidx.compose.foundation.shape.RoundedCornerShape(10.dp),
    medium = androidx.compose.foundation.shape.RoundedCornerShape(16.dp),
    large = androidx.compose.foundation.shape.RoundedCornerShape(24.dp),
)

@Composable
fun OmniDeckTheme(backdrop: Boolean = true, content: @Composable () -> Unit) {
    OmniDeckAccent.load(LocalContext.current)
    MaterialTheme(
        colorScheme = colorsFor(OmniDeckAccent.current),
        shapes = OmniDeckShapes,
    ) {
        Surface(
            modifier = Modifier.fillMaxSize(),
            color = MaterialTheme.colorScheme.background,
            contentColor = MaterialTheme.colorScheme.onBackground,
        ) {
            Box(Modifier.fillMaxSize()) {
                if (backdrop) OmniDeckBackdrop(Modifier.fillMaxSize())
                content()
            }
        }
    }
}

/**
 * The PC app's living background: a soft accent glow from the top, a dot grid that grows stronger toward the
 * bottom, two pools of light drifting along the bottom edge and slow waves rolling under them.
 */
@Composable
fun OmniDeckBackdrop(modifier: Modifier = Modifier) {
    val accent = MaterialTheme.colorScheme.primary
    val dots = MaterialTheme.colorScheme.onBackground
    val time by rememberInfiniteTransition(label = "backdrop").animateFloat(
        0f, (2 * PI).toFloat(), infiniteRepeatable(tween(24_000, easing = LinearEasing)), label = "backdropTime",
    )
    Canvas(modifier) {
        val w = size.width
        val h = size.height
        // Glow from the top.
        drawRect(Brush.radialGradient(listOf(accent.copy(alpha = .07f), Color.Transparent), Offset(w * .18f, 0f), minOf(w, h) * 1.1f))
        drawRect(Brush.radialGradient(listOf(accent.copy(alpha = .04f), Color.Transparent), Offset(w * .9f, h * .08f), minOf(w, h) * .9f))

        // Dot grid, faint at the top and clearer toward the bottom.
        val step = 22.dp.toPx()
        val r = 1.dp.toPx()
        var y = step / 2
        while (y < h) {
            val a = .02f + .07f * (y / h) * (y / h)
            var x = step / 2
            while (x < w) {
                drawCircle(dots.copy(alpha = a), r, Offset(x, y))
                x += step
            }
            y += step
        }

        // Two pools of light drifting along the bottom.
        val ax = w * (.3f + .14f * sin(time))
        val bx = w * (.72f + .12f * sin(time * 2 + 1.3f))
        drawRect(Brush.radialGradient(listOf(accent.copy(alpha = .11f), Color.Transparent), Offset(ax, h * 1.02f), minOf(w, h) * .8f))
        drawRect(Brush.radialGradient(listOf(accent.copy(alpha = .07f), Color.Transparent), Offset(bx, h * .95f), minOf(w, h) * .65f))

        // Slow waves under the pools.
        val stroke = Stroke(1.2.dp.toPx())
        for (i in 0 until 3) {
            val base = h * (.8f + i * .06f)
            val amp = h * (.018f + i * .006f)
            val phase = time * (if (i % 2 == 0) 1f else -1f) + i * 1.7f
            val path = Path()
            var px = 0f
            path.moveTo(0f, base + amp * sin(phase))
            while (px <= w) {
                path.lineTo(px, base + amp * sin(px / w * 2 * PI.toFloat() * 1.4f + phase))
                px += 12f
            }
            drawPath(path, accent.copy(alpha = .09f - i * .02f), style = stroke)
        }
    }
}
