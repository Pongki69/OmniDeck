package com.remotegamestreamer.client

import android.view.View
import androidx.compose.animation.Crossfade
import androidx.compose.animation.animateContentSize
import androidx.compose.animation.core.tween
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Slider
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.draw.clip
import androidx.compose.foundation.border
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import com.remotegamestreamer.client.input.HudLayout

/** One control in the Actions list. [destination] is HudLayout.MAIN, HudLayout.HIDDEN or a folder id. */
data class ControlRow(val id: String, val name: String, val destination: String, val canUseFolders: Boolean, val canHide: Boolean = true)

data class FolderInfo(val id: String, val name: String, val count: Int, val autoCollapse: Boolean, val deletable: Boolean,
    /** HudLayout.OPEN_*: which way the folder opens. */
    val openDirection: Int = HudLayout.OPEN_AUTO)

data class LayoutEditorUiState(
    val landscape: Boolean,
    val gameScreen: Boolean,
    val showTools: Boolean,
    val collapsed: Boolean,
    val tab: String,
    val controls: List<ControlRow>,
    val folders: List<FolderInfo>,
    val activeFolder: String?,
    val canCreateFolder: Boolean,
    val selectedControl: String?,
    val selectedControlName: String?,
    val presets: List<String>,
    val selectedPreset: Int,
    /** The user's own presets (after the built-in ones in [presets]). */
    val savedPresets: List<String> = emptyList(),
    val displayScale: Int,
    val stretchToFill: Boolean,
    val label: String,
    val scale: Float,
    val opacity: Int,
    val colorIndex: Int,
    val shapeIndex: Int,
    val iconIndex: Int,
    val inputOptions: List<String>,
    val selectedInput: Int,
    val inputDescription: String,
    val mappedOutput: String,
    val touchDragCamera: Boolean,
    val hasChanges: Boolean,
)

data class LayoutEditorActions(
    val onTab: (String) -> Unit,
    val onScene: (Boolean) -> Unit,
    val onTools: (Boolean) -> Unit,
    val onCollapse: () -> Unit,
    val onSave: () -> Unit,
    val onDiscard: () -> Unit,
    val onPreset: (Int) -> Unit,
    val onSavePreset: () -> Unit,
    val onDeletePreset: (String) -> Unit = {},
    val onSelectControl: (String) -> Unit = {},
    val onDestination: (controlId: String, destination: String) -> Unit,
    val onCreateFolder: () -> Unit,
    val onSelectFolder: (String?) -> Unit,
    val onRenameFolder: (String) -> Unit,
    val onChooseFolderControls: (String) -> Unit,
    val onDeleteFolder: (String) -> Unit,
    val onAutoCollapse: (String, Boolean) -> Unit,
    val onOpenDirection: (String, Int) -> Unit = { _, _ -> },
    /** Overwrites the saved preset in use with the layout being edited. */
    val onUpdatePreset: (String) -> Unit = {},
    val onLabel: (String) -> Unit,
    val onScale: (Float) -> Unit,
    val onOpacity: (Int) -> Unit,
    val onColor: (Int) -> Unit,
    val onShape: (Int) -> Unit,
    val onIcon: (Int) -> Unit,
    val onChooseImage: () -> Unit,
    val onClearImage: () -> Unit,
    val onHideAll: () -> Unit,
    val onShowAll: () -> Unit,
    val onReset: () -> Unit,
    val onInput: (Int) -> Unit,
    val onCameraMode: (Boolean) -> Unit,
    val onDisplayScale: (Int) -> Unit,
    val onStretch: () -> Unit,
)

/** In portrait, the editor panel takes this share of the screen height in both views. */
private const val PORTRAIT_PANEL_SHARE = .62f

val ICON_LABELS = listOf("Default label", "More menu", "HUD drawer", "Folder", "Hide HUD", "Gamepad", "Keyboard", "Back", "Camera", "Target", "Star", "Mouse", "Edit", "Xbox logo", "Sensitivity dial")

@Composable
fun LayoutEditorScreen(
    state: LayoutEditorUiState,
    actions: LayoutEditorActions,
    controllerPreview: View,
    gameHud: View,
) {
    // No fill here: the theme's backdrop (the same one as Settings) shows through.
    BoxWithConstraints(Modifier.fillMaxSize()) {
        val viewportWidth = maxWidth
        // One landscape panel width for both views, so switching views never moves or resizes it.
        val landscapePanelWidth = minOf(viewportWidth * .40f, 380.dp)
        val viewportHeight = maxHeight
        if (state.gameScreen) {
            Box(Modifier.fillMaxSize()) {
                AndroidView(factory = { gameHud }, modifier = Modifier.fillMaxSize())
                if (state.showTools && !state.collapsed) {
                    Box(
                        Modifier.fillMaxSize()
                            .background(MaterialTheme.colorScheme.scrim.copy(alpha = .55f))
                            .clickable { actions.onTools(false) },
                    )
                    val panelModifier = if (state.landscape) {
                        Modifier.align(Alignment.CenterStart).fillMaxHeight().width(landscapePanelWidth).padding(8.dp)
                    } else {
                        Modifier.align(Alignment.BottomCenter).fillMaxWidth().height(viewportHeight * PORTRAIT_PANEL_SHARE)
                    }
                    EditorPanel(state, actions, panelModifier, onClose = { actions.onTools(false) }, sheet = !state.landscape)
                } else {
                    MenuIconButton(
                        onClick = { if (state.showTools) actions.onCollapse() else actions.onTools(true) },
                        modifier = Modifier.align(Alignment.TopStart).padding(12.dp),
                        label = "Open layout tools",
                    )
                }
            }
        } else if (state.landscape) {
            Row(Modifier.fillMaxSize()) {
                if (!state.collapsed) EditorPanel(state, actions, Modifier.width(landscapePanelWidth).fillMaxHeight().padding(8.dp), onClose = actions.onCollapse)
                Box(Modifier.weight(1f).fillMaxHeight().padding(top = 8.dp, end = 8.dp, bottom = 8.dp)) {
                    AndroidView(
                        factory = { controllerPreview },
                        modifier = Modifier.fillMaxSize(),
                        update = { (it as? ControllerMappingPreview)?.bottomInsetPx = 0f },
                    )
                    if (state.collapsed) MenuIconButton(onClick = actions.onCollapse, modifier = Modifier.align(Alignment.TopStart).padding(8.dp))
                }
            }
        } else {
            // The controller background fills the whole screen, behind the panel too. The panel
            // has the same size and position as in Game screen view.
            val panelHeight = viewportHeight * PORTRAIT_PANEL_SHARE
            val insetPx = if (state.collapsed) 0f else with(LocalDensity.current) { panelHeight.toPx() }
            Box(Modifier.fillMaxSize()) {
                AndroidView(
                    factory = { controllerPreview },
                    modifier = Modifier.fillMaxSize(),
                    update = { (it as? ControllerMappingPreview)?.bottomInsetPx = insetPx },
                )
                if (state.collapsed) {
                    MenuIconButton(onClick = actions.onCollapse, modifier = Modifier.align(Alignment.TopStart).padding(14.dp))
                } else {
                    EditorPanel(state, actions, Modifier.align(Alignment.BottomCenter).fillMaxWidth().height(panelHeight), onClose = actions.onCollapse, sheet = true)
                }
            }
        }
    }
}

/**
 * The one editor panel used in both workspaces. Its header stays fixed while the content
 * scrolls: workspace switch and close button, then four icon tabs. In portrait it is a bottom
 * sheet (rounded top, a grab handle, flush with the screen edges); in landscape a side card.
 */
@Composable
private fun EditorPanel(state: LayoutEditorUiState, actions: LayoutEditorActions, modifier: Modifier, onClose: () -> Unit, sheet: Boolean = false, flat: Boolean = false) {
    // One card colour for the panel in every view, the same as the Xbox inputs card.
    Surface(
        modifier,
        color = if (flat) Color.Transparent else EditorPanelColor,
        shape = if (sheet) RoundedCornerShape(topStart = 28.dp, topEnd = 28.dp) else RoundedCornerShape(24.dp),
        border = if (flat) null else BorderStroke(1.dp, EditorPanelEdge),
        tonalElevation = 0.dp,
        shadowElevation = if (sheet) 16.dp else 0.dp,
    ) {
        Column(Modifier.fillMaxSize().padding(horizontal = if (sheet) 16.dp else 10.dp, vertical = 8.dp)) {
            if (sheet) {
                Box(Modifier.fillMaxWidth().padding(bottom = 6.dp), contentAlignment = Alignment.Center) {
                    Box(Modifier.size(width = 36.dp, height = 4.dp).clip(RoundedCornerShape(2.dp)).background(MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = .4f)))
                }
            }
            // A phone-style top bar: title and status, the view switch, and close.
            Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(start = 4.dp)) {
                Column(Modifier.weight(1f)) {
                    Text("Controller layout", style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text(
                        when {
                            state.hasChanges -> "Unsaved changes"
                            state.gameScreen -> "Game screen view"
                            else -> "Controller view"
                        },
                        style = MaterialTheme.typography.bodySmall,
                        color = if (state.hasChanges) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
                        maxLines = 1,
                    )
                }
                ViewSwitch(gameScreen = state.gameScreen, onSelect = actions.onScene)
                Spacer(Modifier.width(2.dp))
                CloseIconButton(onClick = onClose, label = "Close control layout panel")
            }
            Spacer(Modifier.height(4.dp))
            EditorTabBar(state.tab, actions.onTab, includeMapping = true)
            Crossfade(
                targetState = state.tab,
                modifier = Modifier.weight(1f).fillMaxWidth(),
                animationSpec = tween(170),
                label = "editorTabContent",
            ) { activeTab ->
                Column(
                    Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(vertical = 10.dp),
                    verticalArrangement = Arrangement.spacedBy(16.dp),
                ) {
                    when (activeTab) {
                        "Mapping" -> MappingEditor(state, actions)
                        "Style" -> StyleEditor(state, actions)
                        "Actions" -> ActionsEditor(state, actions)
                        else -> LayoutControls(state, actions)
                    }
                    Spacer(Modifier.height(4.dp))
                }
            }
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp), modifier = Modifier.padding(top = 6.dp, bottom = if (sheet) 6.dp else 0.dp)) {
                // Always a way out: Close when nothing changed, Discard (with a check) when something did.
                OutlinedButton(onClick = actions.onDiscard, modifier = Modifier.weight(1f).heightIn(min = 50.dp), shape = RoundedCornerShape(25.dp)) {
                    Text(if (state.hasChanges) "Discard" else "Close", maxLines = 1)
                }
                Button(onClick = actions.onSave, modifier = Modifier.weight(1.4f).heightIn(min = 50.dp), shape = RoundedCornerShape(25.dp)) {
                    Text("Save layout", maxLines = 1, fontWeight = FontWeight.SemiBold)
                }
            }
        }
    }
}

/**
 * Which preview to edit on: two round icon buttons (controller, game screen), the chosen one
 * tinted in the accent colour, like a phone app's view switch.
 */
@Composable
private fun ViewSwitch(gameScreen: Boolean, onSelect: (Boolean) -> Unit) {
    Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
        listOf(false, true).forEach { game ->
            val selected = game == gameScreen
            val tint = if (selected) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant
            Surface(
                onClick = { if (!selected) onSelect(game) },
                modifier = Modifier.size(44.dp).semantics { contentDescription = if (game) "Edit on the game screen" else "Edit on the controller" },
                shape = androidx.compose.foundation.shape.CircleShape,
                color = if (selected) MaterialTheme.colorScheme.primary.copy(alpha = .18f) else Color.Transparent,
            ) {
                Box(contentAlignment = Alignment.Center) {
                    Canvas(Modifier.size(22.dp)) {
                        val w = size.width
                        val sw = 1.8.dp.toPx()
                        val st = androidx.compose.ui.graphics.drawscope.Stroke(sw, cap = StrokeCap.Round, join = androidx.compose.ui.graphics.StrokeJoin.Round)
                        if (game) {
                            // A phone on its side showing a screen.
                            drawRoundRect(tint, Offset(w * .04f, w * .2f), androidx.compose.ui.geometry.Size(w * .92f, w * .6f), androidx.compose.ui.geometry.CornerRadius(w * .12f), style = st)
                            drawLine(tint, Offset(w * .86f, w * .42f), Offset(w * .86f, w * .58f), sw, StrokeCap.Round)
                            val play = androidx.compose.ui.graphics.Path().apply { moveTo(w * .42f, w * .38f); lineTo(w * .62f, w * .5f); lineTo(w * .42f, w * .62f); close() }
                            drawPath(play, tint)
                        } else {
                            // A gamepad.
                            val pad = androidx.compose.ui.graphics.Path().apply {
                                moveTo(w * .3f, w * .26f); lineTo(w * .7f, w * .26f)
                                cubicTo(w * .92f, w * .26f, w, w * .7f, w * .9f, w * .78f)
                                cubicTo(w * .8f, w * .86f, w * .7f, w * .66f, w * .62f, w * .62f)
                                lineTo(w * .38f, w * .62f)
                                cubicTo(w * .3f, w * .66f, w * .2f, w * .86f, w * .1f, w * .78f)
                                cubicTo(0f, w * .7f, w * .08f, w * .26f, w * .3f, w * .26f)
                                close()
                            }
                            drawPath(pad, tint, style = st)
                            drawLine(tint, Offset(w * .22f, w * .44f), Offset(w * .38f, w * .44f), sw, StrokeCap.Round)
                            drawLine(tint, Offset(w * .3f, w * .36f), Offset(w * .3f, w * .52f), sw, StrokeCap.Round)
                            drawCircle(tint, w * .045f, Offset(w * .66f, w * .4f))
                            drawCircle(tint, w * .045f, Offset(w * .75f, w * .5f))
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun LayoutControls(state: LayoutEditorUiState, actions: LayoutEditorActions) {
    if (state.gameScreen) {
        EditorGroup("Game screen") {
            EditorCaption("Resize the game area, then drag touch controls on the preview.")
            EditorSlider("Displayed game area", state.displayScale.toFloat(), 50f..100f, "${state.displayScale}%") { actions.onDisplayScale(it.toInt()) }
            ToggleRow("Fill the phone screen", "Stretch video to the display edges", state.stretchToFill) { actions.onStretch() }
        }
    }
    EditorGroup("Presets") {
        SheetChoiceRow("Layout preset", state.presets.map { it.removePrefix("Preset: ") }, state.selectedPreset, onSelect = actions.onPreset)
        val builtInCount = state.presets.size - state.savedPresets.size
        state.savedPresets.getOrNull(state.selectedPreset - builtInCount)?.let { inUse ->
            ActionRow(EditorGlyph.PRESET, "Update \"$inUse\"", "Save your changes into this preset") { actions.onUpdatePreset(inUse) }
        }
        ActionRow(EditorGlyph.ADD, "Save as a new preset", "Keep this layout to load again later", onClick = actions.onSavePreset)
    }
    if (state.savedPresets.isNotEmpty()) {
        EditorGroup("Your presets") {
            val builtIn = state.presets.size - state.savedPresets.size
            state.savedPresets.forEachIndexed { i, name ->
                val index = builtIn + i
                val current = index == state.selectedPreset
                ActionRow(
                    EditorGlyph.PRESET,
                    name.removePrefix("Preset: "),
                    if (current) "In use" else "Tap to load",
                    trailing = { TrashButton("Delete preset $name") { actions.onDeletePreset(name) } },
                ) { actions.onPreset(index) }
            }
        }
    }
}

/** A small bin icon button, in the error colour. */
@Composable
private fun TrashButton(label: String, onClick: () -> Unit) {
    val color = MaterialTheme.colorScheme.error
    Surface(onClick = onClick, modifier = Modifier.size(44.dp).semantics { contentDescription = label }, shape = RoundedCornerShape(12.dp), color = Color.Transparent) {
        Box(contentAlignment = Alignment.Center) {
            Canvas(Modifier.size(18.dp)) {
                val w = size.width
                val h = size.height
                val stroke = 1.8.dp.toPx()
                drawLine(color, Offset(w * .12f, h * .24f), Offset(w * .88f, h * .24f), stroke, StrokeCap.Round)
                drawLine(color, Offset(w * .38f, h * .1f), Offset(w * .62f, h * .1f), stroke, StrokeCap.Round)
                val body = androidx.compose.ui.graphics.Path().apply {
                    moveTo(w * .22f, h * .3f); lineTo(w * .28f, h * .92f); lineTo(w * .72f, h * .92f); lineTo(w * .78f, h * .3f)
                }
                drawPath(body, color, style = androidx.compose.ui.graphics.drawscope.Stroke(stroke, cap = StrokeCap.Round, join = androidx.compose.ui.graphics.StrokeJoin.Round))
                drawLine(color, Offset(w * .42f, h * .45f), Offset(w * .44f, h * .78f), stroke * .8f, StrokeCap.Round)
                drawLine(color, Offset(w * .58f, h * .45f), Offset(w * .56f, h * .78f), stroke * .8f, StrokeCap.Round)
            }
        }
    }
}

/** An eye (open = on screen, struck through = hidden), for quick show and hide. */
@Composable
private fun EyeButton(visible: Boolean, label: String, onClick: () -> Unit) {
    val color = if (visible) MaterialTheme.colorScheme.onSurface else MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = .6f)
    Surface(onClick = onClick, modifier = Modifier.size(44.dp).semantics { contentDescription = label }, shape = RoundedCornerShape(12.dp), color = Color.Transparent) {
        Box(contentAlignment = Alignment.Center) {
            Canvas(Modifier.size(20.dp)) {
                val w = size.width
                val h = size.height
                val stroke = 1.7.dp.toPx()
                val eye = androidx.compose.ui.graphics.Path().apply {
                    moveTo(w * .06f, h * .5f)
                    quadraticTo(w * .5f, h * .02f, w * .94f, h * .5f)
                    quadraticTo(w * .5f, h * .98f, w * .06f, h * .5f)
                    close()
                }
                drawPath(eye, color, style = androidx.compose.ui.graphics.drawscope.Stroke(stroke))
                drawCircle(color, w * .13f, Offset(w * .5f, h * .5f))
                if (!visible) drawLine(color, Offset(w * .14f, h * .88f), Offset(w * .86f, h * .12f), stroke, StrokeCap.Round)
            }
        }
    }
}

@Composable
private fun MappingEditor(state: LayoutEditorUiState, actions: LayoutEditorActions) {
    if (state.gameScreen) {
        EditorCaption("Tip: switch to Controller to pick an input on the controller picture.")
    }
    EditorGroup("Physical controller") {
        SheetChoiceRow("Input", state.inputOptions, state.selectedInput, onSelect = actions.onInput)
        InfoRow("How it behaves", state.inputDescription)
        InfoRow("Sent to the PC as", state.mappedOutput)
    }
    EditorGroup("Camera") {
        SheetChoiceRow("Right side of the screen", listOf("Touch drag", "Right joystick"), if (state.touchDragCamera) 0 else 1) { actions.onCameraMode(it == 0) }
        EditorCaption(
            if (state.touchDragCamera)
                "Swipes or the physical right stick move the camera. The on-screen right joystick stays hidden; press R3 to pause or resume physical-stick camera input."
            else
                "The on-screen right joystick is shown, and the physical right stick passes through as standard analog input.",
        )
    }
}

@Composable
private fun StyleEditor(state: LayoutEditorUiState, actions: LayoutEditorActions) {
    val hasSelection = state.selectedControl != null
    val artworkEnabled = hasSelection && state.selectedControl != "stick"
    EditorGroup("Selected control") {
        InfoRow(if (hasSelection) "Editing" else "Nothing selected", state.selectedControlName ?: "Tap a control on the preview to style it")
        OutlinedTextField(
            value = state.label,
            onValueChange = actions.onLabel,
            modifier = Modifier.fillMaxWidth(),
            enabled = artworkEnabled,
            label = { Text("Button text label") },
            singleLine = true,
            shape = RoundedCornerShape(14.dp),
        )
    }
    EditorGroup("Look") {
        EditorSlider("Size", state.scale, .5f..2f, "${(state.scale * 100).toInt()}%", enabled = hasSelection) { actions.onScale(it) }
        EditorSlider("Opacity", state.opacity.toFloat(), 10f..100f, "${state.opacity}%", enabled = hasSelection) { actions.onOpacity(it.toInt()) }
        SheetChoiceRow("Colour", listOf("White", "Sky blue", "Mint", "Amber", "Coral", "Violet"), state.colorIndex, enabled = hasSelection, onSelect = actions.onColor)
        SheetChoiceRow("Shape", listOf("Circle", "Square", "Rounded square"), state.shapeIndex, enabled = hasSelection, onSelect = actions.onShape)
        SheetChoiceRow("Icon", ICON_LABELS, state.iconIndex, enabled = hasSelection, onSelect = actions.onIcon)
    }
    EditorGroup("Custom artwork") {
        ActionRow(EditorGlyph.UPLOAD, "Upload image", "PNG, JPEG, WebP or a simple SVG", enabled = artworkEnabled, onClick = actions.onChooseImage)
        ActionRow(EditorGlyph.CLEAR, "Clear artwork", "Go back to the text label or icon", enabled = artworkEnabled, onClick = actions.onClearImage)
    }
}

private enum class ControlFilter(val label: String) { ALL("All"), MAIN("Main HUD"), FOLDERS("In folders"), HIDDEN("Hidden") }

@Composable
private fun ActionsEditor(state: LayoutEditorUiState, actions: LayoutEditorActions) {
    FolderManager(state, actions)
    ControlList(state, actions)
    EditorGroup("Whole layout") {
        ActionRow(EditorGlyph.SHOW, "Show all", "Put every control back on the HUD", onClick = actions.onShowAll)
        ActionRow(EditorGlyph.HIDE, "Hide all", "Asks before it runs", onClick = actions.onHideAll)
        ActionRow(EditorGlyph.RESET, "Reset to default", "Asks before it runs", destructive = true, onClick = actions.onReset)
    }
}

@Composable
private fun FolderManager(state: LayoutEditorUiState, actions: LayoutEditorActions) {
    EditorGroup("HUD folders") {
        EditorCaption("A folder is one button on the HUD that opens into the controls inside it. Drag the folder button on the preview to place it.")
        Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            state.folders.forEach { folder ->
                Pill("${folder.name} (${folder.count})", folder.id == state.activeFolder) {
                    actions.onSelectFolder(if (folder.id == state.activeFolder) null else folder.id)
                }
            }
            Pill("＋ New folder", selected = false, enabled = state.canCreateFolder, onClick = actions.onCreateFolder)
        }
    }
    val active = state.folders.firstOrNull { it.id == state.activeFolder } ?: return
    EditorGroup(active.name) {
        ToggleRow(
            "Close after a button is tapped",
            if (active.autoCollapse) "The folder closes as soon as you use one of its controls"
            else "The folder stays open until you tap its button or the screen outside it",
            active.autoCollapse,
        ) { actions.onAutoCollapse(active.id, it) }
        SheetChoiceRow(
            "Opens",
            listOf("Away from the edges", "Up", "Down", "Left", "Right"),
            active.openDirection.coerceIn(HudLayout.OPEN_AUTO, HudLayout.OPEN_RIGHT),
        ) { actions.onOpenDirection(active.id, it) }
        EditorCaption("On the preview, tap the folder button to open or close it, as in a game.")
        ActionRow(
            EditorGlyph.CHECKLIST, "Choose controls",
            if (active.count == 0) "Empty. Pick what goes inside." else "${active.count} control${if (active.count == 1) "" else "s"} inside",
        ) { actions.onChooseFolderControls(active.id) }
        ActionRow(EditorGlyph.RENAME, "Rename", null) { actions.onRenameFolder(active.id) }
        // What's inside, each with a quick way back out to the main HUD.
        val inside = state.controls.filter { it.destination == active.id }
        if (inside.isNotEmpty()) {
            Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                inside.forEach { row ->
                    Pill("${row.name}  ✕", selected = false) { actions.onDestination(row.id, HudLayout.MAIN) }
                }
            }
            EditorCaption("Tap one to move it back to the main HUD.")
        }
        if (active.deletable) {
            ActionRow(
                EditorGlyph.DELETE, "Delete folder",
                if (active.count == 0) "Nothing is inside it." else "Its controls go back to the main HUD. No controls are deleted.",
                destructive = true, chevron = false,
            ) { actions.onDeleteFolder(active.id) }
        }
    }
}

@Composable
private fun ControlList(state: LayoutEditorUiState, actions: LayoutEditorActions) {
    var filter by rememberSaveable { mutableStateOf(ControlFilter.ALL) }
    var query by rememberSaveable { mutableStateOf("") }
    val folderNames = state.folders.associate { it.id to it.name }
    fun matches(row: ControlRow, f: ControlFilter) = when (f) {
        ControlFilter.ALL -> true
        ControlFilter.MAIN -> row.destination == HudLayout.MAIN
        ControlFilter.HIDDEN -> row.destination == HudLayout.HIDDEN
        ControlFilter.FOLDERS -> row.destination != HudLayout.MAIN && row.destination != HudLayout.HIDDEN
    }
    EditorGroup("On-screen controls") {
        Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            ControlFilter.entries.forEach { f ->
                Pill("${f.label} ${state.controls.count { matches(it, f) }}", f == filter) { filter = f }
            }
        }
        OutlinedTextField(
            value = query,
            onValueChange = { query = it },
            modifier = Modifier.fillMaxWidth(),
            singleLine = true,
            shape = RoundedCornerShape(24.dp),
            placeholder = { Text("Search controls") },
        )
        val rows = state.controls.filter { matches(it, filter) && (query.isBlank() || it.name.contains(query.trim(), ignoreCase = true)) }
        if (rows.isEmpty()) {
            Text(
                if (filter == ControlFilter.HIDDEN) "Nothing is hidden." else "No controls match.",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.padding(vertical = 8.dp),
            )
        }
        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            rows.forEach { row ->
                val selected = row.id == state.selectedControl
                val hidden = row.destination == HudLayout.HIDDEN
                val shape = RoundedCornerShape(14.dp)
                Row(
                    Modifier.fillMaxWidth().heightIn(min = 60.dp).clip(shape)
                        .background(if (selected) MaterialTheme.colorScheme.primary.copy(alpha = .14f) else Color.Transparent)
                        .then(if (selected) Modifier.border(1.dp, MaterialTheme.colorScheme.primary.copy(alpha = .5f), shape) else Modifier)
                        // Tap a row to select that control on the preview (then Style edits it).
                        .clickable(enabled = !hidden) { actions.onSelectControl(row.id) }
                        .padding(start = 10.dp, top = 8.dp, bottom = 8.dp, end = 4.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    ControlTile(row, hidden)
                    Column(Modifier.weight(1f).padding(start = 12.dp)) {
                        Text(
                            row.name, style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis,
                            color = when {
                                selected -> MaterialTheme.colorScheme.primary
                                hidden -> MaterialTheme.colorScheme.onSurfaceVariant
                                else -> MaterialTheme.colorScheme.onSurface
                            },
                        )
                        Text(
                            when (row.destination) {
                                HudLayout.MAIN -> "On the HUD"
                                HudLayout.HIDDEN -> "Hidden"
                                else -> "In ${folderNames[row.destination] ?: "a folder"}"
                            },
                            style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1,
                        )
                    }
                    if (row.canHide) {
                        EyeButton(!hidden, if (hidden) "Show ${row.name}" else "Hide ${row.name}") {
                            actions.onDestination(row.id, if (hidden) HudLayout.MAIN else HudLayout.HIDDEN)
                        }
                    }
                    if (row.destination == HudLayout.HIDDEN && filter == ControlFilter.HIDDEN) {
                        TextButton(onClick = { actions.onDestination(row.id, HudLayout.MAIN) }, modifier = Modifier.heightIn(min = 44.dp)) { Text("Restore") }
                    } else {
                        DestinationPicker(row, state.folders, folderNames) { actions.onDestination(row.id, it) }
                    }
                }
            }
        }
    }
}

/** Tile colours, picked from the control's id so each keeps its own (as PCs do on the connect screen). */
private val TilePalettes = listOf(
    Color(0xFF1F6F8B) to Color(0xFF0E2236),
    Color(0xFF6A3FA0) to Color(0xFF1A1236),
    Color(0xFFB0476B) to Color(0xFF331028),
    Color(0xFF2E8B6A) to Color(0xFF0E2A26),
    Color(0xFFC07A2C) to Color(0xFF34200E),
    Color(0xFF3456C8) to Color(0xFF0F1838),
)

/** A control's tile: a short label (A, LB, ▲…) on its own colours, faded while it's hidden. */
@Composable
private fun ControlTile(row: ControlRow, hidden: Boolean) {
    val (light, dark) = TilePalettes[Math.floorMod(row.id.hashCode(), TilePalettes.size)]
    val short = row.name.trim().let { n ->
        val first = n.split(' ', '/').firstOrNull().orEmpty()
        if (first.length <= 3) first else first.take(2)
    }
    Box(
        Modifier.size(40.dp).graphicsLayer { alpha = if (hidden) .4f else 1f }.clip(RoundedCornerShape(11.dp))
            .background(Brush.linearGradient(listOf(light, dark))),
        contentAlignment = Alignment.Center,
    ) { Text(short, color = Color.White, fontSize = 13.sp, fontWeight = FontWeight.Bold, maxLines = 1) }
}

@OptIn(androidx.compose.material3.ExperimentalMaterial3Api::class)
@Composable
private fun DestinationPicker(row: ControlRow, folders: List<FolderInfo>, folderNames: Map<String, String>, onPick: (String) -> Unit) {
    var open by remember { mutableStateOf(false) }
    val current = when (row.destination) {
        HudLayout.MAIN -> "Main HUD"
        HudLayout.HIDDEN -> "Hidden"
        else -> folderNames[row.destination] ?: "Folder"
    }
    Surface(
        onClick = { open = true },
        modifier = Modifier.heightIn(min = 40.dp).widthIn(min = 88.dp, max = 140.dp).semantics { contentDescription = "Where ${row.name} goes: $current" },
        shape = RoundedCornerShape(20.dp),
        color = if (row.destination == HudLayout.HIDDEN) MaterialTheme.colorScheme.surfaceVariant.copy(alpha = .4f) else MaterialTheme.colorScheme.surfaceVariant,
    ) {
        Row(Modifier.padding(start = 12.dp, end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(
                current,
                modifier = Modifier.weight(1f, fill = false),
                fontSize = 13.sp,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                color = if (row.destination == HudLayout.HIDDEN) MaterialTheme.colorScheme.onSurfaceVariant else MaterialTheme.colorScheme.onSurface,
            )
            Spacer(Modifier.width(4.dp))
            Box(Modifier.graphicsLayer { rotationZ = 90f }) { RowChevron() }
        }
    }
    if (open) {
        val choices = buildList {
            add(HudLayout.MAIN to "Main HUD")
            if (row.canUseFolders) folders.forEach { add(it.id to "Folder · ${it.name}") }
            add(HudLayout.HIDDEN to "Hidden")
        }
        androidx.compose.material3.ModalBottomSheet(onDismissRequest = { open = false }, containerColor = MaterialTheme.colorScheme.surface) {
            Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(start = 8.dp, end = 8.dp, bottom = 24.dp)) {
                Text(row.name, style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(start = 16.dp))
                Text("Where this control goes", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(start = 16.dp, bottom = 8.dp))
                choices.forEach { (id, label) ->
                    val pick = { open = false; if (id != row.destination) onPick(id) }
                    Row(
                        Modifier.fillMaxWidth().heightIn(min = 56.dp).clip(RoundedCornerShape(14.dp)).clickable(onClick = pick).padding(horizontal = 8.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        androidx.compose.material3.RadioButton(selected = id == row.destination, onClick = pick)
                        Text(label, style = MaterialTheme.typography.bodyLarge, modifier = Modifier.padding(start = 8.dp),
                            fontWeight = if (id == row.destination) FontWeight.SemiBold else FontWeight.Normal)
                    }
                }
            }
        }
    }
}

@Composable
private fun Pill(label: String, selected: Boolean, enabled: Boolean = true, onClick: () -> Unit) {
    Surface(
        onClick = onClick,
        enabled = enabled,
        modifier = Modifier.heightIn(min = 36.dp),
        shape = RoundedCornerShape(18.dp),
        color = if (selected) MaterialTheme.colorScheme.primary.copy(alpha = .2f) else MaterialTheme.colorScheme.surface,
        border = BorderStroke(1.dp, if (selected) MaterialTheme.colorScheme.primary.copy(alpha = .6f) else MaterialTheme.colorScheme.outlineVariant.copy(alpha = .5f)),
    ) {
        Box(Modifier.padding(horizontal = 12.dp), contentAlignment = Alignment.Center) {
            Text(
                label,
                fontSize = 13.sp,
                maxLines = 1,
                color = when {
                    !enabled -> MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = .4f)
                    selected -> MaterialTheme.colorScheme.primary
                    else -> MaterialTheme.colorScheme.onSurface
                },
            )
        }
    }
}

@Composable
private fun ToggleRow(title: String, subtitle: String, checked: Boolean, onChange: (Boolean) -> Unit) {
    Row(Modifier.fillMaxWidth().clickable { onChange(!checked) }.padding(vertical = 2.dp), verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f)) {
            Text(title, style = MaterialTheme.typography.bodyMedium)
            Text(subtitle, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        Switch(checked = checked, onCheckedChange = onChange)
    }
}

@Composable
private fun MenuIconButton(onClick: () -> Unit, modifier: Modifier = Modifier, label: String = "Open control layout panel") {
    Surface(
        modifier = modifier.size(44.dp).semantics { contentDescription = label },
        onClick = onClick,
        shape = RoundedCornerShape(14.dp),
        color = MaterialTheme.colorScheme.surface.copy(alpha = .38f),
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant.copy(alpha = .3f)),
        tonalElevation = 0.dp,
    ) {
        Box(contentAlignment = Alignment.Center) {
            val iconColor = MaterialTheme.colorScheme.onSurface.copy(alpha = .88f)
            Canvas(Modifier.size(18.dp)) {
                val stroke = 1.9.dp.toPx()
                val left = size.width * .14f
                val right = size.width * .86f
                listOf(.28f, .5f, .72f).forEach { y ->
                    drawLine(iconColor, Offset(left, size.height * y), Offset(right, size.height * y), stroke, cap = StrokeCap.Round)
                }
            }
        }
    }
}

@Composable
private fun CloseIconButton(onClick: () -> Unit, label: String = "Close editor panel") {
    Surface(
        modifier = Modifier.size(44.dp).semantics { contentDescription = label },
        onClick = onClick,
        shape = RoundedCornerShape(12.dp),
        color = Color.Transparent,
    ) {
        Box(contentAlignment = Alignment.Center) {
            val iconColor = MaterialTheme.colorScheme.onSurface
            Canvas(Modifier.size(16.dp)) {
                val inset = size.minDimension * .2f
                val stroke = 1.8.dp.toPx()
                drawLine(iconColor, Offset(inset, inset), Offset(size.width - inset, size.height - inset), stroke, cap = StrokeCap.Round)
                drawLine(iconColor, Offset(size.width - inset, inset), Offset(inset, size.height - inset), stroke, cap = StrokeCap.Round)
            }
        }
    }
}

@Composable
private fun EditorSlider(label: String, value: Float, range: ClosedFloatingPointRange<Float>, valueLabel: String, enabled: Boolean = true, onChange: (Float) -> Unit) {
    Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
            Text(label, style = MaterialTheme.typography.bodyLarge)
            Text(valueLabel, style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.primary)
        }
        Slider(value = value.coerceIn(range.start, range.endInclusive), onValueChange = onChange, valueRange = range, enabled = enabled)
    }
}
