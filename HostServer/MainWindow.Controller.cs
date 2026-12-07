using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RemoteGameStreamer.Host.Input;
using RemoteGameStreamer.Host.Network;
using RemoteGameStreamer.Host.Settings;
using RemoteGameStreamer.Host.UI;

namespace RemoteGameStreamer.Host;

/// <summary>
/// Controller mode: what OmniDeck does when you drive it with a pad instead of a mouse.
///
/// Flow: <see cref="ControllerNavigator"/> (XInput polling thread, read-only) → commands and analog
/// frames marshalled here → focus moves with <see cref="SpatialFocus"/> inside the current scope
/// (window, drawer, popover or modal) → the focus halo, button prompts and badge follow.
///
/// Auto mode switches on with the first controller input and off again on Esc, a mouse click or real
/// mouse movement. Nothing here sends input to games or reads their memory; it only moves focus inside
/// OmniDeck's own windows.
/// </summary>
public partial class MainWindow
{
    private const double PanSpeed = 0.9;      // of the visible picture per second, full tilt
    private const double ZoomPerSecond = 2.2; // zoom factor per second, trigger fully pressed
    private const double ScrollSpeed = 1500;  // px per second, full tilt
    private const double MouseExitDistance = 8;

    private bool _controllerActive;
    private bool _padSeen;
    private POINT _cursorAtEntry;
    private PadInfo? _pad;
    private WeakReference<UIElement>? _focusBeforeDisconnect;
    private IInputElement? _focusBeforeOverlay;
    private OnScreenKeyboard? _keyboard;
    private readonly Stack<RadioButton> _pageHistory = new();
    private RadioButton? _currentPage;
    private readonly object _analogLock = new();
    private PadAnalog _pendingAnalog;
    private bool _analogQueued;

    private ControllerUiMode Mode => _app.Settings.Current.EffectiveControllerMode;

    /// <summary>Hooks every OmniDeck window (main, editor, dialogs) once, so mode exits and the halo work everywhere.</summary>
    private void InitControllerMode()
    {
        EventManager.RegisterClassHandler(typeof(Window), Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnAnyFocusChanged), true);
        EventManager.RegisterClassHandler(typeof(Window), PreviewMouseMoveEvent, new MouseEventHandler(OnAnyMouseMove), true);
        EventManager.RegisterClassHandler(typeof(Window), PreviewMouseDownEvent, new MouseButtonEventHandler(OnAnyMouseDown), true);
        EventManager.RegisterClassHandler(typeof(Window), PreviewKeyDownEvent, new KeyEventHandler(OnAnyKeyDown), true);

        // Menu sounds for the mouse and keyboard too, so the whole app sounds like one console UI: a tick when
        // the pointer lands on something you can press (tabs, buttons, game tiles), a click when you press it.
        EventManager.RegisterClassHandler(typeof(ButtonBase), MouseEnterEvent, new MouseEventHandler(OnHoverSound), true);
        EventManager.RegisterClassHandler(typeof(ListBoxItem), MouseEnterEvent, new MouseEventHandler(OnHoverSound), true);
        EventManager.RegisterClassHandler(typeof(Window), ButtonBase.ClickEvent, new RoutedEventHandler(OnClickSound), true);
        EventManager.RegisterClassHandler(typeof(ListBoxItem), PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) => { if (!_controllerActive) NavSounds.Play(NavSounds.Cue.Select); }), true);

        _navigator.Navigate += c => Dispatcher.BeginInvoke(() => OnNavCommand(c));
        _navigator.Analog += QueueAnalog;
        _navigator.PadChanged += p => Dispatcher.BeginInvoke(() => OnPadChanged(p));
    }

    // ---------------- Entering and leaving ----------------

    private void SetControllerActive(bool on)
    {
        if (on == _controllerActive) return;
        if (!on && Mode == ControllerUiMode.On) return; // "On" keeps the layout until the setting changes
        _controllerActive = on;

        // 48 px targets while a controller drives the app; the normal compact sizes otherwise.
        var r = Application.Current.Resources;
        r["ControlMinHeight"] = on ? 48.0 : 32.0;
        r["InputMinHeight"] = on ? 48.0 : 34.0;
        r["TargetMinHeight"] = on ? 48.0 : 0.0;

        if (on)
        {
            GetCursorPos(out _cursorAtEntry);
            ShowHalo(Keyboard.FocusedElement);
            Dispatcher.BeginInvoke(() => { if (Keyboard.FocusedElement is FrameworkElement f) SpatialFocus.BringIntoView(f); }, DispatcherPriority.Loaded);
        }
        else
        {
            FocusHalo.Hide();
        }
        foreach (var editor in Application.Current.Windows.OfType<GameEditorWindow>()) editor.ShowControllerHints(on);
        ShowPadBadge();
        ApplyShortcutBarVisibility();
        BuildShortcutBar();
    }

    private void OnAnyMouseMove(object sender, MouseEventArgs e)
    {
        if (!_controllerActive || Mode != ControllerUiMode.Auto || !GetCursorPos(out var now)) return;
        // WPF also raises MouseMove when the layout shifts under a still cursor, so only real movement counts.
        double dx = now.X - _cursorAtEntry.X, dy = now.Y - _cursorAtEntry.Y;
        if (dx * dx + dy * dy > MouseExitDistance * MouseExitDistance) SetControllerActive(false);
    }

    private void OnAnyMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_controllerActive && Mode == ControllerUiMode.Auto) SetControllerActive(false);
    }

    private void OnAnyKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _controllerActive && Mode == ControllerUiMode.Auto && !OverlayLayer.IsVisible) SetControllerActive(false);
    }

    private WeakReference<object>? _lastHover;
    private long _lastHoverTick;

    /// <summary>The pointer landed on something pressable: a very quiet tap, at most one per element and every 90 ms.</summary>
    private void OnHoverSound(object sender, MouseEventArgs e)
    {
        if (_controllerActive || sender is not UIElement { IsEnabled: true, IsVisible: true } || e.LeftButton == MouseButtonState.Pressed) return;
        if (Window.GetWindow((DependencyObject)sender) is not { IsActive: true }) return;
        if (_lastHover?.TryGetTarget(out var last) == true && ReferenceEquals(last, sender)) return;
        long now = Environment.TickCount64;
        if (now - _lastHoverTick < 90) return;
        _lastHover = new WeakReference<object>(sender);
        _lastHoverTick = now;
        NavSounds.Play(NavSounds.Cue.Hover);
    }

    /// <summary>A mouse or keyboard press. Controller presses already made their own sound in <see cref="Accept"/>.</summary>
    private void OnClickSound(object sender, RoutedEventArgs e)
    {
        if (!_controllerActive) NavSounds.Play(NavSounds.Cue.Select);
    }

    private void OnAnyFocusChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Tab and the arrow keys moving through the app tick like the d-pad does.
        if (!_controllerActive && e.NewFocus is Control && e.OldFocus != null && InputManager.Current.MostRecentInputDevice is KeyboardDevice
            && Keyboard.IsKeyDown(Key.Tab) | Keyboard.IsKeyDown(Key.Up) | Keyboard.IsKeyDown(Key.Down) | Keyboard.IsKeyDown(Key.Left) | Keyboard.IsKeyDown(Key.Right))
        {
            var way = Keyboard.IsKeyDown(Key.Up) ? NavSounds.Way.Up : Keyboard.IsKeyDown(Key.Down) ? NavSounds.Way.Down
                : Keyboard.IsKeyDown(Key.Left) ? NavSounds.Way.Left : Keyboard.IsKeyDown(Key.Right) ? NavSounds.Way.Right
                : Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? NavSounds.Way.Left : NavSounds.Way.Right; // Tab goes forward, Shift+Tab back
            NavSounds.Play(NavSounds.Cue.Move, way);
        }
        _navigator.StickNavigates = !IsCropperPoster(e.NewFocus);
        if (sender is GameEditorWindow editor) editor.ShowControllerHints(_controllerActive);
        if (sender == this) UpdatePrompts();
        if (_controllerActive) ShowHalo(e.NewFocus);
        Watch(e.NewFocus);
    }

    // ---------------- Keeping the selection ----------------
    // When the focused control disappears (a page rebuilds, a section collapses, a list refreshes), WPF leaves
    // focus nowhere and the ring vanishes; the next press would start again from the top. Instead the selection
    // moves straight to whatever control now sits closest to where it was.

    private WeakReference<FrameworkElement>? _watched;
    private Point? _lastFocusPoint;          // centre of the focused control, in its window's coordinates
    private WeakReference<Window>? _lastFocusWindow;

    private void Watch(IInputElement? element)
    {
        if (_watched != null && _watched.TryGetTarget(out var old))
        {
            old.IsVisibleChanged -= OnFocusedVisibilityChanged;
            old.Unloaded -= OnFocusedUnloaded;
        }
        _watched = null;
        if (element is not FrameworkElement fe || fe is Window) return;
        Remember(fe);
        fe.IsVisibleChanged += OnFocusedVisibilityChanged;
        fe.Unloaded += OnFocusedUnloaded;
        _watched = new WeakReference<FrameworkElement>(fe);
    }

    private void Remember(FrameworkElement fe)
    {
        if (Window.GetWindow(fe) is not { } w) return;
        var b = SpatialFocus.Bounds(fe, w);
        if (b.IsEmpty) return;
        _lastFocusPoint = new Point(b.X + b.Width / 2, b.Y + b.Height / 2);
        _lastFocusWindow = new WeakReference<Window>(w);
    }

    private void OnFocusedVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not false) return;
        if (sender is FrameworkElement fe) Remember(fe); // still on the page, so its place is known exactly
        LostSelection();
    }

    private void OnFocusedUnloaded(object sender, RoutedEventArgs e) => LostSelection();

    private void LostSelection()
    {
        if (!_controllerActive) return;
        // After the page has finished changing, and after anything that restores focus on purpose (closing an overlay).
        Dispatcher.BeginInvoke(RecoverSelection, DispatcherPriority.ContextIdle);
    }

    private void RecoverSelection()
    {
        if (!_controllerActive || ActiveWindow() is not { } active) return;
        var scope = ScopeFor(active);
        if (Keyboard.FocusedElement is FrameworkElement f and not Window && f.IsVisible && (f == scope || scope.IsAncestorOf(f)))
        {
            ShowHalo(f); // focus is fine; make sure the ring is on it
            return;
        }
        if (!FocusNearest(active, scope)) FocusDefault(active, scope);
    }

    /// <summary>Focuses the control in <paramref name="scope"/> closest to where the selection last was.</summary>
    private bool FocusNearest(Window active, FrameworkElement scope)
    {
        if (_lastFocusPoint is not Point p || _lastFocusWindow == null || !_lastFocusWindow.TryGetTarget(out var w) || w != active) return false;
        FrameworkElement? best = null;
        double bestDistance = double.MaxValue;
        foreach (var c in SpatialFocus.Candidates(scope))
        {
            var b = SpatialFocus.Bounds(c, active);
            if (b.IsEmpty) continue;
            double dx = b.X + b.Width / 2 - p.X, dy = b.Y + b.Height / 2 - p.Y, d = dx * dx + dy * dy;
            if (d < bestDistance) { best = c; bestDistance = d; }
        }
        return best != null && SpatialFocus.Focus(best);
    }

    private static void ShowHalo(IInputElement? element) =>
        FocusHalo.Show(element is UIElement ui and not Window ? ui : null);

    private static bool IsCropperPoster(object? element) =>
        element is DependencyObject d && SpatialFocus.FindAncestor<CoverCropper>(d) is { } cropper && cropper.IsPoster(element);

    private static Window? ActiveWindow() =>
        Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w is not TelemetryOverlay);

    // ---------------- Buttons and d-pad ----------------

    private void OnNavCommand(NavCommand command)
    {
        if (_intro != null)
        {
            _intro.Skip(); // any button skips the intro
            return;
        }
        if (Mode == ControllerUiMode.Off || ActiveWindow() is not { } active) return;
        SetControllerActive(true);
        var focused = Keyboard.FocusedElement as FrameworkElement;
        if (focused is not null and not Window && focused.IsVisible) Remember(focused); // where it is now, after any scrolling

        if (active == this && _keyboard != null)
        {
            switch (command)
            {
                case NavCommand.Details: _keyboard.Backspace(); NavSounds.Play(NavSounds.Cue.Back); return;
                case NavCommand.Favorite: _keyboard.Space(); NavSounds.Play(NavSounds.Cue.Select); return;
                case NavCommand.Menu: CloseOverlay(); return;
            }
        }

        // An open drop-down owns the arrows, A and B until it closes.
        if (focused != null && OpenComboBox(focused) is { } open)
        {
            switch (command)
            {
                case NavCommand.Up: RaiseKey(focused, Key.Up); NavSounds.Play(NavSounds.Cue.Adjust, NavSounds.Way.Up); break;
                case NavCommand.Down: RaiseKey(focused, Key.Down); NavSounds.Play(NavSounds.Cue.Adjust, NavSounds.Way.Down); break;
                case NavCommand.Accept: Press(focused); NavSounds.Play(NavSounds.Cue.Select); break;
                case NavCommand.Back:
                    open.IsDropDownOpen = false;
                    open.Focus();
                    NavSounds.Play(NavSounds.Cue.Back);
                    break;
            }
            UpdatePrompts();
            return;
        }

        var scope = ScopeFor(active);
        bool focusInScope = focused != null && (scope == focused || scope.IsAncestorOf(focused));
        if (!focusInScope && command is NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right or NavCommand.Accept)
        {
            // The first press lands focus somewhere sensible: back near where it was, or the first control.
            if (scope != active || !FocusNearest(active, scope)) FocusDefault(active, scope);
            NavSounds.Play(NavSounds.Cue.Move);
            UpdatePrompts();
            return;
        }

        switch (command)
        {
            case NavCommand.Up: MoveFocus(scope, focused, NavDirection.Up); break;
            case NavCommand.Down: MoveFocus(scope, focused, NavDirection.Down); break;
            case NavCommand.Left: MoveFocus(scope, focused, NavDirection.Left); break;
            case NavCommand.Right: MoveFocus(scope, focused, NavDirection.Right); break;
            case NavCommand.Accept: Accept(active, focused!); break;
            case NavCommand.Back: Back(active, focused); break;
            case NavCommand.Guide when active == this && !OverlayLayer.IsVisible:
                ToggleQuickMenu();
                break;
            case NavCommand.Favorite when active == this && QuickLayer.IsVisible:
                CloseQuickMenu();
                NavSounds.Play(NavSounds.Cue.Back);
                break;
            case NavCommand.Details when active == this && !OverlayLayer.IsVisible && !QuickLayer.IsVisible && LibraryHost.IsVisible:
                // On a game's page X edits its art; in the grid it searches, as the mockup's prompt bar shows.
                if (_library.ModalScope != null) _library.EditSelected();
                else _library.FocusSearch();
                break;
            case NavCommand.Details when active == this && !OverlayLayer.IsVisible && !QuickLayer.IsVisible && HomeHost.IsVisible:
                ShowPage(NavLibrary);
                _library.FocusSearch();
                break;
            case NavCommand.Favorite when active is GameEditorWindow editor && editor.Cropper.IsPoster(focused):
                editor.Cropper.ResetFraming();
                NavSounds.Play(NavSounds.Cue.Back);
                break;
            case NavCommand.Favorite when active == this && !OverlayLayer.IsVisible && LibraryHost.IsVisible && _library.ModalScope != null && _library.Selected != null:
                _library.ToggleFavoriteSelected();
                NavSounds.Play(NavSounds.Cue.Select);
                break;
            case NavCommand.Favorite when active == this && !OverlayLayer.IsVisible && LibraryHost.IsVisible && _library.ModalScope == null:
                _library.ShowAddTools(); // Y in the grid: add games
                NavSounds.Play(NavSounds.Cue.Select);
                break;
            case NavCommand.Favorite when active == this && !OverlayLayer.IsVisible:
                OpenQuickMenu();
                break;
            case NavCommand.PreviousSection when active == this && !OverlayLayer.IsVisible && !QuickLayer.IsVisible:
                CyclePage(-1);
                NavSounds.Play(NavSounds.Cue.Page);
                break;
            case NavCommand.NextSection when active == this && !OverlayLayer.IsVisible && !QuickLayer.IsVisible:
                CyclePage(1);
                NavSounds.Play(NavSounds.Cue.Page);
                break;
            case NavCommand.View when active == this && !OverlayLayer.IsVisible && !QuickLayer.IsVisible:
                if (LibraryHost.IsVisible) _library.CycleFilter(1);
                else if (StatsHost.IsVisible) _stats.CyclePeriod(1);
                else if (StreamScroll.IsVisible) CycleLogFilter();
                NavSounds.Play(NavSounds.Cue.Adjust, NavSounds.Way.Right);
                break;
            case NavCommand.Menu when active == this && !OverlayLayer.IsVisible && !QuickLayer.IsVisible && LibraryHost.IsVisible && _library.Selected is { } selected:
                _library.ShowDetail(selected); // Start on a game: its page, with every action for it
                NavSounds.Play(NavSounds.Cue.Select);
                break;
            case NavCommand.Menu when active == this && !OverlayLayer.IsVisible && !QuickLayer.IsVisible:
                ConfirmServerAction();
                break;
        }
        UpdatePrompts();
    }

    private void MoveFocus(FrameworkElement scope, FrameworkElement? focused, NavDirection direction)
    {
        // Left/Right on a drop-down, slider or number box changes its value instead of leaving it.
        var way = direction switch
        {
            NavDirection.Up => NavSounds.Way.Up, NavDirection.Down => NavSounds.Way.Down,
            NavDirection.Left => NavSounds.Way.Left, _ => NavSounds.Way.Right,
        };
        if (direction is NavDirection.Left or NavDirection.Right && SpatialFocus.StepValue(focused, direction == NavDirection.Right ? 1 : -1))
        {
            NavSounds.Play(NavSounds.Cue.Adjust, way); // a value turning, not focus moving
            return;
        }
        NavSounds.Play(SpatialFocus.Move(scope, focused, direction) ? NavSounds.Cue.Move : NavSounds.Cue.Edge, way);
    }

    /// <summary>Where focus may go: a modal, the open drawer or popover, or the active window.</summary>
    private FrameworkElement ScopeFor(Window active)
    {
        if (active != this) return active;
        if (OverlayLayer.IsVisible && OverlayHost.Content is FrameworkElement overlay) return overlay;
        if (QuickLayer.IsVisible && _quickMenu != null) return _quickMenu;
        if (LibraryHost.IsVisible && _library.ModalScope is { } drawer) return drawer;
        return this;
    }

    private void FocusDefault(Window active, FrameworkElement scope)
    {
        if (active == this && scope == this && LibraryHost.IsVisible)
        {
            _library.FocusList();
            return;
        }
        if (SpatialFocus.First(scope) is { } first) SpatialFocus.Focus(first);
    }

    private void Accept(Window active, FrameworkElement focused)
    {
        if (active is GameEditorWindow editor && editor.Cropper.IsPoster(focused))
        {
            NavSounds.Play(NavSounds.Cue.Select);
            editor.SaveFromController();
            return;
        }
        if (active == this && focused is TextBox box && !box.IsReadOnly)
        {
            OpenKeyboard(box);
            return;
        }
        NavSounds.Play(NavSounds.Cue.Select);
        Press(focused);
    }

    /// <summary>B: close the innermost thing, clear a search, then step back through pages.</summary>
    private void Back(Window active, FrameworkElement? focused)
    {
        NavSounds.Play(NavSounds.Cue.Back);
        if (active != this)
        {
            active.Close();
            return;
        }
        if (OverlayLayer.IsVisible)
        {
            CloseOverlay();
            return;
        }
        if (QuickLayer.IsVisible)
        {
            CloseQuickMenu();
            return;
        }
        if (focused is TextBox { Text.Length: > 0 } box)
        {
            box.Clear();
            return;
        }
        if (LibraryHost.IsVisible && _library.HandleBack()) return;
        if (!GoBack()) NavSounds.Play(NavSounds.Cue.Edge);
    }

    private bool GoBack()
    {
        if (_pageHistory.Count == 0) return false;
        var previous = _pageHistory.Pop();
        ShowPage(previous, remember: false);
        if (previous != NavLibrary) previous.Focus();
        return true;
    }

    private static bool RaiseKey(IInputElement target, Key key)
    {
        if (target is not Visual visual || PresentationSource.FromVisual(visual) is not { } source) return false;
        var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(preview);
        if (preview.Handled) return true;
        var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent };
        target.RaiseEvent(down);
        return down.Handled;
    }

    /// <summary>The controller's A button: activates whatever has focus, like a click.</summary>
    private void Press(IInputElement focused)
    {
        switch (focused)
        {
            case ListBoxItem when LibraryHost.IsVisible && !OverlayLayer.IsVisible: // A on a poster: its page, where Play is
                _library.OpenSelected();
                break;
            case ComboBoxItem item when ItemsControl.ItemsControlFromItemContainer(item) is ComboBox box:
                box.SelectedItem = box.ItemContainerGenerator.ItemFromContainer(item);
                box.IsDropDownOpen = false;
                box.Focus();
                break;
            case ComboBox box:
                box.IsDropDownOpen = !box.IsDropDownOpen;
                break;
            case RadioButton radio:
                radio.IsChecked = true;
                break;
            case ToggleButton toggle when UIElementAutomationPeer.CreatePeerForElement(toggle) is IToggleProvider t:
                t.Toggle();
                toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); // settings save on Click
                break;
            case Button button when UIElementAutomationPeer.CreatePeerForElement(button) is IInvokeProvider invoke:
                invoke.Invoke();
                break;
            default:
                RaiseKey(focused, Key.Enter);
                break;
        }
    }

    private static ComboBox? OpenComboBox(IInputElement focused) => focused switch
    {
        ComboBox { IsDropDownOpen: true } c => c,
        ComboBoxItem i when ItemsControl.ItemsControlFromItemContainer(i) is ComboBox { IsDropDownOpen: true } c => c,
        _ => null,
    };

    // ---------------- Sticks and triggers ----------------

    /// <summary>Polling thread → UI thread, merging frames if the UI is busy so motion never queues up.</summary>
    private void QueueAnalog(PadAnalog frame)
    {
        lock (_analogLock)
        {
            if (_analogQueued)
            {
                _pendingAnalog = frame with { Seconds = _pendingAnalog.Seconds + frame.Seconds };
                return;
            }
            _pendingAnalog = frame;
            _analogQueued = true;
        }
        Dispatcher.BeginInvoke(() =>
        {
            PadAnalog f;
            lock (_analogLock)
            {
                f = _pendingAnalog;
                _analogQueued = false;
            }
            OnPadAnalog(f);
        }, DispatcherPriority.Input);
    }

    private void OnPadAnalog(PadAnalog a)
    {
        if (Mode == ControllerUiMode.Off || ActiveWindow() is not { } active) return;
        double dt = Math.Min(a.Seconds, 0.1);
        bool cropping = active is GameEditorWindow editor && editor.Cropper.IsPoster(Keyboard.FocusedElement);
        if (cropping || a.RightY != 0 || a.LeftTrigger != 0 || a.RightTrigger != 0) SetControllerActive(true);

        if (active is GameEditorWindow e && cropping)
        {
            // The view follows the stick, like moving a camera over the picture.
            if (a.LeftX != 0 || a.LeftY != 0) e.Cropper.Pan(a.LeftX * PanSpeed * dt, -a.LeftY * PanSpeed * dt);
            double zoom = a.RightTrigger - a.LeftTrigger;
            if (zoom != 0) e.Cropper.ZoomBy(Math.Pow(ZoomPerSecond, zoom * dt));
        }
        if (a.RightY != 0) Scroll(active, -a.RightY * ScrollSpeed * dt);
    }

    /// <summary>Right stick: scrolls the list or page under focus, or the biggest scrollable area on screen.</summary>
    private void Scroll(Window active, double delta)
    {
        var scope = ScopeFor(active);
        ScrollViewer? target = null;
        for (DependencyObject? d = Keyboard.FocusedElement as DependencyObject; d != null && target == null; d = SpatialFocus.FindAncestor<ScrollViewer>(VisualTreeHelper.GetParent(d)))
            if (d is ScrollViewer { ScrollableHeight: > 0, TemplatedParent: not TextBox } sv) target = sv;
        target ??= FindScrollable(scope);
        target?.ScrollToVerticalOffset(target.VerticalOffset + delta);
    }

    private static ScrollViewer? FindScrollable(DependencyObject root)
    {
        ScrollViewer? best = null;
        void Walk(DependencyObject node)
        {
            if (node is UIElement { IsVisible: false }) return;
            if (node is ScrollViewer { ScrollableHeight: > 0 } sv && sv.TemplatedParent is not TextBox && (best == null || sv.ActualHeight > best.ActualHeight)) best = sv;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Walk(VisualTreeHelper.GetChild(node, i));
        }
        Walk(root);
        return best;
    }

    // ---------------- Connect, disconnect, badge ----------------

    private void OnPadChanged(PadInfo? info)
    {
        var before = _pad;
        _pad = info;
        bool announce = Mode != ControllerUiMode.Off && _padSeen; // no toast for a pad that was already plugged in at startup
        if (info == null && before != null)
        {
            // Remember where we were so a reconnect (or a phone rejoining) picks up at the same spot.
            _focusBeforeDisconnect = Keyboard.FocusedElement is UIElement f ? new WeakReference<UIElement>(f) : null;
            if (announce) Toast.Show("Controller disconnected");
        }
        else if (info != null && before == null)
        {
            if (announce) Toast.Show(info.Count > 1 ? $"{info.Count} controllers connected" : "Controller connected");
            if (_focusBeforeDisconnect?.TryGetTarget(out var saved) == true && saved.IsVisible &&
                (Keyboard.FocusedElement is not DependencyObject now || Window.GetWindow(now) == null))
                saved.Focus();
        }
        _padSeen |= info != null;
        _settings.ShowPad(info);
        _quickMenu?.ShowPad(info);
        ShowPadBadge();
    }

    private void ShowPadBadge()
    {
        bool show = _pad != null && Mode != ControllerUiMode.Off;
        PadBadge.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || _pad == null) return;
        PadBadgeText.Text = _controllerActive ? "Controller mode" : _pad.Count > 1 ? $"{_pad.Count} controllers" : "Controller";
        PadBadgeText.Foreground = PadBadgeGlyph.Foreground = Forms.Res(_controllerActive ? "AccentText" : "Muted");
        PadBadge.Background = Forms.Res(_controllerActive ? "AccentSoft" : "CardRaised");
        PadBadge.BorderBrush = _controllerActive ? Brushes.Transparent : Forms.Res("Rim");
        PadBattery.Content = _pad.Power == PadPower.Unknown ? null : BatteryIcon.For(_pad.Power);
        string battery = _pad.Power switch
        {
            PadPower.Wired => "Wired",
            PadPower.Full => "Battery full",
            PadPower.Medium => "Battery medium",
            PadPower.Low => "Battery low",
            PadPower.Empty => "Battery almost empty",
            _ => "Battery unknown",
        };
        string mode = Mode == ControllerUiMode.On ? "Controller layout is always on" : "Controller layout turns on when you use the controller";
        PadBadge.ToolTip = $"Controller {_pad.Slot + 1}. {battery}. {mode}; change it in Settings.";
    }

    // ---------------- Button prompts ----------------

    /// <summary>The prompt bar is always on show, like a console's; its caption steps aside on narrow windows.</summary>
    private void ApplyShortcutBarVisibility() => ShortcutBar.Visibility = Visibility.Visible;

    private bool? _promptsForPad;

    /// <summary>
    /// The bottom bar: what each button does right now, for what has focus and the page on show. It follows
    /// the input in use: Xbox buttons while a controller drives the app, keyboard keys otherwise.
    /// </summary>
    private void UpdatePrompts()
    {
        if (ShortcutPanel == null || HomeHost?.Content == null) return;
        var focused = Keyboard.FocusedElement as FrameworkElement;
        bool pad = _controllerActive;
        PadGlyphs.SetPadActive(pad);
        var prompts = pad ? PadPrompts(focused) : KeyPrompts(focused);

        ShortcutPanel.Children.Clear();
        foreach (var (button, label) in prompts)
        {
            var prompt = PadGlyphs.Prompt(button, label, keys: !pad);
            ShortcutPanel.Children.Add(!pad && KeyAction(button, focused) is { } action ? Clickable(prompt, action, label) : prompt);
        }

        InputGlyph.Text = pad ? "" : "";
        InputTitle.Text = pad ? "Xbox controller" : "Keyboard & mouse";
        InputHint.Text = pad ? "Move the mouse to switch" : Mode == ControllerUiMode.Off ? "Controller layout is off in Settings" : "Press a controller button to switch";
        if (_promptsForPad != pad)
        {
            // The bar glides over to the new set when the input changes.
            if (_promptsForPad != null)
            {
                Motion.Enter(ShortcutPanel, rise: 8, durationMs: 260);
                Motion.Enter(ShortcutCaption, rise: 8, durationMs: 260);
            }
            _promptsForPad = pad;
        }
        Dispatcher.BeginInvoke(FitShortcutBar, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnShortcutBarSized(object sender, SizeChangedEventArgs e) => FitShortcutBar();

    /// <summary>
    /// When the prompts need the room, the input caption keeps only its icon, so the two never run into each other.
    /// </summary>
    private void FitShortcutBar()
    {
        if (ShortcutBar.Child is not FrameworkElement dock || dock.ActualWidth <= 0) return;
        InputText.Visibility = Visibility.Visible;
        var infinite = new Size(double.PositiveInfinity, double.PositiveInfinity);
        ShortcutPanel.Measure(infinite);
        ShortcutCaption.Measure(infinite);
        double caption = ShortcutCaption.Visibility == Visibility.Visible ? ShortcutCaption.DesiredSize.Width : 0;
        double version = BrandVersion.Visibility == Visibility.Visible ? BrandVersion.ActualWidth + 18 : 0;
        bool roomy = ShortcutPanel.DesiredSize.Width + caption + version + 16 <= dock.ActualWidth;
        InputText.Visibility = roomy ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>What clicking a keyboard prompt does: the same as pressing the key, so the bar doubles as a toolbar.</summary>
    private Action? KeyAction(string keys, FrameworkElement? focused) => keys switch
    {
        "Enter" when focused != null => () => Press(focused),
        "Esc" => () =>
        {
            if (OverlayLayer.IsVisible) CloseOverlay();
            else if (QuickLayer.IsVisible) CloseQuickMenu();
            else if (LibraryHost.IsVisible) _library.HandleBack();
        },
        "Ctrl F" => () =>
        {
            if (!LibraryHost.IsVisible) ShowPage(NavLibrary);
            _library.FocusSearch();
        },
        "Ctrl N" => _library.ShowAddTools,
        "Ctrl G" => ToggleQuickMenu,
        "Ctrl Tab" => () => CyclePage(1),
        "F11" => () => OnToggleFullscreen(this, new RoutedEventArgs()),
        _ => null,
    };

    /// <summary>A prompt you can click: a soft highlight under the pointer, a hand cursor and a tooltip.</summary>
    private static FrameworkElement Clickable(FrameworkElement prompt, Action action, string label)
    {
        prompt.Margin = new Thickness(0);
        var wash = Forms.Res("HoverWash");
        var box = new Border
        {
            Child = prompt, Padding = new Thickness(8, 6, 10, 6), Margin = new Thickness(-8, 0, 14, 0), CornerRadius = new CornerRadius(8),
            Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = label, VerticalAlignment = VerticalAlignment.Center,
        };
        box.MouseEnter += (_, _) => box.Background = wash;
        box.MouseLeave += (_, _) => box.Background = Brushes.Transparent;
        box.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            action();
        };
        return box;
    }

    /// <summary>Keyboard shortcuts that do something right now (the same jobs as the pad buttons).</summary>
    private List<(string Button, string Label)> KeyPrompts(FrameworkElement? focused)
    {
        var prompts = new List<(string Button, string Label)>();
        if (OverlayLayer.IsVisible)
        {
            prompts.Add(("Enter", AcceptLabel(focused)));
            prompts.Add(("Esc", "Cancel"));
            return prompts;
        }
        if (QuickLayer.IsVisible)
        {
            prompts.Add(("Enter", AcceptLabel(focused)));
            prompts.Add(("Esc", "Close"));
            prompts.Add(("Ctrl G", "Close"));
            return prompts;
        }
        if (focused is ButtonBase or ListBoxItem or RadioButton or CheckBox) prompts.Add(("Enter", AcceptLabel(focused)));
        if (LibraryHost.IsVisible && (_library.ModalScope != null || _library.HasSearch)) prompts.Add(("Esc", BackLabel(focused)));
        if (LibraryHost.IsVisible && focused is ListBoxItem) prompts.Add(("Del", "Remove"));
        prompts.Add(("Ctrl F", "Search"));
        if (LibraryHost.IsVisible) prompts.Add(("Ctrl N", "Add game"));
        prompts.Add(("Ctrl G", "Quick menu"));
        prompts.Add(("Ctrl Tab", "Pages"));
        prompts.Add(("F11", _fullscreen ? "Leave full screen" : "Full screen"));
        return prompts;
    }

    // The confirm and back buttons: A and B, or swapped (Settings > Controller > Confirm with B).
    private static string Ok => ConfirmButtons.AcceptGlyph;
    private static string No => ConfirmButtons.CancelGlyph;

    private List<(string Button, string Label)> PadPrompts(FrameworkElement? focused)
    {
        var prompts = new List<(string Button, string Label)>();
        if (OverlayLayer.IsVisible)
        {
            if (_keyboard != null) prompts.AddRange(new[] { (Ok, "Type"), ("X", "Delete"), ("Y", "Space"), ("Menu", "Done"), (No, "Close") });
            else prompts.AddRange(new[] { (Ok, AcceptLabel(focused)), (No, "Cancel") });
        }
        else if (QuickLayer.IsVisible)
        {
            prompts.AddRange(new[] { (Ok, AcceptLabel(focused)), (No, "Close"), ("Y", "Close") });
        }
        else
        {
            prompts.Add((Ok, AcceptLabel(focused)));
            prompts.Add((No, BackLabel(focused)));
            if (LibraryHost.IsVisible && _library.ModalScope != null && _library.Selected is { } game)
            {
                prompts.Add(("X", "Edit art"));
                prompts.Add(("Y", game.Favorite ? "Unfavorite" : "Favorite"));
            }
            else if (LibraryHost.IsVisible)
            {
                prompts.Add(("X", "Search"));
                prompts.Add(("Y", "Add game"));
            }
            else
            {
                if (HomeHost.IsVisible) prompts.Add(("X", "Search"));
                prompts.Add(("Y", "Quick menu"));
            }
            if (LibraryHost.IsVisible) prompts.Add(("View", "Filter"));
            else if (StreamScroll.IsVisible) prompts.Add(("View", "Log filter"));
            else if (StatsHost.IsVisible) prompts.Add(("View", "Period"));
            prompts.Add(("LB RB", "Pages"));
            prompts.Add(("Menu", LibraryHost.IsVisible && _library.Selected != null ? "Game details" : _engine.Status.State switch
            {
                HostState.Streaming => "End stream",
                HostState.Waiting => "Stop server",
                HostState.Starting => "Starting…",
                _ => "Start server",
            }));
        }
        return prompts;
    }

    private string AcceptLabel(FrameworkElement? focused) => focused switch
    {
        null => "Select",
        ListBoxItem when LibraryHost.IsVisible => "Select game",
        CheckBox => "Toggle",
        ComboBox => "Choose",
        ComboBoxItem => "Select",
        TextBox => "Type",
        RadioButton => "Open",
        Slider => "Adjust",
        _ when AutomationProperties.GetName(focused) is { Length: > 0 and <= 28 } name => name,
        Button { Content: string text } when text.Length <= 28 => text,
        _ => "Select",
    };

    private string BackLabel(FrameworkElement? focused)
    {
        if (QuickLayer.IsVisible || (LibraryHost.IsVisible && _library.ModalScope != null)) return "Close";
        if (focused is TextBox { Text.Length: > 0 }) return "Clear";
        if (LibraryHost.IsVisible && _library.HasSearch) return "Clear search";
        return "Back";
    }

    // ---------------- Modals: confirm sheet and on-screen keyboard ----------------

    /// <summary>Menu button: start or stop the server, or end the stream, after a confirmation.</summary>
    private void ConfirmServerAction()
    {
        switch (_engine.Status.State)
        {
            case HostState.Streaming:
                ShowOverlay(new ConfirmSheet("End the stream?", "The phone disconnects. The server keeps running, so it can connect again.",
                    "End stream", "DangerAction", () => { CloseOverlay(); _engine.EndStream(); }, CloseOverlay));
                break;
            case HostState.Waiting:
                ShowOverlay(new ConfirmSheet("Stop the server?", "Phones can't connect until you start it again.",
                    "Stop server", "DangerAction", () => { CloseOverlay(); OnServerToggle(this, new RoutedEventArgs()); }, CloseOverlay));
                break;
            case HostState.Starting:
                NavSounds.Play(NavSounds.Cue.Edge);
                break;
            default:
                ShowOverlay(new ConfirmSheet("Start the server?", "Lets a phone connect with this PC's address and PIN.",
                    "Start server", "Primary", () => { CloseOverlay(); OnServerToggle(this, new RoutedEventArgs()); }, CloseOverlay));
                break;
        }
    }

    private void OpenKeyboard(TextBox box)
    {
        string name = AutomationProperties.GetName(box);
        _keyboard = new OnScreenKeyboard(box, name.Length > 0 ? name : "Type", CloseOverlay);
        ShowOverlay(_keyboard, _keyboard.FirstKey);
    }

    /// <summary>Shows a modal in the window. Focus is trapped inside it and goes back where it was when it closes.</summary>
    private void ShowOverlay(FrameworkElement content, FrameworkElement? firstFocus = null)
    {
        _focusBeforeOverlay = Keyboard.FocusedElement;
        OverlayHost.Content = content;
        OverlayLayer.Visibility = Visibility.Visible;
        CloseQuickMenu();
        Dispatcher.BeginInvoke(() =>
        {
            var target = firstFocus ?? (content as ConfirmSheet)?.Cancel ?? SpatialFocus.First(content);
            if (target != null) SpatialFocus.Focus(target);
            UpdatePrompts();
        }, DispatcherPriority.Loaded);
    }

    private void CloseOverlay()
    {
        if (!OverlayLayer.IsVisible) return;
        OverlayLayer.Visibility = Visibility.Collapsed;
        OverlayHost.Content = null;
        _keyboard = null;
        if (_focusBeforeOverlay is UIElement { IsVisible: true } previous) previous.Focus();
        _focusBeforeOverlay = null;
        UpdatePrompts();
    }

    private void OnOverlayScrimClick(object sender, MouseButtonEventArgs e) => CloseOverlay();

    // ---------------- Win32 ----------------

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT point);
}
