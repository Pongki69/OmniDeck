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
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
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
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import com.remotegamestreamer.client.input.HudLayout

/** One control in the Actions list. [destination] is HudLayout.MAIN, HudLayout.HIDDEN or a folder id. */
data class ControlRow(val id: String, val name: String, val destination: String, val canUseFolders: Boolean)

data class FolderInfo(val id: String, val name: String, val count: Int, val autoCollapse: Boolean, val deletable: Boolean)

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
    val onDestination: (controlId: String, destination: String) -> Unit,
    val onCreateFolder: () -> Unit,
    val onSelectFolder: (String?) -> Unit,
    val onRenameFolder: (String) -> Unit,
    val onChooseFolderControls: (String) -> Unit,
    val onDeleteFolder: (String) -> Unit,
    val onAutoCollapse: (String, Boolean) -> Unit,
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
private const val PORTRAIT_PANEL_SHARE = .70f

val ICON_LABELS = listOf("Default label", "More menu", "HUD drawer", "Folder", "Hide HUD", "Gamepad", "Keyboard", "Back", "Camera", "Target", "Star", "Mouse", "Edit", "Xbox logo", "Sensitivity dial")

@Composable
fun LayoutEditorScreen(
    state: LayoutEditorUiState,
    actions: LayoutEditorActions,
    controllerPreview: View,
    gameHud: View,
) {
    BoxWithConstraints(
        Modifier.fillMaxSize().background(
            MaterialTheme.colorScheme.background,
        ),
    ) {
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
                        Modifier.align(Alignment.BottomCenter).fillMaxWidth().height(viewportHeight * PORTRAIT_PANEL_SHARE).padding(8.dp)
                    }
                    EditorPanel(state, actions, panelModifier, onClose = { actions.onTools(false) })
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
                    EditorPanel(state, actions, Modifier.align(Alignment.BottomCenter).fillMaxWidth().height(panelHeight).padding(8.dp), onClose = actions.onCollapse)
                }
            }
        }
    }
}

/**
 * The one editor panel used in both workspaces. Its two-row header stays fixed while the
 * content scrolls: workspace toggle and close button, then four equal-width tabs.
 */
@Composable
private fun EditorPanel(state: LayoutEditorUiState, actions: LayoutEditorActions, modifier: Modifier, onClose: () -> Unit) {
    Surface(modifier, color = MaterialTheme.colorScheme.surface, shape = MaterialTheme.shapes.large, tonalElevation = 4.dp) {
        Column(Modifier.fillMaxSize().padding(horizontal = 8.dp, vertical = 6.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                SegmentedToggle(
                    options = listOf("Controller", "Game screen"),
                    selected = if (state.gameScreen) 1 else 0,
                    onSelect = { actions.onScene(it == 1) },
                    modifier = Modifier.weight(1f),
                )
                Spacer(Modifier.width(4.dp))
                CloseIconButton(onClick = onClose, label = "Close control layout panel")
            }
            Spacer(Modifier.height(4.dp))
            EditorTabBar(state.tab, actions.onTab, includeMapping = true)
            HorizontalDivider(Modifier.padding(top = 4.dp), color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = .4f))
            Crossfade(
                targetState = state.tab,
                modifier = Modifier.weight(1f).fillMaxWidth(),
                animationSpec = tween(170),
                label = "editorTabContent",
            ) { activeTab ->
                Column(
                    Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 4.dp, vertical = 8.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp),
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
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.padding(top = 4.dp)) {
                // Always a way out: Close when nothing changed, Discard (with a check) when something did.
                OutlinedButton(onClick = actions.onDiscard, modifier = Modifier.weight(1f).heightIn(min = 44.dp)) {
                    Text(if (state.hasChanges) "Discard" else "Close", maxLines = 1)
                }
                Button(onClick = actions.onSave, modifier = Modifier.weight(1.4f).heightIn(min = 44.dp)) { Text("Save layout", maxLines = 1) }
            }
        }
    }
}

@Composable
private fun SegmentedToggle(options: List<String>, selected: Int, onSelect: (Int) -> Unit, modifier: Modifier = Modifier) {
    Row(
        modifier.background(MaterialTheme.colorScheme.surfaceVariant.copy(alpha = .6f), RoundedCornerShape(12.dp)).padding(3.dp),
        horizontalArrangement = Arrangement.spacedBy(3.dp),
    ) {
        options.forEachIndexed { index, label ->
            val isSelected = index == selected
            Surface(
                onClick = { onSelect(index) },
                modifier = Modifier.weight(1f).heightIn(min = 38.dp),
                shape = RoundedCornerShape(10.dp),
                color = if (isSelected) MaterialTheme.colorScheme.primary.copy(alpha = .22f) else Color.Transparent,
                border = if (isSelected) BorderStroke(1.dp, MaterialTheme.colorScheme.primary.copy(alpha = .5f)) else null,
            ) {
                Box(contentAlignment = Alignment.Center) {
                    Text(
                        label,
                        maxLines = 1,
                        fontSize = 13.sp,
                        fontWeight = if (isSelected) FontWeight.SemiBold else FontWeight.Medium,
                        color = if (isSelected) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            }
        }
    }
}

@Composable
private fun LayoutControls(state: LayoutEditorUiState, actions: LayoutEditorActions) {
    if (state.gameScreen) {
        EditorCard("GAME SCREEN") {
            Text("Resize the game area, then drag touch controls on the preview.", color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodySmall)
            EditorSlider("Displayed game area", state.displayScale.toFloat(), 50f..100f, "${state.displayScale}%") { actions.onDisplayScale(it.toInt()) }
            ToggleRow("Fill the phone screen", "Stretch video to the display edges", state.stretchToFill) { actions.onStretch() }
        }
    }
    EditorCard("PRESETS & CONFIGURATION") {
        EditorDropdown("Preset", state.presets, state.selectedPreset, actions.onPreset)
        OutlinedButton(onClick = actions.onSavePreset, modifier = Modifier.fillMaxWidth().heightIn(min = 44.dp)) { Text("＋  Save current layout as preset") }
    }
}

@Composable
private fun MappingEditor(state: LayoutEditorUiState, actions: LayoutEditorActions) {
    if (state.gameScreen) {
        Text("Tip: switch to Controller to pick an input on the controller picture.", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
    EditorCard("PHYSICAL CONTROLLER INPUT") {
        EditorDropdown("Input", state.inputOptions, state.selectedInput, actions.onInput)
        InfoPanel("BEHAVIOR PROFILE", state.inputDescription)
    }
    EditorCard("MAPPED XBOX OUTPUT") { InfoPanel("NATIVE XBOX MAPPING", state.mappedOutput) }
    EditorCard("RIGHT CAMERA CONTROL MODE") {
        Text(
            if (state.touchDragCamera)
                "Touch swipes or the physical right stick move the camera as relative input. The on-screen right joystick stays hidden; press R3 to pause or resume physical-stick camera input."
            else
                "The on-screen right joystick is shown, and the physical right stick passes through as standard analog input.",
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            style = MaterialTheme.typography.bodySmall,
        )
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            SelectButton("Touch drag", state.touchDragCamera, Modifier.weight(1f)) { actions.onCameraMode(true) }
            SelectButton("Right joystick", !state.touchDragCamera, Modifier.weight(1f)) { actions.onCameraMode(false) }
        }
    }
}

@Composable
private fun StyleEditor(state: LayoutEditorUiState, actions: LayoutEditorActions) {
    val hasSelection = state.selectedControl != null
    InfoPanel("EDITING APPEARANCE", state.selectedControlName ?: "Tap a control on the preview to style it")
    OutlinedTextField(
        value = state.label,
        onValueChange = actions.onLabel,
        modifier = Modifier.fillMaxWidth(),
        enabled = hasSelection && state.selectedControl != "stick",
        label = { Text("Button text label") },
        singleLine = true,
    )
    EditorSlider("Size", state.scale, .5f..2f, "${(state.scale * 100).toInt()}%", enabled = hasSelection) { actions.onScale(it) }
    EditorSlider("Button opacity", state.opacity.toFloat(), 10f..100f, "${state.opacity}%", enabled = hasSelection) { actions.onOpacity(it.toInt()) }
    EditorDropdown("Button color", listOf("White", "Sky blue", "Mint", "Amber", "Coral", "Violet"), state.colorIndex, actions.onColor)
    EditorDropdown("Button shape", listOf("Circle", "Square", "Rounded square"), state.shapeIndex, actions.onShape)
    EditorDropdown("Button icon", ICON_LABELS, state.iconIndex, actions.onIcon)
    EditorCard("CUSTOM ICON OR ARTWORK") {
        Text("Upload a PNG, JPEG, WebP, or simple SVG for the selected control.", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            val artworkEnabled = hasSelection && state.selectedControl != "stick"
            OutlinedButton(onClick = actions.onChooseImage, enabled = artworkEnabled, modifier = Modifier.weight(1f).heightIn(min = 44.dp)) { Text("Upload file") }
            OutlinedButton(onClick = actions.onClearImage, enabled = artworkEnabled, modifier = Modifier.weight(1f).heightIn(min = 44.dp)) { Text("Clear artwork") }
        }
    }
}

private enum class ControlFilter(val label: String) { ALL("All"), MAIN("Main HUD"), FOLDERS("In folders"), HIDDEN("Hidden") }

@Composable
private fun ActionsEditor(state: LayoutEditorUiState, actions: LayoutEditorActions) {
    FolderManager(state, actions)
    ControlList(state, actions)
    EditorCard("WHOLE LAYOUT") {
        Text("These change every control. Hide all and Reset ask before they run.", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedButton(onClick = actions.onShowAll, modifier = Modifier.weight(1f).heightIn(min = 44.dp)) { Text("Show all") }
            OutlinedButton(onClick = actions.onHideAll, modifier = Modifier.weight(1f).heightIn(min = 44.dp)) { Text("Hide all") }
        }
        OutlinedButton(onClick = actions.onReset, modifier = Modifier.fillMaxWidth().heightIn(min = 44.dp)) { Text("Reset layout to default") }
    }
}

@Composable
private fun FolderManager(state: LayoutEditorUiState, actions: LayoutEditorActions) {
    EditorCard("HUD FOLDERS") {
        Text(
            "A folder is one button on the HUD that opens into the controls inside it. Drag the folder button on the preview to place it.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            state.folders.forEach { folder ->
                Pill("${folder.name} (${folder.count})", folder.id == state.activeFolder) {
                    actions.onSelectFolder(if (folder.id == state.activeFolder) null else folder.id)
                }
            }
            Pill("＋ New folder", selected = false, enabled = state.canCreateFolder, onClick = actions.onCreateFolder)
        }
        val active = state.folders.firstOrNull { it.id == state.activeFolder }
        if (active != null) {
            Column(
                Modifier.fillMaxWidth().background(MaterialTheme.colorScheme.surface, RoundedCornerShape(12.dp)).padding(10.dp),
                verticalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                Text(active.name, style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold)
                Text(
                    if (active.count == 0) "Empty. Choose controls to put in it." else "${active.count} control${if (active.count == 1) "" else "s"} inside",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
                ToggleRow(
                    "Close after a button is tapped",
                    if (active.autoCollapse) "The folder closes as soon as you use one of its controls"
                    else "The folder stays open until you tap its button or the screen outside it",
                    active.autoCollapse,
                ) { actions.onAutoCollapse(active.id, it) }
                Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    OutlinedButton(onClick = { actions.onChooseFolderControls(active.id) }, modifier = Modifier.weight(1.3f).heightIn(min = 44.dp)) { Text("Choose controls", maxLines = 1) }
                    OutlinedButton(onClick = { actions.onRenameFolder(active.id) }, modifier = Modifier.weight(1f).heightIn(min = 44.dp)) { Text("Rename", maxLines = 1) }
                }
                if (active.deletable) {
                    TextButton(onClick = { actions.onDeleteFolder(active.id) }, modifier = Modifier.fillMaxWidth().heightIn(min = 44.dp)) {
                        Text("Delete folder · controls go back to the main HUD", color = MaterialTheme.colorScheme.error, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    }
                }
            }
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
    EditorCard("ON-SCREEN CONTROLS") {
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
        Column {
            rows.forEachIndexed { index, row ->
                if (index > 0) HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = .25f))
                Row(Modifier.fillMaxWidth().heightIn(min = 48.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text(row.name, modifier = Modifier.weight(1f), style = MaterialTheme.typography.bodyMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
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

@Composable
private fun DestinationPicker(row: ControlRow, folders: List<FolderInfo>, folderNames: Map<String, String>, onPick: (String) -> Unit) {
    var expanded by remember { mutableStateOf(false) }
    val current = when (row.destination) {
        HudLayout.MAIN -> "Main HUD"
        HudLayout.HIDDEN -> "Hidden"
        else -> "📁 ${folderNames[row.destination] ?: "Folder"}"
    }
    Box {
        Surface(
            onClick = { expanded = true },
            modifier = Modifier.heightIn(min = 40.dp).widthIn(min = 110.dp, max = 160.dp),
            shape = RoundedCornerShape(10.dp),
            color = if (row.destination == HudLayout.HIDDEN) MaterialTheme.colorScheme.surfaceVariant.copy(alpha = .4f) else MaterialTheme.colorScheme.surfaceVariant,
            border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant.copy(alpha = .5f)),
        ) {
            Row(Modifier.padding(horizontal = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                Text(
                    current,
                    modifier = Modifier.weight(1f, fill = false),
                    fontSize = 13.sp,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    color = if (row.destination == HudLayout.HIDDEN) MaterialTheme.colorScheme.onSurfaceVariant else MaterialTheme.colorScheme.onSurface,
                )
                Text("  ▾", fontSize = 12.sp, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
        DropdownMenu(expanded = expanded, onDismissRequest = { expanded = false }) {
            DropdownMenuItem(text = { Text("Main HUD") }, onClick = { expanded = false; onPick(HudLayout.MAIN) })
            if (row.canUseFolders) folders.forEach { folder ->
                DropdownMenuItem(text = { Text("📁 ${folder.name}") }, onClick = { expanded = false; onPick(folder.id) })
            }
            DropdownMenuItem(text = { Text("Hidden") }, onClick = { expanded = false; onPick(HudLayout.HIDDEN) })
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
private fun EditorCard(title: String, content: @Composable ColumnScope.() -> Unit) {
    Card(
        Modifier.fillMaxWidth().animateContentSize(animationSpec = tween(180)),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = .55f)),
        shape = MaterialTheme.shapes.medium,
    ) {
        Column(Modifier.fillMaxWidth().padding(12.dp), verticalArrangement = Arrangement.spacedBy(9.dp)) {
            Text(title, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.primary, letterSpacing = .7.sp, fontWeight = FontWeight.SemiBold)
            content()
        }
    }
}

@Composable
private fun InfoPanel(title: String, value: String) {
    Column(Modifier.fillMaxWidth().background(MaterialTheme.colorScheme.surface, RoundedCornerShape(12.dp)).padding(12.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Text(title, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.primary)
        Text(value, style = MaterialTheme.typography.bodyMedium)
    }
}

@Composable
private fun SelectButton(label: String, selected: Boolean, modifier: Modifier = Modifier, onClick: () -> Unit) {
    if (selected) Button(onClick = onClick, modifier = modifier.heightIn(min = 44.dp)) { Text(label, maxLines = 1) }
    else OutlinedButton(onClick = onClick, modifier = modifier.heightIn(min = 44.dp)) { Text(label, maxLines = 1) }
}

@Composable
private fun EditorDropdown(label: String, options: List<String>, selected: Int, onSelect: (Int) -> Unit) {
    var expanded by remember { mutableStateOf(false) }
    val index = selected.coerceIn(options.indices)
    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Text(label, style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.onSurfaceVariant)
        Box {
            OutlinedButton(onClick = { expanded = true }, modifier = Modifier.fillMaxWidth().heightIn(min = 44.dp)) {
                Text(options.getOrElse(index) { "Select" }, modifier = Modifier.weight(1f), maxLines = 1)
                Text("▾")
            }
            DropdownMenu(expanded = expanded, onDismissRequest = { expanded = false }) {
                options.forEachIndexed { i, option -> DropdownMenuItem(text = { Text(option) }, onClick = { expanded = false; onSelect(i) }) }
            }
        }
    }
}

@Composable
private fun EditorSlider(label: String, value: Float, range: ClosedFloatingPointRange<Float>, valueLabel: String, enabled: Boolean = true, onChange: (Float) -> Unit) {
    Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
            Text(label, style = MaterialTheme.typography.bodyMedium)
            Text(valueLabel, style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.primary)
        }
        Slider(value = value.coerceIn(range.start, range.endInclusive), onValueChange = onChange, valueRange = range, enabled = enabled)
    }
}
