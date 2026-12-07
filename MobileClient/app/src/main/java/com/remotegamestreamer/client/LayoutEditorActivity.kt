package com.remotegamestreamer.client

import android.app.AlertDialog
import android.content.Intent
import android.content.res.Configuration
import android.graphics.Color
import android.graphics.drawable.GradientDrawable
import android.net.Uri
import android.os.Bundle
import android.provider.OpenableColumns
import android.text.Editable
import android.text.TextWatcher
import android.view.Gravity
import android.view.SoundEffectConstants
import android.view.View
import android.view.ViewGroup
import android.widget.*
import androidx.activity.ComponentActivity
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.ComposeView
import androidx.compose.ui.platform.ViewCompositionStrategy
import com.remotegamestreamer.client.input.HudCatalog
import com.remotegamestreamer.client.input.HudLayout
import com.remotegamestreamer.client.input.HudPreviewScene
import com.remotegamestreamer.client.input.TouchHudOverlay
import java.io.ByteArrayOutputStream

/** Touch-first HUD editor with a live preview and a scrollable properties panel. */
class LayoutEditorActivity : ComponentActivity() {
    private lateinit var hud: TouchHudOverlay
    private lateinit var layoutModel: HudLayout
    private lateinit var controlsPicker: Spinner
    private lateinit var presetPicker: Spinner
    private lateinit var settings: AppSettings
    private lateinit var inspectorScroll: ScrollView
    private lateinit var editorPanel: LinearLayout
    private lateinit var controllerMappingBlock: LinearLayout
    private lateinit var touchControlsPanel: LinearLayout
    private lateinit var layoutTabContent: LinearLayout
    private lateinit var styleTabContent: LinearLayout
    private lateinit var actionsTabContent: LinearLayout
    private lateinit var workspaceBlock: LinearLayout
    private lateinit var editorTabBar: ComposeView
    private lateinit var inspectorToolbar: LinearLayout
    private lateinit var inspectorMenuButton: Button
    private lateinit var inspectorContainer: LinearLayout
    private lateinit var controllerInputPicker: Spinner
    private lateinit var controllerInputDescription: TextView
    private lateinit var controllerOutputLabel: TextView
    private lateinit var touchDragModeButton: Button
    private lateinit var rightStickModeButton: Button
    private lateinit var moreAnchorButton: Button
    private lateinit var visibilityButton: Button
    private lateinit var groupButton: Button
    private lateinit var labelInput: EditText
    private lateinit var sizeSlider: SeekBar
    private lateinit var opacitySlider: SeekBar
    private lateinit var colorPicker: Spinner
    private lateinit var shapePicker: Spinner
    private lateinit var iconPicker: Spinner
    private lateinit var styleEditingLabel: TextView
    private lateinit var controllerTab: Button
    private lateinit var screenTab: Button
    private lateinit var screenScaleBlock: LinearLayout
    private lateinit var screenScaleLabel: TextView
    private lateinit var screenSizeSlider: SeekBar
    private lateinit var screenFillButton: Button
    private lateinit var mappingPreview: ControllerMappingPreview
    private lateinit var editorComposeRoot: ComposeView
    private var toolbarScreenLabel: TextView? = null
    private var currentScene = HudPreviewScene.CONTROLLER
    private var showScreenTools = false
    private var showScreenControls = false
    private var inspectorCollapsed = false
    private var activeEditorTab by mutableStateOf("Layout")
    private var composeRevision by mutableIntStateOf(0)
    private var selectedPresetIndex = 0
    private var updatingFields = false
    private var selectedId: String? = null
    private var activeFolder: String? = null

    // What the layout looked like when the editor opened, so Discard can put it back.
    private lateinit var originalLayout: HudLayout
    private var originalDisplayScale = 100
    private var originalStretch = false
    private var originalTouchDrag = true
    private var liveSession = false
    private var pickingImage = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        OmniDeckAccent.load(this) // the accent chosen in Settings, for the views styled by AppUi
        settings = AppSettings(this)
        layoutModel = settings.layout
        originalLayout = settings.layout
        originalDisplayScale = settings.displayScalePercent
        originalStretch = settings.stretchToFill
        originalTouchDrag = settings.touchDragCamera
        liveSession = intent.getBooleanExtra(EXTRA_LIVE_SESSION, false)
        onBackPressedDispatcher.addCallback(this, object : androidx.activity.OnBackPressedCallback(true) {
            override fun handleOnBackPressed() = confirmLeave()
        })
        hud = TouchHudOverlay(this, layoutModel, settings.stickLocked,
            settings.cameraSensitivityPercent, settings.cameraSensitivityYPercent, editMode = true, drawControllerPreview = true)
        hud.setTouchDragCameraEnabled(settings.touchDragCamera)
        hud.setPreviewScreenScale(settings.displayScalePercent)
        hud.setPreviewStretchToFill(settings.stretchToFill)

        val panel = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(10), dp(4), dp(10), dp(6))
            setBackgroundColor(Color.rgb(23, 27, 35))
        }
        editorPanel = panel
        panel.addView(TextView(this).apply {
            text = "Control layout"
            textSize = 16f
            setTextColor(Color.WHITE)
        })
        panel.addView(TextView(this).apply {
            text = "Edit touch controls and presets."
            textSize = 11.5f
            setTextColor(Color.LTGRAY)
            setPadding(0, dp(2), 0, dp(2))
        })

        controllerTab = actionButton("Controller") {
            currentScene = HudPreviewScene.CONTROLLER
            showScreenTools = false
            inspectorCollapsed = false
            hud.setPreviewScene(currentScene)
            screenScaleBlock.visibility = View.GONE
            updateSceneTabs(currentScene)
            showEditor()
        }
        screenTab = actionButton("Game screen") {
            currentScene = HudPreviewScene.GAME_SCREEN
            showScreenTools = true
            hud.setPreviewScene(currentScene)
            screenScaleBlock.visibility = View.VISIBLE
            updateSceneTabs(currentScene)
            showEditor()
        }
        controllerMappingBlock = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(14), dp(12), dp(14), dp(14))
            AppUi.cardBackground(this, 16f)
        }
        controllerMappingBlock.addView(sectionLabel("Physical controller input"))
        controllerMappingBlock.addView(TextView(this).apply {
            text = "Choose a physical input to see its standard Xbox output. The right joystick sends both analog axes."
            textSize = 13f
            setTextColor(AppUi.textSecondary)
            setPadding(0, dp(2), 0, dp(10))
        })
        controllerInputPicker = Spinner(this).apply {
            adapter = AppUi.spinnerAdapter(this@LayoutEditorActivity, CONTROLLER_BINDINGS.map { it.input })
            AppUi.styleSpinner(this)
            onItemSelectedListener = object : AdapterView.OnItemSelectedListener {
                override fun onItemSelected(parent: AdapterView<*>?, view: View?, position: Int, id: Long) {
                    updateControllerMapping(position)
                    if (::mappingPreview.isInitialized) mappingPreview.selectInput(CONTROLLER_BINDINGS.getOrNull(position)?.input.orEmpty())
                }
                override fun onNothingSelected(parent: AdapterView<*>?) = Unit
            }
        }
        controllerMappingBlock.addView(controllerInputPicker, matchWidth())
        val mappingBehaviorCard = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(14), dp(4), dp(14), dp(4))
            AppUi.cardBackground(this, 14f)
        }
        mappingBehaviorCard.addView(sectionLabel("Behavior profile"))
        controllerInputDescription = TextView(this).apply {
            textSize = 14f
            setTextColor(AppUi.textPrimary)
            setPadding(0, 0, 0, dp(12))
        }
        mappingBehaviorCard.addView(controllerInputDescription)
        controllerMappingBlock.addView(mappingBehaviorCard, matchWidth())
        val mappingOutputCard = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(10), dp(2), dp(10), dp(8))
            AppUi.cardBackground(this, 14f)
        }
        mappingOutputCard.addView(sectionLabel("Mapped Xbox output"))
        controllerOutputLabel = TextView(this).apply {
            textSize = 15f
            setTextColor(AppUi.textPrimary)
            setPadding(dp(14), dp(12), dp(14), dp(12))
            background = GradientDrawable().apply {
                setColor(AppUi.elevatedSurface)
                cornerRadius = dp(12).toFloat()
                setStroke(dp(1), Color.rgb(54, 67, 84))
            }
        }
        mappingOutputCard.addView(controllerOutputLabel, matchWidth())
        mappingOutputCard.addView(TextView(this).apply {
            text = "Standard Xbox mapping · passed through while held"
            textSize = 12f
            setTextColor(AppUi.textSecondary)
            setPadding(0, dp(8), 0, dp(4))
        })
        controllerMappingBlock.addView(mappingOutputCard, matchWidth())
        val cameraModeCard = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(14), dp(4), dp(14), dp(12))
            AppUi.cardBackground(this, 14f)
        }
        cameraModeCard.addView(sectionLabel("Right camera control mode"))
        cameraModeCard.addView(TextView(this).apply {
            text = "Use touch swipes or the physical controller’s right joystick for camera movement."
            textSize = 13f
            setTextColor(AppUi.textSecondary)
            setPadding(0, dp(2), 0, dp(6))
        })
        touchDragModeButton = actionButton("Touch drag") { setCameraMode(useTouchDrag = true) }
        rightStickModeButton = actionButton("Right joystick") { setCameraMode(useTouchDrag = false) }
        cameraModeCard.addView(horizontalRow(touchDragModeButton, rightStickModeButton))
        controllerMappingBlock.addView(cameraModeCard, matchWidth())
        mappingPreview = ControllerMappingPreview(this, CONTROLLER_BINDINGS.map { it.input }, "Right stick") { input ->
            if (input == null) {
                selectedId = null
                hud.selectControl(null)
                updateControlsPicker()
                syncFields()
                refreshComposeUi()
            } else {
                val index = CONTROLLER_BINDINGS.indexOfFirst { it.input == input }
                val controlId = controllerInputToHudId(input)
                if (index >= 0 && controlId != null) {
                    controllerInputPicker.setSelection(index)
                    selectedId = controlId
                    hud.selectControl(controlId)
                    updateControlsPicker()
                    syncFields()
                    refreshComposeUi()
                }
            }
        }
        workspaceBlock = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(14), dp(4), dp(14), dp(12))
            AppUi.cardBackground(this, 14f)
            addView(sectionLabel("Workspace"))
            addView(horizontalRow(controllerTab, screenTab))
        }

        touchControlsPanel = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        layoutTabContent = editorCard()
        styleTabContent = editorCard()
        actionsTabContent = editorCard()
        editorTabBar = ComposeView(this).apply {
            setViewCompositionStrategy(ViewCompositionStrategy.DisposeOnViewTreeLifecycleDestroyed)
            setContent {
                OmniDeckTheme(backdrop = false) {
                    EditorTabBar(activeEditorTab, ::selectEditorTab)
                }
            }
        }
        inspectorMenuButton = actionButton("☰") { toggleInspector() }.apply {
            contentDescription = "Collapse editor settings"
            minWidth = dp(44)
            minHeight = dp(48)
            textSize = 16f
        }
        inspectorToolbar = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            addView(inspectorMenuButton, LinearLayout.LayoutParams(dp(44), dp(48)))
            addView(editorTabBar, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
        }
        touchControlsPanel.addView(layoutTabContent, matchWidth())
        touchControlsPanel.addView(controllerMappingBlock, matchWidth())
        touchControlsPanel.addView(styleTabContent, matchWidth())
        touchControlsPanel.addView(actionsTabContent, matchWidth())
        layoutTabContent.addView(workspaceBlock, matchWidth())

        screenScaleBlock = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            visibility = View.GONE
        }
        screenScaleLabel = TextView(this).apply {
            text = "Displayed game area · ${settings.displayScalePercent}%"
            textSize = 13f
            setTextColor(AppUi.textSecondary)
        }
        screenScaleBlock.addView(screenScaleLabel)
        screenSizeSlider = SeekBar(this).apply {
            max = 50
            progress = settings.displayScalePercent - 50
            AppUi.styleSlider(this)
            var lastScaleTick = progress / 5
            setOnSeekBarChangeListener(object : SeekBar.OnSeekBarChangeListener {
                override fun onProgressChanged(seekBar: SeekBar?, progress: Int, fromUser: Boolean) {
                    if (!fromUser) return
                    val scaleTick = progress / 5
                    if (scaleTick != lastScaleTick) {
                        seekBar?.playSoundEffect(SoundEffectConstants.CLICK)
                        lastScaleTick = scaleTick
                    }
                    updateScreenScale(progress + 50)
                }
                override fun onStartTrackingTouch(seekBar: SeekBar?) {
                    lastScaleTick = (seekBar?.progress ?: progress) / 5
                }
                override fun onStopTrackingTouch(seekBar: SeekBar?) = Unit
            })
        }
        screenScaleBlock.addView(screenSizeSlider)

        layoutTabContent.addView(sectionLabel("Presets & configuration"))
        presetPicker = Spinner(this).apply {
            adapter = AppUi.spinnerAdapter(this@LayoutEditorActivity, presetLabels())
            AppUi.styleSpinner(this)
            onItemSelectedListener = object : AdapterView.OnItemSelectedListener {
                private var first = true
                override fun onItemSelected(parent: AdapterView<*>?, view: View?, position: Int, id: Long) {
                    if (first) { first = false; return }
                    when (position) {
                        HudLayout.PRESET_DEFAULT, HudLayout.PRESET_COMPACT, HudLayout.PRESET_LEFT_HANDED -> hud.applyPreset(position)
                        else -> settings.loadHudPreset(settings.savedHudPresetNames().getOrNull(position - BUILTIN_PRESET_COUNT).orEmpty())?.let {
                            layoutModel.copyFrom(it)
                            hud.refreshLayout()
                        }
                    }
                    selectedId = null
                    syncFields()
                    updateControlsPicker()
                }
                override fun onNothingSelected(parent: AdapterView<*>?) = Unit
            }
        }
        layoutTabContent.addView(presetPicker, matchWidth())
        layoutTabContent.addView(actionButton("▣  Save current layout as preset") { promptSavePreset() }, matchWidth())

        // Keep the legacy inspector fields initialized for shared state sync; the Compose
        // Layout tab intentionally leaves control management to Actions and the drawer.
        controlsPicker = Spinner(this)
        AppUi.styleSpinner(controlsPicker)
        updateControlsPicker()
        controlsPicker.onItemSelectedListener = object : AdapterView.OnItemSelectedListener {
            override fun onItemSelected(parent: AdapterView<*>?, view: View?, position: Int, id: Long) {
                selectedId = HudCatalog.controls.getOrNull(position)?.id
                hud.selectControl(selectedId)
                syncFields()
            }
            override fun onNothingSelected(parent: AdapterView<*>?) = Unit
        }
        visibilityButton = actionButton("Hide selected") { hud.toggleSelectedVisible(); updateControlsPicker(); syncFields() }
        groupButton = actionButton("Move to More ▾") { hud.toggleSelectedGroup(); updateControlsPicker(); syncFields() }
        moreAnchorButton = actionButton("More button: anchored to screen edge") {
            val locked = hud.toggleMoreAnchorLock()
            moreAnchorButton.text = if (locked) "More button: anchored to screen edge" else "More button: free position"
        }

        styleEditingLabel = TextView(this).apply {
            text = "Editing appearance for:  ${selectedId ?: "Select a control"}"
            textSize = 13f
            setTextColor(AppUi.accent)
            setPadding(dp(10), dp(10), dp(10), dp(10))
            AppUi.cardBackground(this, 10f)
        }
        styleTabContent.addView(styleEditingLabel, matchWidth())
        styleTabContent.addView(sectionLabel("Button text label"))
        labelInput = EditText(this).apply {
            hint = "Button text (blank uses default)"
            isSingleLine = true
            setTextColor(Color.WHITE)
            setHintTextColor(Color.LTGRAY)
            addTextChangedListener(object : TextWatcher {
                override fun beforeTextChanged(s: CharSequence?, start: Int, count: Int, after: Int) = Unit
                override fun onTextChanged(s: CharSequence?, start: Int, before: Int, count: Int) {
                    if (!updatingFields) hud.setSelectedLabel(s?.toString().orEmpty())
                }
                override fun afterTextChanged(s: Editable?) = Unit
            })
        }
        styleTabContent.addView(labelInput, matchWidth())

        sizeSlider = propertySlider(styleTabContent, "Size scale", 0, 150) { progress ->
            if (!updatingFields) hud.setSelectedScale(.5f + progress / 100f)
        }
        opacitySlider = propertySlider(styleTabContent, "Button opacity", 0, 90) { progress ->
            if (!updatingFields) hud.setSelectedOpacity(progress + 10)
        }

        colorPicker = propertySpinner(styleTabContent, "Button color", listOf("White", "Sky blue", "Mint", "Amber", "Coral", "Violet")) { index ->
            if (!updatingFields) hud.setSelectedColor(COLORS[index])
        }
        shapePicker = propertySpinner(styleTabContent, "Button shape", listOf("Circle", "Square", "Rounded square")) { index ->
            if (!updatingFields) hud.setSelectedShape(index)
        }

        iconPicker = propertySpinner(styleTabContent, "Button icon", ICON_LABELS) { index ->
            if (!updatingFields) hud.setSelectedIconPreset(ICON_PRESET_IDS[index])
        }
        styleTabContent.addView(sectionLabel("Custom icon or artwork"))
        styleTabContent.addView(TextView(this).apply {
            text = "Upload a PNG, JPEG, WebP, or simple SVG."
            textSize = 13f
            setTextColor(AppUi.textSecondary)
        })
        styleTabContent.addView(horizontalRow(
            actionButton("Upload file") { chooseImage() },
            actionButton("Clear artwork") { hud.setSelectedImage(null); refreshComposeUi() },
        ))

        actionsTabContent.addView(sectionLabel("Global layout management"))
        actionsTabContent.addView(TextView(this).apply {
            text = "Bulk control operations and layout reset."
            textSize = 13f
            setTextColor(AppUi.textSecondary)
            setPadding(dp(2), 0, dp(2), dp(10))
        })
        actionsTabContent.addView(horizontalRow(
            actionButton("◉  Hide all controls") { hud.setAllVisible(false); updateControlsPicker(); syncFields() },
            actionButton("◉  Show all controls") { hud.setAllVisible(true); updateControlsPicker(); syncFields() },
        ))
        actionsTabContent.addView(actionButton("↶  Reset layout to default") {
            hud.resetLayout(); selectedId = null; updateControlsPicker(); syncFields()
        })

        inspectorScroll = ScrollView(this).apply {
            isFillViewport = true
            clipToPadding = false
            panel.addView(touchControlsPanel, matchWidth())
            addView(panel)
        }
        inspectorContainer = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(10), dp(8), dp(10), dp(10))
            setBackgroundColor(Color.rgb(15, 20, 30))
            addView(inspectorToolbar, matchWidth())
            addView(inspectorScroll, LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, 0, 1f))
            addView(actionButton("✓  Save layout settings") {
                settings.layout = layoutModel
                finish()
            }, matchWidth())
        }
        selectEditorTab("Layout")
        hud.onSelectionChanged = { id ->
            if (id != selectedId) {
                selectedId = id
                updateControlsPicker()
                syncFields()
            }
        }
        hud.onPreviewScreenScaleChanged = { updateScreenScale(it) }

        showEditor()
        controllerInputPicker.setSelection(CONTROLLER_BINDINGS.indexOfFirst { it.input == "Right stick" }.coerceAtLeast(0))
        updateControllerMapping(controllerInputPicker.selectedItemPosition)
        updateCameraModeButtons()
        syncFields()
        updateSceneTabs(currentScene)
        hideSystemBars()
    }

    private fun updateSceneTabs(selected: HudPreviewScene) {
        AppUi.styleButton(controllerTab, selected == HudPreviewScene.CONTROLLER)
        AppUi.styleButton(screenTab, selected == HudPreviewScene.GAME_SCREEN)
    }

    private fun controllerInputToHudId(input: String): String? = when (input) {
        "Left trigger" -> "lt"
        "Left bumper" -> "lb"
        "Left stick" -> "stick"
        "D-pad Up" -> "dup"
        "D-pad Down" -> "ddown"
        "D-pad Left" -> "dleft"
        "D-pad Right" -> "dright"
        "View" -> "select"
        "Right trigger" -> "rt"
        "Right bumper" -> "rb"
        "Right stick" -> "rightStick"
        "Y" -> "y"
        "X" -> "x"
        "B" -> "b"
        "A" -> "a"
        "Menu" -> "start"
        "Guide" -> "guide"
        else -> null
    }

    private fun selectEditorTab(tab: String) {
        activeEditorTab = tab
        refreshComposeUi()
        if (!::layoutTabContent.isInitialized) return
        layoutTabContent.visibility = if (tab == "Layout") View.VISIBLE else View.GONE
        controllerMappingBlock.visibility = if (tab == "Mapping") View.VISIBLE else View.GONE
        styleTabContent.visibility = if (tab == "Style") View.VISIBLE else View.GONE
        actionsTabContent.visibility = if (tab == "Actions") View.VISIBLE else View.GONE
    }

    private fun editorCard() = LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL
        setPadding(dp(10), dp(4), dp(10), dp(8))
        AppUi.cardBackground(this, 14f)
    }

    private fun updateScreenScale(percent: Int) {
        settings.displayScalePercent = percent.coerceIn(50, 100)
        screenScaleLabel.text = "Displayed game area · ${settings.displayScalePercent}%"
        screenSizeSlider.progress = settings.displayScalePercent - 50
        toolbarScreenLabel?.text = "Screen  ${settings.displayScalePercent}%"
        hud.setPreviewScreenScale(settings.displayScalePercent)
        hud.setPreviewStretchToFill(settings.stretchToFill)
        refreshComposeUi()
        hud.setPreviewStretchToFill(settings.stretchToFill)
    }

    private fun showEditor() {
        if (!::editorComposeRoot.isInitialized) {
            editorComposeRoot = ComposeView(this).apply {
                setViewCompositionStrategy(ViewCompositionStrategy.DisposeOnViewTreeLifecycleDestroyed)
                setContent {
                    val state = remember(composeRevision) { editorUiState() }
                    OmniDeckTheme(backdrop = true) {
                        LayoutEditorScreen(state, editorActions(), mappingPreview, hud)
                    }
                }
            }
        }
        (editorComposeRoot.parent as? ViewGroup)?.removeView(editorComposeRoot)
        setContentView(editorComposeRoot)
        hideSystemBars()
    }

    private fun controlName(id: String): String = when (id) {
        "stick" -> "Left stick"
        "rightStick" -> "Right joystick"
        "hud" -> "Hide HUD button"
        "edit" -> "Settings button"
        "pad" -> "Mouse (touchpad)"
        "kbd" -> "Keyboard"
        "pckeys" -> "PC keys (F1–F12)"
        "sens" -> "Camera sensitivity"
        "dleft" -> "D-pad left"
        "dup" -> "D-pad up"
        "ddown" -> "D-pad down"
        "dright" -> "D-pad right"
        "select" -> "View"
        "start" -> "Menu"
        "guide" -> "Xbox Guide"
        else -> if (id == "more" || id.startsWith("drawer")) "${layoutModel.drawerName(id)} folder button"
        else HudCatalog.controls.firstOrNull { it.id == id }?.label?.ifBlank { id } ?: id
    }

    private fun hasChanges(): Boolean =
        layoutModel.serialize() != originalLayout.serialize() ||
            settings.displayScalePercent != originalDisplayScale ||
            settings.stretchToFill != originalStretch ||
            settings.touchDragCamera != originalTouchDrag

    private fun editorUiState(): LayoutEditorUiState {
        val placement = selectedId?.let(layoutModel::placement)
        val folderIds = layoutModel.drawerIds()
        if (activeFolder != null && activeFolder !in folderIds) activeFolder = null
        return LayoutEditorUiState(
            landscape = resources.configuration.orientation == android.content.res.Configuration.ORIENTATION_LANDSCAPE,
            gameScreen = currentScene == HudPreviewScene.GAME_SCREEN,
            showTools = showScreenTools,
            collapsed = inspectorCollapsed,
            tab = activeEditorTab,
            controls = HudCatalog.controls.filter { it.kind != com.remotegamestreamer.client.input.ControlKind.GROUP_TOGGLE }.map {
                ControlRow(it.id, controlName(it.id), layoutModel.destination(it.id), layoutModel.canUseFolders(it.id), layoutModel.canHide(it.id))
            },
            folders = folderIds.map { id ->
                FolderInfo(id, layoutModel.drawerName(id), layoutModel.drawerControls(id).size,
                    layoutModel.placement(id).autoCollapse, deletable = id != "more", openDirection = layoutModel.placement(id).openDirection)
            },
            activeFolder = activeFolder,
            canCreateFolder = folderIds.size < MAX_FOLDERS,
            selectedControl = selectedId,
            selectedControlName = selectedId?.let(::controlName),
            presets = presetLabels(),
            selectedPreset = selectedPresetIndex.coerceIn(0, presetLabels().lastIndex),
            savedPresets = settings.savedHudPresetNames(),
            displayScale = settings.displayScalePercent,
            stretchToFill = settings.stretchToFill,
            label = placement?.customLabel.orEmpty(),
            scale = placement?.scale ?: 1f,
            opacity = placement?.opacity ?: 100,
            colorIndex = COLORS.indexOf(placement?.color ?: COLORS[0]).coerceAtLeast(0),
            shapeIndex = (placement?.shape ?: 0).coerceIn(0, 2),
            iconIndex = ICON_PRESET_IDS.indexOf(hud.selectedIconPreset()).coerceAtLeast(0),
            inputOptions = CONTROLLER_BINDINGS.map { it.input },
            selectedInput = if (::controllerInputPicker.isInitialized) controllerInputPicker.selectedItemPosition.coerceAtLeast(0) else 0,
            inputDescription = if (::controllerInputDescription.isInitialized) controllerInputDescription.text.toString() else "Select a physical input to inspect its behavior.",
            mappedOutput = if (::controllerOutputLabel.isInitialized) controllerOutputLabel.text.toString() else "Standard Xbox output",
            touchDragCamera = settings.touchDragCamera,
            hasChanges = hasChanges(),
        )
    }

    private fun editorActions() = LayoutEditorActions(
        onTab = ::selectEditorTab,
        onScene = { gameScreen ->
            currentScene = if (gameScreen) HudPreviewScene.GAME_SCREEN else HudPreviewScene.CONTROLLER
            hud.setPreviewScene(currentScene)
            showScreenTools = gameScreen
            showScreenControls = false
            inspectorCollapsed = false
            refreshComposeUi()
        },
        onTools = {
            showScreenTools = it
            if (it) inspectorCollapsed = false else {
                showScreenControls = false
                inspectorCollapsed = true
            }
            refreshComposeUi()
        },
        onCollapse = ::toggleInspector,
        onSave = ::saveAndClose,
        onDiscard = { confirmDiscard() },
        onPreset = { index ->
            selectedPresetIndex = index
            when (index) {
                HudLayout.PRESET_DEFAULT, HudLayout.PRESET_COMPACT, HudLayout.PRESET_LEFT_HANDED -> hud.applyPreset(index)
                else -> settings.loadHudPreset(settings.savedHudPresetNames().getOrNull(index - BUILTIN_PRESET_COUNT).orEmpty())?.let {
                    layoutModel.copyFrom(it)
                    hud.refreshLayout()
                }
            }
            selectedId = null
            updateControlsPicker()
            syncFields()
        },
        onSavePreset = ::promptSavePreset,
        onDeletePreset = ::confirmDeletePreset,
        onSelectControl = { id ->
            selectedId = id
            hud.selectControl(id)
            syncFields()
            refreshComposeUi()
        },
        onDestination = { id, destination ->
            layoutModel.setDestination(id, destination)
            hud.refreshLayout()
            selectedId = if (destination == HudLayout.HIDDEN) null else id
            hud.selectControl(selectedId)
            updateControlsPicker()
            syncFields()
        },
        onCreateFolder = ::promptCreateFolder,
        onSelectFolder = { id ->
            activeFolder = id
            if (id != null) {
                selectedId = id
                hud.selectControl(id)
            }
            refreshComposeUi()
        },
        onRenameFolder = ::promptRenameFolder,
        onChooseFolderControls = ::chooseFolderControls,
        onDeleteFolder = ::confirmDeleteFolder,
        onAutoCollapse = { id, enabled ->
            layoutModel.placement(id).autoCollapse = enabled
            refreshComposeUi()
        },
        onOpenDirection = { id, direction ->
            selectedId = id
            hud.selectControl(id)
            hud.setSelectedOpenDirection(direction)
            refreshComposeUi()
        },
        onUpdatePreset = { name ->
            confirm("Update \"$name\"?", "The preset is replaced with the layout you're editing now.", "Update") {
                settings.saveHudPreset(name, layoutModel)
                Toast.makeText(this, "Preset \"$name\" updated", Toast.LENGTH_SHORT).show()
                refreshComposeUi()
            }
        },
        onLabel = { hud.setSelectedLabel(it); refreshComposeUi() },
        onScale = { hud.setSelectedScale(it); refreshComposeUi() },
        onOpacity = { hud.setSelectedOpacity(it); refreshComposeUi() },
        onColor = { COLORS.getOrNull(it)?.let(hud::setSelectedColor); refreshComposeUi() },
        onShape = { hud.setSelectedShape(it); refreshComposeUi() },
        onIcon = { ICON_PRESET_IDS.getOrNull(it)?.let(hud::setSelectedIconPreset); refreshComposeUi() },
        onChooseImage = ::chooseImage,
        onClearImage = { hud.setSelectedImage(null); refreshComposeUi() },
        onHideAll = {
            confirm("Hide every control?", "The HUD and Settings buttons stay visible so you can bring the rest back. Discard undoes this.", "Hide all") {
                hud.setAllVisible(false); updateControlsPicker(); syncFields()
            }
        },
        onShowAll = { hud.setAllVisible(true); updateControlsPicker(); syncFields(); refreshComposeUi() },
        onReset = {
            confirm("Reset the layout?", "Every control goes back to its default place, style and folder, and your folders are removed. Discard undoes this until you save.", "Reset") {
                hud.resetLayout(); selectedId = null; activeFolder = null; updateControlsPicker(); syncFields()
            }
        },
        onInput = { index ->
            if (index in CONTROLLER_BINDINGS.indices) {
                controllerInputPicker.setSelection(index)
                updateControllerMapping(index)
                refreshComposeUi()
            }
        },
        onCameraMode = { setCameraMode(it) },
        onDisplayScale = ::updateScreenScale,
        onStretch = {
            settings.stretchToFill = !settings.stretchToFill
            hud.setPreviewStretchToFill(settings.stretchToFill)
            refreshComposeUi()
        },
    )

    private fun refreshComposeUi() {
        composeRevision++
    }

    private fun saveAndClose() {
        settings.layout = layoutModel
        finish()
    }

    /** Puts back everything the editor changed, including the settings it saves as you go. */
    private fun discardAndClose() {
        settings.displayScalePercent = originalDisplayScale
        settings.stretchToFill = originalStretch
        settings.touchDragCamera = originalTouchDrag
        finish()
    }

    private fun confirmDiscard() {
        if (!hasChanges()) { finish(); return } // nothing to lose: Close just leaves
        confirm("Discard changes?", "Your layout goes back to how it was when you opened the editor.", "Discard") { discardAndClose() }
    }

    private fun confirmLeave() {
        if (!hasChanges()) { finish(); return }
        AlertDialog.Builder(this)
            .setTitle("Save your layout changes?")
            .setPositiveButton("Save") { _, _ -> saveAndClose() }
            .setNegativeButton("Discard") { _, _ -> discardAndClose() }
            .setNeutralButton("Keep editing", null)
            .show()
    }

    private fun confirm(title: String, message: String, action: String, onConfirm: () -> Unit) {
        AlertDialog.Builder(this)
            .setTitle(title)
            .setMessage(message)
            .setPositiveButton(action) { _, _ -> onConfirm(); refreshComposeUi() }
            .setNegativeButton("Cancel", null)
            .show()
    }

    private fun folderDialog(title: String, initialName: String, initialIcon: String, confirmLabel: String, onDone: (String, String) -> Unit) {
        val name = EditText(this).apply {
            hint = "Folder name"
            setText(initialName)
            isSingleLine = true
            filters = arrayOf(android.text.InputFilter.LengthFilter(HudLayout.MAX_NAME))
            setSelection(text.length)
        }
        val iconIds = listOf("folder", "drawer", "more", "star", "target", "gamepad", "camera")
        val iconNames = listOf("Folder", "Drawer", "Dots", "Star", "Target", "Gamepad", "Camera")
        val icon = Spinner(this).apply {
            adapter = ArrayAdapter(this@LayoutEditorActivity, android.R.layout.simple_spinner_dropdown_item, iconNames)
            setSelection(iconIds.indexOf(initialIcon).coerceAtLeast(0))
        }
        val content = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(20), dp(8), dp(20), 0)
            addView(name, matchWidth())
            addView(TextView(this@LayoutEditorActivity).apply { text = "Button icon"; setPadding(0, dp(10), 0, 0) })
            addView(icon, matchWidth())
        }
        AlertDialog.Builder(this)
            .setTitle(title)
            .setView(content)
            .setPositiveButton(confirmLabel) { _, _ -> onDone(name.text.toString(), iconIds[icon.selectedItemPosition.coerceIn(iconIds.indices)]) }
            .setNegativeButton("Cancel", null)
            .show()
    }

    private fun promptCreateFolder() {
        folderDialog("New HUD folder", "", "folder", "Create") { name, icon ->
            val id = layoutModel.createDrawer(name, icon)
            if (id == null) {
                Toast.makeText(this, "You can have up to $MAX_FOLDERS folders", Toast.LENGTH_SHORT).show()
                return@folderDialog
            }
            activeFolder = id
            hud.refreshLayout()
            selectedId = id
            hud.selectControl(id)
            syncFields()
        }
    }

    private fun promptRenameFolder(id: String) {
        folderDialog("Edit folder", layoutModel.drawerName(id), layoutModel.placement(id).iconPreset, "Save") { name, icon ->
            layoutModel.renameDrawer(id, name)
            layoutModel.placement(id).iconPreset = icon
            hud.invalidate()
            refreshComposeUi()
        }
    }

    /** The other way to fill a folder: tick the controls it should contain. */
    private fun chooseFolderControls(folderId: String) {
        val candidates = HudCatalog.controls.map { it.id }.filter { layoutModel.canUseFolders(it) }
        val checked = BooleanArray(candidates.size) { layoutModel.destination(candidates[it]) == folderId }
        val labels = candidates.map { id ->
            val where = when (val d = layoutModel.destination(id)) {
                folderId, HudLayout.MAIN -> ""
                HudLayout.HIDDEN -> "  · hidden"
                else -> "  · in ${layoutModel.drawerName(d)}"
            }
            controlName(id) + where
        }.toTypedArray()
        AlertDialog.Builder(this)
            .setTitle("Controls in ${layoutModel.drawerName(folderId)}")
            .setMultiChoiceItems(labels, checked) { _, which, isChecked -> checked[which] = isChecked }
            .setPositiveButton("Done") { _, _ ->
                candidates.forEachIndexed { i, id ->
                    val inFolder = layoutModel.destination(id) == folderId
                    if (checked[i] && !inFolder) layoutModel.setDestination(id, folderId)
                    if (!checked[i] && inFolder) layoutModel.setDestination(id, HudLayout.MAIN)
                }
                hud.refreshLayout()
                hud.selectControl(folderId)
                syncFields()
            }
            .setNegativeButton("Cancel", null)
            .show()
    }

    private fun confirmDeletePreset(name: String) {
        confirm("Delete \"$name\"?", "The saved preset is removed. The layout you're editing now stays as it is.", "Delete preset") {
            val deleted = BUILTIN_PRESET_COUNT + settings.savedHudPresetNames().indexOf(name)
            settings.deleteHudPreset(name)
            selectedPresetIndex = when {
                selectedPresetIndex == deleted -> 0 // it was in use: the picker shows Full again; the layout itself is unchanged
                selectedPresetIndex > deleted -> selectedPresetIndex - 1 // the list closed up
                else -> selectedPresetIndex
            }
            if (::presetPicker.isInitialized) {
                presetPicker.adapter = AppUi.spinnerAdapter(this, presetLabels())
                presetPicker.setSelection(selectedPresetIndex)
            }
            refreshComposeUi()
        }
    }

    private fun confirmDeleteFolder(id: String) {
        val count = layoutModel.drawerControls(id).size
        confirm(
            "Delete ${layoutModel.drawerName(id)}?",
            if (count == 0) "The folder is empty." else "Its $count control${if (count == 1) "" else "s"} will move back to the main HUD. No controls are deleted.",
            "Delete folder",
        ) {
            layoutModel.deleteDrawer(id)
            activeFolder = null
            if (selectedId == id) selectedId = null
            hud.refreshLayout()
            updateControlsPicker()
            syncFields()
        }
    }

    override fun onStop() {
        super.onStop()
        // Opened over a live stream: leaving the app from here must not leave the stream running.
        if (liveSession && !isFinishing && !isChangingConfigurations && !pickingImage) {
            LiveLayoutSession.leftApp()
            finish()
        }
    }

    private fun toggleInspector() {
        inspectorCollapsed = !inspectorCollapsed
        refreshComposeUi()
    }

    private fun setCameraMode(useTouchDrag: Boolean) {
        settings.touchDragCamera = useTouchDrag
        hud.setTouchDragCameraEnabled(useTouchDrag)
        updateCameraModeButtons()
        refreshComposeUi()
    }

    private fun updateCameraModeButtons() {
        if (!::touchDragModeButton.isInitialized || !::rightStickModeButton.isInitialized) return
        AppUi.styleButton(touchDragModeButton, settings.touchDragCamera)
        AppUi.styleButton(rightStickModeButton, !settings.touchDragCamera)
    }

    private fun updateControllerMapping(position: Int) {
        val mapping = CONTROLLER_BINDINGS.getOrNull(position) ?: return
        controllerInputDescription.text = mapping.behavior
        controllerOutputLabel.text = mapping.output
        if (::mappingPreview.isInitialized) mappingPreview.selectInput(mapping.input)
        refreshComposeUi()
    }

    private fun screenToolsDrawer(): View {
        val drawer = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(10), dp(8), dp(10), dp(8))
            AppUi.cardBackground(this, 20f)
        }
        drawer.addView(horizontalRow(
            TextView(this).apply {
                text = "Game screen tools"
                textSize = 15f
                setTextColor(AppUi.textPrimary)
                gravity = Gravity.CENTER_VERTICAL
            },
            drawerButton("Close") { showScreenTools = false; showScreenControls = false; showEditor() },
        ))
        drawer.addView(horizontalRow(
            drawerButton("Controller") {
            currentScene = HudPreviewScene.CONTROLLER
            showScreenTools = false
            hud.setPreviewScene(currentScene)
            screenScaleBlock.visibility = View.GONE
            updateSceneTabs(currentScene)
            showEditor()
            },
            drawerButton("Game screen") { currentScene = HudPreviewScene.GAME_SCREEN; hud.setPreviewScene(currentScene); updateSceneTabs(currentScene); showEditor() },
        ))
        if (showScreenControls) {
            drawer.addView(drawerButton("← Screen options") {
                showScreenControls = false
                showEditor()
            }, matchWidth())
            (editorTabBar.parent as? ViewGroup)?.removeView(editorTabBar)
            drawer.addView(editorTabBar, matchWidth())
            (touchControlsPanel.parent as? ViewGroup)?.removeView(touchControlsPanel)
            val controlScroll = ScrollView(this).apply {
                isFillViewport = true
                clipToPadding = false
                addView(touchControlsPanel)
            }
            drawer.addView(controlScroll, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, 0, 1f))
        } else {
            (screenScaleBlock.parent as? ViewGroup)?.removeView(screenScaleBlock)
            drawer.addView(screenScaleBlock, matchWidth())
            screenFillButton = drawerButton(if (settings.stretchToFill) "Fill ✓" else "Fill") {
                settings.stretchToFill = !settings.stretchToFill
                hud.setPreviewStretchToFill(settings.stretchToFill)
                screenFillButton.text = if (settings.stretchToFill) "Fill ✓" else "Fill"
                AppUi.styleButton(screenFillButton, settings.stretchToFill)
            }
            drawer.addView(screenFillButton, matchWidth())
            drawer.addView(drawerButton("Controls") {
                showScreenControls = true
                selectEditorTab("Layout")
                showEditor()
            }, matchWidth())
            drawer.addView(TextView(this).apply {
                text = "Resize the game display here. Open Controls to arrange and customize touch buttons."
                textSize = 13f
                setTextColor(AppUi.textSecondary)
                setPadding(dp(4), dp(8), dp(4), dp(8))
            }, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, 0, 1f))
        }
        drawer.addView(drawerButton("Done") {
            settings.layout = layoutModel
            finish()
        }, matchWidth())
        return drawer
    }

    /** Compact drawer styling reduces visual weight while preserving 44dp touch targets. */
    private fun drawerButton(label: String, action: () -> Unit) = actionButton(label, action).apply {
        textSize = 13f
        minHeight = dp(44)
    }

    override fun onConfigurationChanged(newConfig: android.content.res.Configuration) {
        super.onConfigurationChanged(newConfig)
        refreshComposeUi()
        if (::editorComposeRoot.isInitialized) editorComposeRoot.requestLayout()
        hideSystemBars()
    }

    private fun presetLabels() = listOf("Preset: Full", "Preset: Compact", "Preset: Left-handed") +
        settings.savedHudPresetNames().map { "Saved: $it" }

    private fun addHiddenControl() {
        val hidden = HudCatalog.controls.filter { !it.id.startsWith("drawer") && !layoutModel.placement(it.id).visible && layoutModel.canHide(it.id) }
        if (hidden.isEmpty()) {
            Toast.makeText(this, "All available controls are already on the layout", Toast.LENGTH_SHORT).show()
            return
        }
        AlertDialog.Builder(this)
            .setTitle("Add a control")
            .setItems(hidden.map { it.label.ifBlank { "Left stick" } }.toTypedArray()) { _, index ->
                selectedId = hidden[index].id
                layoutModel.placement(selectedId!!).visible = true
                hud.selectControl(selectedId)
                updateControlsPicker()
                syncFields()
            }
            .setNegativeButton("Cancel", null)
            .show()
    }

    private fun promptSavePreset() {
        val input = EditText(this).apply {
            hint = "Preset name"
            isSingleLine = true
            setTextColor(Color.WHITE)
            setPadding(dp(16), dp(8), dp(16), dp(8))
        }
        AlertDialog.Builder(this)
            .setTitle("Save layout preset")
            .setMessage("Save the current button positions and styles for later.")
            .setView(input)
            .setNegativeButton("Cancel", null)
            .setPositiveButton("Save") { _, _ ->
                val name = input.text.toString().trim().take(32)
                if (name.isEmpty()) return@setPositiveButton
                settings.saveHudPreset(name, layoutModel)
                selectedPresetIndex = BUILTIN_PRESET_COUNT + settings.savedHudPresetNames().indexOf(name).coerceAtLeast(0)
                presetPicker.adapter = AppUi.spinnerAdapter(this, presetLabels())
                presetPicker.setSelection(selectedPresetIndex)
                refreshComposeUi()
            }
            .show()
    }

    private fun updateControlsPicker() {
        if (!::controlsPicker.isInitialized) return
        val rows = HudCatalog.controls.map { spec ->
            val placement = layoutModel.placement(spec.id)
            val name = spec.label.ifBlank {
                when {
                    spec.id == "stick" -> "Left stick"
                    spec.id == "rightStick" -> "Right joystick"
                    spec.id == "more" -> "More menu"
                    spec.id == "hud" -> "Hide HUD"
                    spec.id.startsWith("drawer") -> layoutModel.drawerName(spec.id)
                    else -> spec.id
                }
            }
            val drawerId = placement.drawerId ?: if (placement.inMore) "more" else null
            "${drawerId?.let(layoutModel::drawerName) ?: "Main"}  ·  $name${if (placement.visible) "" else "  (hidden)"}"
        }
        controlsPicker.adapter = AppUi.spinnerAdapter(this, rows)
        val index = HudCatalog.controls.indexOfFirst { it.id == selectedId }.coerceAtLeast(0)
        controlsPicker.setSelection(index)
    }

    private fun syncFields() {
        if (!::hud.isInitialized) return
        val id = selectedId
        val enabled = id != null
        val placement = id?.let(layoutModel::placement)
        updatingFields = true
        if (::styleEditingLabel.isInitialized) {
            styleEditingLabel.text = "Editing appearance for:  ${id ?: "Select a control"}"
        }
        visibilityButton.isEnabled = enabled
        visibilityButton.text = if (placement?.visible == false) "Show selected" else "Hide selected"
        groupButton.isEnabled = enabled && id != "stick" && id != "more" && id != "hud"
        groupButton.text = if (placement?.inMore == true) "Move to Main ↑" else "Move to More ▾"
        moreAnchorButton.isEnabled = id == "more"
        moreAnchorButton.text = if (hud.moreAnchorLocked()) "More button: anchored to screen edge" else "More button: free position"
        labelInput.isEnabled = enabled && id != "stick"
        labelInput.hint = if (id == "more") "Menu button name (optional)" else "Button text (blank uses icon/default)"
        labelInput.setText(placement?.customLabel.orEmpty())
        sizeSlider.isEnabled = enabled
        sizeSlider.progress = (((placement?.scale ?: 1f) - .5f) * 100).toInt().coerceIn(0, 150)
        opacitySlider.isEnabled = enabled
        opacitySlider.progress = ((placement?.opacity ?: 100) - 10).coerceIn(0, 90)
        colorPicker.isEnabled = enabled && id != "stick"
        colorPicker.setSelection(COLORS.indexOf(placement?.color ?: COLORS[0]).coerceAtLeast(0))
        shapePicker.isEnabled = enabled && id != "stick"
        shapePicker.setSelection((placement?.shape ?: 0).coerceIn(0, 2))
        iconPicker.isEnabled = enabled && id != "stick"
        iconPicker.setSelection(ICON_PRESET_IDS.indexOf(hud.selectedIconPreset()).coerceAtLeast(0))
        updatingFields = false
        refreshComposeUi()
    }

    private fun propertySlider(parent: LinearLayout, title: String, min: Int, max: Int, onChange: (Int) -> Unit): SeekBar {
        parent.addView(TextView(this).apply { text = title; setTextColor(Color.LTGRAY); textSize = 13f })
        return SeekBar(this).apply {
            this.max = max - min
            AppUi.styleSlider(this)
            setOnSeekBarChangeListener(object : SeekBar.OnSeekBarChangeListener {
                override fun onProgressChanged(seekBar: SeekBar?, progress: Int, fromUser: Boolean) = onChange(progress + min)
                override fun onStartTrackingTouch(seekBar: SeekBar?) = Unit
                override fun onStopTrackingTouch(seekBar: SeekBar?) = Unit
            })
            parent.addView(this, matchWidth())
        }
    }

    private fun propertySpinner(parent: LinearLayout, title: String, labels: List<String>, onPick: (Int) -> Unit): Spinner {
        parent.addView(TextView(this).apply { text = title; setTextColor(Color.LTGRAY); textSize = 13f })
        return Spinner(this).apply {
            adapter = AppUi.spinnerAdapter(this@LayoutEditorActivity, labels)
            AppUi.styleSpinner(this)
            onItemSelectedListener = object : AdapterView.OnItemSelectedListener {
                override fun onItemSelected(parent: AdapterView<*>?, view: View?, position: Int, id: Long) = onPick(position)
                override fun onNothingSelected(parent: AdapterView<*>?) = Unit
            }
            parent.addView(this, matchWidth())
        }
    }

    private fun actionButton(label: String, action: () -> Unit) = Button(this).apply {
        text = label
        AppUi.styleButton(this, label == "Save layout" || label == "Done")
        textSize = 14f
        setOnClickListener { action() }
    }

    private fun sectionLabel(title: String) = TextView(this).apply {
        text = title.uppercase()
        textSize = 11f
        letterSpacing = .08f
        setTextColor(AppUi.accent)
        setPadding(dp(2), dp(8), dp(2), dp(2))
    }

    private fun horizontalRow(vararg views: View) = LinearLayout(this).apply {
        orientation = LinearLayout.HORIZONTAL
        setPadding(0, dp(4), 0, dp(4))
        views.forEach { view ->
            addView(view, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f).apply {
                leftMargin = dp(4); rightMargin = dp(4)
            })
        }
    }

    private fun matchWidth() = LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
        topMargin = dp(4); bottomMargin = dp(4)
    }
    private fun toolbarChildParams(weight: Float = 0f) = LinearLayout.LayoutParams(
        if (weight > 0f) 0 else LinearLayout.LayoutParams.WRAP_CONTENT,
        LinearLayout.LayoutParams.WRAP_CONTENT,
        weight,
    ).apply { leftMargin = dp(3); rightMargin = dp(3) }
    private fun dp(value: Int) = (value * resources.displayMetrics.density).toInt()

    private fun chooseImage() {
        pickingImage = true
        startActivityForResult(Intent(Intent.ACTION_OPEN_DOCUMENT).apply {
            addCategory(Intent.CATEGORY_OPENABLE)
            type = "*/*"
            putExtra(Intent.EXTRA_MIME_TYPES, arrayOf("image/png", "image/jpeg", "image/webp", "image/svg+xml"))
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION)
        }, REQUEST_IMAGE)
    }

    @Deprecated("Uses the platform document picker for persistent image access")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode == REQUEST_IMAGE) pickingImage = false
        if (requestCode != REQUEST_IMAGE || resultCode != RESULT_OK) return
        val uri = data?.data ?: return
        runCatching { contentResolver.takePersistableUriPermission(uri, Intent.FLAG_GRANT_READ_URI_PERMISSION) }
        val name = displayName(uri)
        val mime = contentResolver.getType(uri).orEmpty().lowercase()
        if (mime.contains("svg") || name.endsWith(".svg", ignoreCase = true)) {
            val svg = readSvg(uri)
            if (svg == null) {
                Toast.makeText(this, "SVG file is too large or could not be read (16 KB maximum).", Toast.LENGTH_LONG).show()
            } else if (hud.setSelectedCustomSvg(svg)) {
                Toast.makeText(this, "SVG icon applied", Toast.LENGTH_SHORT).show()
            } else {
                Toast.makeText(this, "This SVG uses unsupported elements. Upload a simple path-based SVG.", Toast.LENGTH_LONG).show()
            }
        } else if (mime.startsWith("image/") || name.substringAfterLast('.', "").lowercase() in setOf("png", "jpg", "jpeg", "webp")) {
            hud.setSelectedImage(uri.toString())
            Toast.makeText(this, "Image applied", Toast.LENGTH_SHORT).show()
        } else {
            Toast.makeText(this, "Choose a PNG, JPEG, WebP, or SVG file.", Toast.LENGTH_LONG).show()
        }
        refreshComposeUi()
    }

    private fun displayName(uri: Uri): String = runCatching {
        contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { cursor ->
            if (cursor.moveToFirst()) cursor.getString(0).orEmpty() else ""
        }.orEmpty()
    }.getOrDefault("")

    private fun readSvg(uri: Uri): String? = runCatching {
        val output = ByteArrayOutputStream()
        contentResolver.openInputStream(uri)?.use { input ->
            val buffer = ByteArray(2048)
            var total = 0
            while (true) {
                val count = input.read(buffer)
                if (count < 0) break
                total += count
                if (total > MAX_SVG_BYTES) return null
                output.write(buffer, 0, count)
            }
        } ?: return null
        String(output.toByteArray(), Charsets.UTF_8)
    }.getOrNull()

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) hideSystemBars()
    }

    companion object {
        /** Set when the editor is opened over a running stream. */
        const val EXTRA_LIVE_SESSION = "liveSession"
        private const val MAX_FOLDERS = 6

        private data class ControllerBinding(val input: String, val output: String, val behavior: String)
        private val CONTROLLER_BINDINGS = listOf(
            ControllerBinding("Left trigger", "Xbox LT · analog trigger", "Trigger pressure is passed through."),
            ControllerBinding("Left bumper", "Xbox LB", "Button state remains active while pressed."),
            ControllerBinding("Left stick", "Left stick axes · X / Y", "Analog movement while the stick is held."),
            ControllerBinding("Left stick click", "Xbox LS click · L3", "Button state remains active while pressed."),
            ControllerBinding("D-pad Up", "Xbox D-pad Up", "Direction is passed through while pressed."),
            ControllerBinding("D-pad Down", "Xbox D-pad Down", "Direction is passed through while pressed."),
            ControllerBinding("D-pad Left", "Xbox D-pad Left", "Direction is passed through while pressed."),
            ControllerBinding("D-pad Right", "Xbox D-pad Right", "Direction is passed through while pressed."),
            ControllerBinding("View", "Xbox View", "Button state remains active while pressed."),
            ControllerBinding("Right trigger", "Xbox RT · analog trigger", "Trigger pressure is passed through."),
            ControllerBinding("Right bumper", "Xbox RB", "Button state remains active while pressed."),
            ControllerBinding("Right stick", "Right stick axes · RX / RY", "Analog camera movement while the stick is held."),
            ControllerBinding("Right stick click", "Xbox RS click · R3", "Button state remains active while pressed."),
            ControllerBinding("Y", "Xbox Y", "Button state remains active while pressed."),
            ControllerBinding("X", "Xbox X", "Button state remains active while pressed."),
            ControllerBinding("B", "Xbox B", "Button state remains active while pressed."),
            ControllerBinding("A", "Xbox A", "Button state remains active while pressed."),
            ControllerBinding("Menu", "Xbox Menu", "Button state remains active while pressed."),
            ControllerBinding("Guide", "Xbox Guide", "Button state remains active while pressed."),
        )
        private val ICON_PRESET_IDS = listOf("default", "more", "drawer", "folder", "eye", "gamepad", "keyboard", "back", "camera", "target", "star", "mouse", "edit", "guide", "sens")
        private const val REQUEST_IMAGE = 41
        private const val MAX_SVG_BYTES = 16 * 1024
        private const val BUILTIN_PRESET_COUNT = 3
        private val COLORS = listOf(Color.WHITE, Color.rgb(90, 190, 255), Color.rgb(90, 220, 170),
            Color.rgb(255, 190, 70), Color.rgb(255, 110, 100), Color.rgb(180, 130, 255))
    }
}
