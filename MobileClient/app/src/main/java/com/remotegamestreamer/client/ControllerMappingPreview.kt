package com.remotegamestreamer.client

import android.animation.ValueAnimator
import android.view.animation.DecelerateInterpolator
import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.RadialGradient
import android.graphics.RectF
import android.graphics.Shader
import android.graphics.LinearGradient
import android.view.HapticFeedbackConstants
import android.view.MotionEvent
import android.view.SoundEffectConstants
import android.view.VelocityTracker
import android.view.View
import android.view.ViewConfiguration
import android.view.animation.AccelerateDecelerateInterpolator
import androidx.compose.ui.graphics.toArgb
import kotlin.math.min

/** The chosen accent at [alpha] (0–255). */
private fun accentAlpha(alpha: Int): Int = Color.argb(alpha.coerceIn(0, 255), Color.red(AppUi.accent), Color.green(AppUi.accent), Color.blue(AppUi.accent))

/** The accent mixed [amount] of the way toward [toward] (black by default), at [alpha]: its deeper shades. */
private fun tint(alpha: Int, amount: Float, toward: Int = Color.BLACK): Int {
    val a = AppUi.accent
    fun mix(x: Int, y: Int) = (x + (y - x) * amount).toInt().coerceIn(0, 255)
    return Color.argb(alpha.coerceIn(0, 255), mix(Color.red(a), Color.red(toward)), mix(Color.green(a), Color.green(toward)), mix(Color.blue(a), Color.blue(toward)))
}

/** Controller artwork with a touch-selectable cylindrical Xbox input wheel. */
class ControllerMappingPreview(
    context: Context,
    private val inputs: List<String>,
    private var selectedInput: String?,
    private val onInputSelected: (String?) -> Unit,
) : View(context) {
    private data class Callout(val input: String, val label: String, val x: Float, val y: Float)

    private val bitmap: Bitmap? = runCatching {
        context.assets.open("images/xbox_controller_mapping.png").use(BitmapFactory::decodeStream)
    }.getOrNull()
    private val topBitmap: Bitmap? = runCatching {
        context.assets.open("images/xbox_controller_top_view.png").use(BitmapFactory::decodeStream)
    }.getOrNull()
    private val density = resources.displayMetrics.density
    private val calls = listOf(
        Callout("Left trigger", "LT  Left trigger", .24f, .095f),
        Callout("Left bumper", "LB  Left bumper", .245f, .135f),
        Callout("Left stick", "Left stick", .239f, .337f),
        Callout("Left stick click", "L3  Left stick click", .239f, .337f),
        Callout("View", "View", .433f, .35f),
        Callout("D-pad Up", "D-pad  ↑", .367f, .52f),
        Callout("D-pad Left", "D-pad  ←", .315f, .58f),
        Callout("D-pad Right", "D-pad  →", .418f, .58f),
        Callout("D-pad Down", "D-pad  ↓", .367f, .64f),
        Callout("Right trigger", "RT  Right trigger", .76f, .095f),
        Callout("Right bumper", "RB  Right bumper", .755f, .135f),
        Callout("Guide", "Xbox Guide", .50f, .235f),
        Callout("Y", "Y  Button", .765f, .24f),
        Callout("X", "X  Button", .695f, .335f),
        Callout("Menu", "Menu", .568f, .35f),
        Callout("B", "B  Button", .832f, .345f),
        Callout("A", "A  Button", .765f, .45f),
        Callout("Right stick", "Right stick", .63f, .56f),
        Callout("Right stick click", "R3  Right stick click", .63f, .56f),
    )
    private val text = Paint(Paint.ANTI_ALIAS_FLAG).apply { textSize = 12f * density; color = Color.WHITE }
    private val focusFill = Paint(Paint.ANTI_ALIAS_FLAG)
    private val focusRing = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeWidth = 2.5f * density
        color = AppUi.accent
    }
    private val card = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = Color.argb(184, 34, 43, 53) }
    private val selectedCard = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = tint(204, .62f) }
    private val cardOutline = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeWidth = density
        color = Color.argb(125, 132, 158, 178)
    }
    private val selectedOutline = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeWidth = density
        color = accentAlpha(220)
    }
    private val wheelBody = Paint(Paint.ANTI_ALIAS_FLAG)
    private val wheelEdge = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeWidth = density
        color = tint(142, .62f)
    }
    private val wheelItem = Paint(Paint.ANTI_ALIAS_FLAG)
    private val wheelFade = Paint()
    private val wheelTitle = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = Color.rgb(243, 246, 249)
        typeface = android.graphics.Typeface.create(android.graphics.Typeface.DEFAULT, android.graphics.Typeface.BOLD)
    }
    private val wheelGlow = Paint(Paint.ANTI_ALIAS_FLAG)
    private val wheelLabel = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = Color.rgb(230, 238, 246)
        textSize = 12f * density
    }
    private val controllerPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply { isFilterBitmap = true }
    private val topControllerPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply { isFilterBitmap = true }
    private val imageBounds = RectF()
    private val rowRects = HashMap<String, RectF>()
    private var dragLastY = 0f
    private var dragDownY = 0f
    private var dragMoved = false
    private var dragging = false
    /** Wheel position in items. Whole numbers sit an item in the centre; it is not wrapped. */
    private var wheelPos = calls.indexOfFirst { it.input == selectedInput }.coerceAtLeast(0).toFloat()
    private var wheelStep = 1f
    private var wheelAnimator: ValueAnimator? = null
    private var velocityTracker: VelocityTracker? = null
    private var lastTickIndex = Math.round(wheelPos)

    init {
        UiSounds.prepare(context) // loaded before the first tick
    }
    private var lastTickTime = 0L
    private val touchSlop = ViewConfiguration.get(context).scaledTouchSlop
    private val lightPaint = Paint(Paint.ANTI_ALIAS_FLAG)
    /** True while the wheel is dragged or coasting: the picture highlight follows it continuously. */
    private var liveTracking = false
    private var liveInput: String? = null
    private val shownInput: String? get() = if (liveTracking) liveInput else selectedInput

    /**
     * Height at the bottom covered by the editor panel. The background still fills the whole
     * view behind it, but the controller and wheel are laid out above it.
     */
    var bottomInsetPx = 0f
        set(value) {
            if (field != value) { field = value; invalidate() }
        }
    private val contentHeight: Float get() = (height - bottomInsetPx).coerceAtLeast(height * .25f)
    /** Portrait: the panel sits below, leaving a short, wide strip for the controller and wheel. */
    private val narrow: Boolean get() = bottomInsetPx > 0f
    private var pillAnimator: ValueAnimator? = null
    private var pillExpansion = 1f
    private var highlightAnimator: ValueAnimator? = null
    private var highlightX = calls.firstOrNull { it.input == selectedInput }?.x ?: .63f
    private var highlightY = calls.firstOrNull { it.input == selectedInput }?.y ?: .56f
    private var topHighlightX = topControllerPoint(selectedInput.orEmpty())?.first ?: .245f
    private var topHighlightY = topControllerPoint(selectedInput.orEmpty())?.second ?: .218f
    private var viewModeAnimator: ValueAnimator? = null
    private var topViewProgress = 0f
    private var topViewTarget = false

    fun selectInput(input: String) {
        if (input != selectedInput) {
            animateHighlight(input)
            animatePill()
        }
        selectedInput = input
        animateControllerView(input)
        if (!dragging && wheelAnimator?.isRunning != true) animateWheelTo(calls.indexOfFirst { it.input == input })
        invalidate()
    }

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        rowRects.clear()
        // Narrow (portrait): the wheel needs a bigger share of the width so its names fit.
        val imageArea = if (narrow) RectF(width * .02f, contentHeight * .1f, width * .56f, contentHeight * .92f)
            else RectF(width * .015f, contentHeight * .19f, width * .66f, contentHeight * .83f)
        // No page fill: the view is transparent, so the app's own background (glow, dots and
        // waves, the same as Settings) shows behind the controller and wheel.
        bitmap?.let { source ->
            val scale = min(imageArea.width() / source.width, imageArea.height() / source.height)
            val w = source.width * scale
            val h = source.height * scale
            imageBounds.set(imageArea.centerX() - w / 2, imageArea.centerY() - h / 2,
                imageArea.centerX() + w / 2, imageArea.centerY() + h / 2)
            drawStudioLighting(canvas)
            controllerPaint.alpha = ((1f - topViewProgress) * 255).toInt()
            canvas.drawBitmap(source, null, imageBounds, controllerPaint)
        }
        if (topViewProgress < 1f) drawSelectedHighlight(canvas, 1f - topViewProgress)
        if (topViewProgress > 0f) drawTopControllerView(canvas, topViewProgress)

        drawWheel(canvas)
    }

    /**
     * Product-shot lighting: a soft cool key light from above and behind the controller, and a
     * faint contact shadow under it. Kept low in brightness so the controller stays the brightest
     * thing on screen.
     */
    private fun drawStudioLighting(canvas: Canvas) {
        if (imageBounds.isEmpty) return
        val cx = imageBounds.centerX()
        val lightY = imageBounds.top + imageBounds.height() * .38f
        val radius = imageBounds.width() * .78f
        lightPaint.shader = RadialGradient(cx, lightY, radius,
            intArrayOf(tint(96, .6f), tint(40, .7f), Color.TRANSPARENT),
            floatArrayOf(0f, .55f, 1f), Shader.TileMode.CLAMP)
        canvas.drawCircle(cx, lightY, radius, lightPaint)

        // A thin rim of light along the top edge, as if from a light behind the controller.
        val rimY = imageBounds.top + imageBounds.height() * .16f
        lightPaint.shader = RadialGradient(cx, rimY, imageBounds.width() * .42f,
            intArrayOf(accentAlpha(56), Color.TRANSPARENT), null, Shader.TileMode.CLAMP)
        canvas.save()
        canvas.scale(1f, .32f, cx, rimY)
        canvas.drawCircle(cx, rimY, imageBounds.width() * .42f, lightPaint)
        canvas.restore()

        // Contact shadow: grounds the controller instead of leaving it floating.
        val shadowY = imageBounds.bottom - imageBounds.height() * .04f
        lightPaint.shader = RadialGradient(cx, shadowY, imageBounds.width() * .36f,
            intArrayOf(Color.argb(150, 0, 0, 0), Color.TRANSPARENT), null, Shader.TileMode.CLAMP)
        canvas.save()
        canvas.scale(1f, .16f, cx, shadowY)
        canvas.drawCircle(cx, shadowY, imageBounds.width() * .36f, lightPaint)
        canvas.restore()
        lightPaint.shader = null
    }

    private fun drawWheel(canvas: Canvas) {
        if (calls.isEmpty()) return
        val panel = if (narrow) RectF(width * .575f, contentHeight * .05f, width * .975f, contentHeight * .97f)
            else RectF(width * .68f, contentHeight * .045f, width * .99f, contentHeight * .955f)
        wheelBody.color = CARD_COLOR
        canvas.drawRoundRect(panel, 24f * density, 24f * density, wheelBody)
        wheelEdge.color = OUTLINE_COLOR
        canvas.drawRoundRect(panel, 24f * density, 24f * density, wheelEdge)
        // Header: title, and how to use it underneath, like the editor panel's top bar.
        val pad = 16f * density
        wheelTitle.textSize = 15f * density
        canvas.drawText("Xbox inputs", panel.left + pad, panel.top + 26f * density, wheelTitle)
        wheelLabel.textSize = 11f * density
        wheelLabel.color = Color.rgb(170, 181, 195)
        canvas.drawText("Drag to rotate, tap to pick", panel.left + pad, panel.top + 43f * density, wheelLabel)
        val headerBottom = panel.top + 54f * density
        val wheelContent = RectF(panel.left + 1f, headerBottom, panel.right - 1f, panel.bottom - 12f * density)
        val centerY = wheelContent.centerY()
        val step = wheelContent.height() * .135f
        wheelStep = step.coerceAtLeast(1f)
        val clipSave = canvas.save()
        canvas.clipRect(wheelContent)
        val spinning = dragging || wheelAnimator?.isRunning == true
        val base = kotlin.math.floor(wheelPos).toInt()
        // Far items first, so the centred one draws on top.
        val visible = (base - 4..base + 4).filter { kotlin.math.abs(it - wheelPos) <= 3.6f }
            .sortedByDescending { kotlin.math.abs(it - wheelPos) }
        for (i in visible) {
            val item = calls[Math.floorMod(i, calls.size)]
            val offset = i - wheelPos
            val depth = kotlin.math.abs(offset)
            // How centred this item is: 1 in the middle, fading to 0 one row away.
            val focus = if (selectedInput != null || spinning) (1f - depth).coerceIn(0f, 1f) else 0f
            val depthScale = 1f - depth * .095f
            val scale = depthScale * (1f + .085f * pillExpansion * focus)
            val centerX = panel.centerX() + kotlin.math.sin(offset * .43f) * panel.width() * .055f
            val cy = centerY + offset * step
            val itemWidth = panel.width() * .82f * scale
            val itemHeight = step * (.82f + (.04f + .055f * pillExpansion) * focus) * depthScale
            val rect = RectF(centerX - itemWidth / 2f, cy - itemHeight / 2f,
                centerX + itemWidth / 2f, cy + itemHeight / 2f)
            val visibleRect = RectF(rect)
            if (visibleRect.intersect(wheelContent)) rowRects[item.input] = visibleRect
            val alpha = (220 - depth * 38).toInt().coerceAtLeast(90)
            // Solid fill and a crisp outline for the centred item, no glow.
            wheelItem.color = blend(Color.argb(alpha, 31, 43, 56), AccentTokens.container(OmniDeckAccent.current).toArgb(), focus)
            canvas.drawRoundRect(rect, itemHeight * .5f, itemHeight * .5f, wheelItem)
            wheelEdge.color = blend(tint(alpha / 2, .62f), accentAlpha(245), focus)
            canvas.drawRoundRect(rect, itemHeight * .5f, itemHeight * .5f, wheelEdge)
            // The same badges as the PC's wheel: face buttons round in their Xbox colours, the rest dark chips.
            val badgeRight = drawPcBadge(canvas, item.input, rect.left + 10f * density * scale, cy, scale, alpha)
            wheelLabel.color = blend(Color.argb(alpha, 225, 233, 240), Color.WHITE, focus)
            wheelLabel.textSize = (12f + focus) * density * scale
            val baseline = cy - (wheelLabel.ascent() + wheelLabel.descent()) / 2f
            val textLeft = badgeRight + 8f * density * scale
            canvas.drawText(fitText(withoutBadgeCode(item.label), rect.right - 10f * density * scale - textLeft), textLeft, baseline, wheelLabel)
        }
        // Soft fades where the list meets the header and the bottom edge.
        val fade = 26f * density
        wheelFade.shader = LinearGradient(0f, wheelContent.top, 0f, wheelContent.top + fade, CARD_COLOR, Color.TRANSPARENT, Shader.TileMode.CLAMP)
        canvas.drawRect(wheelContent.left, wheelContent.top, wheelContent.right, wheelContent.top + fade, wheelFade)
        wheelFade.shader = LinearGradient(0f, wheelContent.bottom - fade, 0f, wheelContent.bottom, Color.TRANSPARENT, CARD_COLOR, Shader.TileMode.CLAMP)
        canvas.drawRect(wheelContent.left, wheelContent.bottom - fade, wheelContent.right, wheelContent.bottom, wheelFade)
        wheelFade.shader = null
        canvas.restoreToCount(clipSave)
    }

    /**
     * The name without a leading short code ("R3 Right stick click" -> "Right stick click"):
     * the badge beside it already shows that code.
     */
    private fun withoutBadgeCode(label: String): String {
        val first = label.substringBefore(' ', "")
        val rest = label.substringAfter(' ', "").trim()
        val isCode = first.length in 1..3 && first.all { it.isUpperCase() || it.isDigit() }
        return if (isCode && rest.isNotEmpty()) rest else label
    }

    /** [text] cut with an ellipsis so it fits [maxWidth] in the wheel's label paint. */
    private fun fitText(text: String, maxWidth: Float): String {
        if (maxWidth <= 0f) return ""
        if (wheelLabel.measureText(text) <= maxWidth) return text
        val room = maxWidth - wheelLabel.measureText("…")
        if (room <= 0f) return ""
        val count = wheelLabel.breakText(text, true, room, null)
        return text.take(count).trimEnd() + "…"
    }

    private fun blend(from: Int, to: Int, t: Float): Int {
        fun mix(a: Int, b: Int) = (a + (b - a) * t).toInt()
        return Color.argb(mix(Color.alpha(from), Color.alpha(to)), mix(Color.red(from), Color.red(to)),
            mix(Color.green(from), Color.green(to)), mix(Color.blue(from), Color.blue(to)))
    }

    private fun drawSelectedHighlight(canvas: Canvas, opacity: Float) {
        val selected = calls.firstOrNull { it.input == shownInput } ?: return
        val cx = imageBounds.left + imageBounds.width() * highlightX
        val cy = imageBounds.top + imageBounds.height() * highlightY
        val scale = min(imageBounds.width(), imageBounds.height())
        val radius = when {
            selected.input.endsWith("stick click") -> scale * .05f
            selected.input.contains("stick", ignoreCase = true) -> scale * .09f
            selected.input.contains("D-pad", ignoreCase = true) -> scale * .052f
            selected.input in setOf("Y", "X", "B", "A") -> scale * .047f
            selected.input == "Left trigger" || selected.input == "Right trigger" -> scale * .052f
            selected.input == "Left bumper" || selected.input == "Right bumper" -> scale * .055f
            else -> scale * .038f
        }
        focusFill.shader = RadialGradient(cx, cy, radius * 1.9f,
            intArrayOf(accentAlpha(115), accentAlpha(50), Color.TRANSPARENT),
            floatArrayOf(0f, .55f, 1f), Shader.TileMode.CLAMP)
        focusFill.alpha = (255 * opacity).toInt()
        canvas.drawCircle(cx, cy, radius * 1.9f, focusFill)
        focusFill.shader = null
        focusRing.alpha = (220 * opacity).toInt()
        val shoulder = selected.input.contains("trigger", ignoreCase = true) || selected.input.contains("bumper", ignoreCase = true)
        val rect = when (selected.input) {
            "Left bumper", "Right bumper" -> RectF(cx - imageBounds.width() * .105f, cy - imageBounds.height() * .058f,
                cx + imageBounds.width() * .105f, cy + imageBounds.height() * .058f)
            "Left trigger", "Right trigger" -> RectF(cx - imageBounds.width() * .061f, cy - imageBounds.height() * .053f,
                cx + imageBounds.width() * .061f, cy + imageBounds.height() * .053f)
            else -> RectF(cx - radius, cy - radius, cx + radius, cy + radius)
        }
        if (shoulder) {
            canvas.drawRoundRect(rect, radius * .5f, radius * .5f, focusRing)
        } else {
            canvas.drawCircle(cx, cy, radius, focusRing)
        }
    }

    /** Fades to a shoulder-edge view when a bumper or trigger is selected. */
    private fun drawTopControllerView(canvas: Canvas, opacity: Float) {
        val source = topBitmap ?: return
        val save = canvas.save()
        canvas.scale(1f, .88f + .12f * opacity, imageBounds.centerX(), imageBounds.centerY())
        topControllerPaint.alpha = (255 * opacity).toInt()
        canvas.drawBitmap(source, null, imageBounds, topControllerPaint)
        val selectedPoint = topControllerPoint(shownInput.orEmpty())
        if (selectedPoint != null) {
            val cx = imageBounds.left + imageBounds.width() * topHighlightX
            val cy = imageBounds.top + imageBounds.height() * topHighlightY
            val isBumper = shownInput?.contains("bumper", ignoreCase = true) == true
            val rx = imageBounds.width() * if (isBumper) .108f else .072f
            val ry = imageBounds.height() * if (isBumper) .058f else .092f
            focusFill.alpha = (255 * opacity).toInt()
            focusFill.shader = RadialGradient(cx, cy, rx * 1.6f,
                intArrayOf(accentAlpha(140), accentAlpha(45), Color.TRANSPARENT),
                floatArrayOf(0f, .55f, 1f), Shader.TileMode.CLAMP)
            canvas.drawCircle(cx, cy, rx * 1.6f, focusFill)
            focusFill.shader = null
            focusRing.alpha = (235 * opacity).toInt()
            canvas.drawRoundRect(RectF(cx - rx, cy - ry, cx + rx, cy + ry), ry * .45f, ry * .45f, focusRing)
        }
        canvas.restoreToCount(save)
    }

    private fun animateControllerView(input: String) {
        val wantsTopView = input == "Left trigger" || input == "Left bumper" ||
            input == "Right trigger" || input == "Right bumper"
        if (wantsTopView == topViewTarget) return
        topViewTarget = wantsTopView
        viewModeAnimator?.cancel()
        val target = if (wantsTopView) 1f else 0f
        viewModeAnimator = ValueAnimator.ofFloat(topViewProgress, target).apply {
            duration = 500L
            interpolator = DecelerateInterpolator(1.45f)
            addUpdateListener { topViewProgress = it.animatedValue as Float; invalidate() }
            start()
        }
    }

    private val badgeFill = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.FILL }
    private val badgeRim = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE }
    private val badgeText = Paint(Paint.ANTI_ALIAS_FLAG).apply { typeface = android.graphics.Typeface.DEFAULT_BOLD; textAlign = Paint.Align.CENTER }
    private val badgeIcon = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeCap = Paint.Cap.ROUND; strokeJoin = Paint.Join.ROUND }

    /**
     * The PC wheel's badge for [input] (HostServer ControllerMap.Icon and PadGlyphs.Chip), drawn from [left],
     * centred on [cy]. Returns the badge's right edge.
     */
    private fun drawPcBadge(canvas: Canvas, input: String, left: Float, cy: Float, scale: Float, alpha: Int): Float {
        val u = density * scale
        val h = 22f * u
        val face = when (input) { "A" -> Color.rgb(0x5D, 0xC2, 0x1E); "B" -> Color.rgb(0xE8, 0x3B, 0x3B); "X" -> Color.rgb(0x2B, 0x8A, 0xF0); "Y" -> Color.rgb(0xF5, 0xC2, 0x18); else -> null }
        val a = (alpha + 35).coerceAtMost(255)
        fun withAlpha(c: Int, al: Int) = Color.argb(al, Color.red(c), Color.green(c), Color.blue(c))
        if (face != null) {
            // Lit from above like the real buttons.
            val light = Color.rgb(minOf(255, Color.red(face) + 40), minOf(255, Color.green(face) + 40), minOf(255, Color.blue(face) + 40))
            badgeFill.shader = LinearGradient(0f, cy - h / 2, 0f, cy + h / 2, withAlpha(light, a), withAlpha(face, a), Shader.TileMode.CLAMP)
            canvas.drawCircle(left + h / 2, cy, h / 2, badgeFill)
            badgeFill.shader = null
            badgeRim.color = Color.argb(0x55, 0, 0, 0)
            badgeRim.strokeWidth = u
            canvas.drawCircle(left + h / 2, cy, h / 2 - u / 2, badgeRim)
            badgeText.textSize = 11f * u
            badgeText.color = if (input == "Y") Color.argb(a, 0x2A, 0x1E, 0x00) else Color.argb(a, 255, 255, 255)
            canvas.drawText(input, left + h / 2, cy - (badgeText.ascent() + badgeText.descent()) / 2f, badgeText)
            return left + h
        }
        val label = when {
            input.contains("trigger") -> if (input.startsWith("Left")) "LT" else "RT"
            input.contains("bumper") -> if (input.startsWith("Left")) "LB" else "RB"
            input.endsWith("stick click") -> if (input.startsWith("Left")) "L3" else "R3"
            input.contains("stick") -> if (input.startsWith("Left")) "LS" else "RS"
            else -> null
        }
        badgeText.textSize = 9.5f * u
        val w = if (label != null) maxOf(h, badgeText.measureText(label) + 12f * u) else h
        val r = RectF(left, cy - h / 2, left + w, cy + h / 2)
        badgeFill.color = Color.argb(a, 0x1F, 0x2B, 0x38) // CardRaised
        canvas.drawRoundRect(r, h / 2, h / 2, badgeFill)
        badgeRim.color = Color.argb(a, 0x36, 0x48, 0x5C) // RimStrong
        badgeRim.strokeWidth = u
        canvas.drawRoundRect(RectF(r.left + u / 2, r.top + u / 2, r.right - u / 2, r.bottom - u / 2), h / 2, h / 2, badgeRim)
        val ink = Color.argb(a, 0xD5, 0xDC, 0xE5) // TabText
        val cx = r.centerX()
        if (label != null) {
            badgeText.color = ink
            canvas.drawText(label, cx, cy - (badgeText.ascent() + badgeText.descent()) / 2f, badgeText)
            return r.right
        }
        // Symbols drawn as shapes (the PC uses ✛ ⧉ ≡ ⊗, which not every phone font has).
        badgeIcon.color = ink
        badgeIcon.strokeWidth = 1.5f * u
        val s = 4.5f * u
        when {
            input.startsWith("D-pad") -> {
                badgeIcon.strokeWidth = 2.2f * u
                canvas.drawLine(cx - s, cy, cx + s, cy, badgeIcon)
                canvas.drawLine(cx, cy - s, cx, cy + s, badgeIcon)
            }
            input == "View" -> {
                badgeIcon.strokeWidth = 1.2f * u
                canvas.drawRect(cx - s, cy - s * .2f, cx + s * .25f, cy + s * .85f, badgeIcon)
                canvas.drawRect(cx - s * .25f, cy - s * .85f, cx + s, cy + s * .2f, badgeIcon)
            }
            input == "Menu" -> listOf(-.6f, 0f, .6f).forEach { canvas.drawLine(cx - s * .9f, cy + it * s, cx + s * .9f, cy + it * s, badgeIcon) }
            else -> { // Xbox Guide
                badgeIcon.strokeWidth = 1.3f * u
                canvas.drawCircle(cx, cy, s * 1.05f, badgeIcon)
                canvas.drawLine(cx - s * .55f, cy - s * .55f, cx + s * .55f, cy + s * .55f, badgeIcon)
                canvas.drawLine(cx + s * .55f, cy - s * .55f, cx - s * .55f, cy + s * .55f, badgeIcon)
            }
        }
        return r.right
    }

    override fun onTouchEvent(event: MotionEvent): Boolean {
        if (calls.isEmpty()) return true
        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                wheelAnimator?.cancel() // a touch catches a spinning wheel
                velocityTracker?.recycle()
                velocityTracker = VelocityTracker.obtain().apply { addMovement(event) }
                dragLastY = event.y
                dragDownY = event.y
                dragMoved = false
                dragging = false
                return true
            }
            MotionEvent.ACTION_MOVE -> {
                velocityTracker?.addMovement(event)
                if (!dragMoved && kotlin.math.abs(event.y - dragDownY) > touchSlop) {
                    dragMoved = true
                    dragging = true
                    liveTracking = true
                    dragLastY = event.y
                }
                if (dragging) {
                    wheelPos -= (event.y - dragLastY) / wheelStep
                    dragLastY = event.y
                    tickIfCrossed()
                    trackLive()
                    invalidate()
                }
                return true
            }
            MotionEvent.ACTION_UP -> {
                velocityTracker?.addMovement(event)
                if (dragMoved) {
                    velocityTracker?.computeCurrentVelocity(1000)
                    fling(-(velocityTracker?.yVelocity ?: 0f) / wheelStep)
                } else {
                    liveTracking = false
                    val wheelInput = rowRects.entries.firstOrNull { it.value.contains(event.x, event.y) }?.key
                    val input = wheelInput ?: findControllerInput(event.x, event.y)?.let { hit ->
                        // A stick and its click share a spot: tapping the selected one again switches between them.
                        val twin = if (hit.endsWith(" click")) hit.removeSuffix(" click") else "$hit click"
                        if (twin in inputs && (shownInput == hit || shownInput == twin)) (if (shownInput == hit) twin else hit) else hit
                    }
                    if (input != null && input in inputs) select(input) else clearSelection()
                }
                dragging = false
                velocityTracker?.recycle()
                velocityTracker = null
                performClick()
                return true
            }
            MotionEvent.ACTION_CANCEL -> {
                dragging = false
                velocityTracker?.recycle()
                velocityTracker = null
                fling(0f)
                return true
            }
        }
        return true
    }

    /**
     * Lets the wheel coast after release and slow down under friction, then come to rest exactly
     * on an item. [itemsPerSecond] is the release speed.
     */
    private fun fling(itemsPerSecond: Float) {
        val speed = itemsPerSecond.coerceIn(-MAX_SPIN_ITEMS_PER_SECOND, MAX_SPIN_ITEMS_PER_SECOND)
        val start = wheelPos
        val target = Math.round(start + speed * FRICTION_SECONDS).toFloat()
        val distance = target - start
        // Exponential slowdown, scaled so its starting speed matches the release speed.
        val curve = 1f - kotlin.math.exp(-FRICTION_CURVE)
        val durationMs = if (kotlin.math.abs(speed) < .5f || distance * speed <= 0f) SETTLE_MS
        else (distance * FRICTION_CURVE / (speed * curve) * 1000f).toLong().coerceIn(SETTLE_MS, MAX_SPIN_MS)
        wheelAnimator?.cancel()
        wheelAnimator = ValueAnimator.ofFloat(0f, 1f).apply {
            duration = durationMs
            interpolator = android.animation.TimeInterpolator { t -> (1f - kotlin.math.exp(-FRICTION_CURVE * t)) / curve }
            liveTracking = true
            addUpdateListener {
                wheelPos = start + distance * (it.animatedValue as Float)
                tickIfCrossed()
                trackLive()
                invalidate()
            }
            addListener(object : android.animation.AnimatorListenerAdapter() {
                private var cancelled = false
                override fun onAnimationCancel(animation: android.animation.Animator) { cancelled = true }
                override fun onAnimationEnd(animation: android.animation.Animator) {
                    if (cancelled) return
                    wheelPos = target
                    trackLive()
                    liveTracking = false
                    select(calls[Math.floorMod(target.toInt(), calls.size)].input, animateWheel = false)
                }
            })
            start()
        }
    }

    /**
     * Moves the picture highlight in step with the wheel: between two inputs it sits between
     * their positions on the controller, so it glides rather than jumping.
     */
    private fun trackLive() {
        if (calls.isEmpty()) return
        val base = kotlin.math.floor(wheelPos).toInt()
        val t = wheelPos - base
        val a = calls[Math.floorMod(base, calls.size)]
        val b = calls[Math.floorMod(base + 1, calls.size)]
        highlightAnimator?.cancel()
        highlightX = a.x + (b.x - a.x) * t
        highlightY = a.y + (b.y - a.y) * t
        val topA = topControllerPoint(a.input)
        val topB = topControllerPoint(b.input)
        if (topA != null && topB != null) {
            topHighlightX = topA.first + (topB.first - topA.first) * t
            topHighlightY = topA.second + (topB.second - topA.second) * t
        } else (if (t < .5f) topA ?: topB else topB ?: topA)?.let {
            topHighlightX = it.first
            topHighlightY = it.second
        }
        val nearest = calls[Math.floorMod(Math.round(wheelPos), calls.size)].input
        if (nearest != liveInput) {
            liveInput = nearest
            animateControllerView(nearest) // flips to the shoulder view for triggers and bumpers
        }
    }

    /** A soft tick each time an item passes the centre, like a detented scroll wheel. */
    private fun tickIfCrossed() {
        val index = Math.round(wheelPos)
        if (index == lastTickIndex) return
        val goingUp = index < lastTickIndex
        lastTickIndex = index
        val now = android.os.SystemClock.uptimeMillis()
        if (now - lastTickTime >= MIN_TICK_GAP_MS) {
            lastTickTime = now
            performHapticFeedback(HapticFeedbackConstants.CLOCK_TICK)
            // Heard as well as felt: a little higher turning up, lower turning down, like the PC app.
            UiSounds.play(context, if (goingUp) UiSounds.Cue.TICK_UP else UiSounds.Cue.TICK_DOWN)
        }
    }

    private fun animateWheelTo(index: Int) {
        if (index < 0 || calls.isEmpty()) return
        val current = Math.round(wheelPos)
        var delta = index - Math.floorMod(current, calls.size)
        if (delta > calls.size / 2) delta -= calls.size
        if (delta < -calls.size / 2) delta += calls.size
        val start = wheelPos
        val target = (current + delta).toFloat()
        if (start == target) return
        wheelAnimator?.cancel()
        wheelAnimator = ValueAnimator.ofFloat(start, target).apply {
            duration = SETTLE_MS + 40L * kotlin.math.abs(delta).coerceAtMost(6)
            interpolator = DecelerateInterpolator(1.5f)
            addUpdateListener { wheelPos = it.animatedValue as Float; tickIfCrossed(); invalidate() }
            start()
        }
    }

    private fun findControllerInput(x: Float, y: Float): String? {
        if (!imageBounds.contains(x, y) || imageBounds.isEmpty) return null
        val unit = min(imageBounds.width(), imageBounds.height())
        if (topViewProgress >= .5f) {
            val topInputs = listOf(
                "Left bumper" to (.245f to .218f), "Right bumper" to (.755f to .218f),
                "Left trigger" to (.245f to .10f), "Right trigger" to (.755f to .10f),
            )
            return topInputs.mapNotNull { (input, point) ->
                val dx = (x - (imageBounds.left + imageBounds.width() * point.first)) / unit
                val dy = (y - (imageBounds.top + imageBounds.height() * point.second)) / unit
                val radius = if (input.contains("bumper")) .12f else .09f
                input to ((dx * dx + dy * dy) / (radius * radius))
            }.filter { it.second <= 1f }.minByOrNull { it.second }?.first
        }
        return calls.asSequence().map { item ->
            val cx = imageBounds.left + imageBounds.width() * item.x
            val cy = imageBounds.top + imageBounds.height() * item.y
            val dx = (x - cx) / unit
            val dy = (y - cy) / unit
            val hitRadius = when {
                item.input.contains("trigger", ignoreCase = true) || item.input.contains("bumper", ignoreCase = true) -> .060f
                item.input.contains("stick", ignoreCase = true) || item.input == "L3" || item.input == "R3" -> .070f
                item.input.contains("D-pad", ignoreCase = true) -> .035f
                item.input in setOf("A", "B", "X", "Y") -> .036f
                else -> .045f
            }
            item to (dx * dx + dy * dy) / (hitRadius * hitRadius)
        }.filter { it.second <= 1f }
            .minByOrNull { it.second }
            ?.first?.input
    }

    private fun select(input: String, animateWheel: Boolean = true) {
        val newIndex = calls.indexOfFirst { it.input == input }
        if (newIndex < 0) return
        val changed = input != selectedInput
        if (changed && animateWheel) UiSounds.play(context, UiSounds.Cue.SELECT)
        if (changed) {
            animateHighlight(input)
            animateControllerView(input)
        }
        selectedInput = input
        onInputSelected(input)
        pillAnimator?.cancel()
        pillExpansion = .25f
        pillAnimator = ValueAnimator.ofFloat(.25f, 1f).apply {
            duration = 260L
            interpolator = DecelerateInterpolator(1.6f)
            addUpdateListener { pillExpansion = it.animatedValue as Float; invalidate() }
            start()
        }
        if (animateWheel) animateWheelTo(newIndex)
        invalidate()
    }

    private fun clearSelection() {
        if (selectedInput == null) return
        selectedInput = null
        animateControllerView("")
        pillAnimator?.cancel()
        pillExpansion = 1f
        onInputSelected(null)
        invalidate()
    }

    private fun animatePill() {
        pillAnimator?.cancel()
        pillExpansion = .25f
        pillAnimator = ValueAnimator.ofFloat(pillExpansion, 1f).apply {
            duration = 260L
            interpolator = DecelerateInterpolator(1.6f)
            addUpdateListener { pillExpansion = it.animatedValue as Float; invalidate() }
            start()
        }
    }

    private fun animateHighlight(input: String) {
        val target = calls.firstOrNull { it.input == input } ?: return
        val topTarget = topControllerPoint(input)
        val startX = highlightX
        val startY = highlightY
        val startTopX = topHighlightX
        val startTopY = topHighlightY
        highlightAnimator?.cancel()
        highlightAnimator = ValueAnimator.ofFloat(0f, 1f).apply {
            duration = 260L
            interpolator = DecelerateInterpolator(1.5f)
            addUpdateListener {
                val t = it.animatedValue as Float
                highlightX = startX + (target.x - startX) * t
                highlightY = startY + (target.y - startY) * t
                if (topTarget != null) {
                    topHighlightX = startTopX + (topTarget.first - startTopX) * t
                    topHighlightY = startTopY + (topTarget.second - startTopY) * t
                }
                invalidate()
            }
            start()
        }
    }

    private fun topControllerPoint(input: String): Pair<Float, Float>? = when (input) {
        "Left bumper" -> .245f to .218f
        "Right bumper" -> .755f to .218f
        "Left trigger" -> .245f to .10f
        "Right trigger" -> .755f to .10f
        else -> null
    }

    override fun performClick(): Boolean {
        super.performClick()
        return true
    }

    private companion object {
        // Same levels as the app theme: page, card, outline.
        val PAGE_COLOR = Color.rgb(8, 12, 18)
        val CARD_COLOR = Color.rgb(0x10, 0x19, 0x22) // EditorPanelColor
        val OUTLINE_COLOR = Color.rgb(0x26, 0x38, 0x4A) // EditorPanelEdge

        /** How long the wheel keeps coasting; higher feels slipperier. */
        const val FRICTION_SECONDS = .32f
        const val FRICTION_CURVE = 4f
        const val MAX_SPIN_ITEMS_PER_SECOND = 45f
        const val SETTLE_MS = 220L
        const val MAX_SPIN_MS = 1_800L
        const val MIN_TICK_GAP_MS = 28L
    }
}
