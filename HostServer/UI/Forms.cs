using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RemoteGameStreamer.Host.Automation;
using RemoteGameStreamer.Host.Network;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.UI;

/// <summary>One entry in a drop-down: what the user reads and the value it stands for.</summary>
public sealed record Choice(string Label, object? Value)
{
    public override string ToString() => Label;
}

public enum Tone { Neutral, Accent, Success, Warning, Danger }

/// <summary>A <see cref="Forms.MenuRow"/>: the button plus the texts that change.</summary>
public sealed record MenuItemRow(Button Button, TextBlock Label, TextBlock Value, TextBlock Trail, TextBlock? Hint)
{
    /// <summary>Shows a new value, in the accent when it's "on".</summary>
    public void Show(string value, bool highlight = false)
    {
        Value.Text = value;
        Value.Foreground = Forms.Res(highlight ? "AccentText" : "Muted");
    }
}

/// <summary>Builds the settings-style rows, cards, badges and callouts used by the pages and the game editor.</summary>
public static class Forms
{
    private const string RowsTag = "rows";
    private const string SeparatorTag = "sep";

    public static Brush Res(string key) => (Brush)Application.Current.FindResource(key);
    public static Style StyleOf(string key) => (Style)Application.Current.FindResource(key);

    // ---------------- Controls ----------------

    public static ComboBox Combo(IEnumerable<Choice> choices, object? selected, Action<object?> changed)
    {
        var items = choices.ToList();
        var box = new ComboBox { ItemsSource = items, MinWidth = 160 };
        box.SelectedItem = items.FirstOrDefault(c => Equals(c.Value, selected)) ?? items.FirstOrDefault();
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is Choice c) changed(c.Value);
        };
        return box;
    }

    /// <summary>An on/off switch with no label; the row around it carries the text.</summary>
    public static CheckBox Switch(bool value, Action<bool> changed, string? accessibleName = null)
    {
        var box = new CheckBox { IsChecked = value, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        if (accessibleName != null) System.Windows.Automation.AutomationProperties.SetName(box, accessibleName);
        box.Click += (_, _) => changed(box.IsChecked == true);
        return box;
    }

    /// <summary>A setting with a switch on the right. Clicking the label toggles it too.</summary>
    public static FrameworkElement Check(string label, bool value, Action<bool> changed, string? hint = null, UIElement? badge = null)
    {
        var box = Switch(value, changed, label);
        var row = Row(label, box, hint, badge: badge);
        if (row is SettingRow { Children.Count: > 0 } r && r.Children[0] is FrameworkElement text)
        {
            text.Cursor = System.Windows.Input.Cursors.Hand;
            text.MouseLeftButtonUp += (_, _) =>
            {
                if (!box.IsEnabled) return;
                box.IsChecked = box.IsChecked != true;
                changed(box.IsChecked == true);
            };
        }
        return row;
    }

    public static TextBlock Hint(string text) => new() { Text = text, Style = StyleOf("Hint"), Margin = new Thickness(0, 3, 0, 0) };

    /// <summary>Label and description on the left, control on the right (or underneath on narrow windows).</summary>
    public static FrameworkElement Row(string label, UIElement control, string? hint = null, bool wide = false, UIElement? badge = null)
    {
        var text = new StackPanel { Background = Brushes.Transparent };
        var title = new TextBlock { Text = label, Foreground = Res("Text"), FontSize = 13.5, TextWrapping = TextWrapping.Wrap };
        if (badge != null)
        {
            var head = new WrapPanel();
            title.Margin = new Thickness(0, 0, 8, 0);
            head.Children.Add(title);
            head.Children.Add(badge);
            text.Children.Add(head);
        }
        else text.Children.Add(title);
        if (hint != null) text.Children.Add(Hint(hint));

        if (control is FrameworkElement fe)
        {
            fe.VerticalAlignment = VerticalAlignment.Top;
            if (hint != null && fe.ToolTip == null && control is not CheckBox) fe.ToolTip = hint;
        }
        var row = new SettingRow { ControlWidth = wide ? 440 : 280 };
        row.Children.Add(text);
        row.Children.Add(control);
        return row;
    }

    /// <summary>Stacks rows with hairlines between them. Cards flatten these, so nested editors line up.</summary>
    public static StackPanel Rows(params UIElement[] items)
    {
        var stack = new StackPanel { Tag = RowsTag };
        foreach (var item in items)
        {
            if (stack.Children.Count > 0)
                stack.Children.Add(new Border { Height = 1, Background = Res("Rim"), Margin = new Thickness(0, 14, 0, 14), Tag = SeparatorTag });
            stack.Children.Add(item);
        }
        return stack;
    }

    private static IEnumerable<UIElement> Flatten(IEnumerable<UIElement> content)
    {
        foreach (var c in content)
        {
            if (c is StackPanel { Tag: RowsTag } rows)
            {
                var children = rows.Children.Cast<UIElement>().ToList();
                rows.Children.Clear();
                foreach (var child in Flatten(children.Where(x => x is not Border { Tag: SeparatorTag })))
                    yield return child;
            }
            else yield return c;
        }
    }

    private static StackPanel Header(string title, string? subtitle)
    {
        var head = new StackPanel();
        head.Children.Add(new TextBlock { Text = title, Foreground = Res("Text"), FontSize = 19, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (subtitle != null) head.Children.Add(new TextBlock { Text = subtitle, Foreground = Res("Muted"), FontSize = 13.5, Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap });
        return head;
    }

    public static Border Card(string title, string? subtitle, params UIElement[] content)
    {
        var stack = new StackPanel();
        stack.Children.Add(Header(title, subtitle));
        var items = Flatten(content).ToArray();
        if (items.Length > 0)
        {
            var body = Rows(items);
            body.Margin = new Thickness(0, 18, 0, 0);
            stack.Children.Add(body);
        }
        return new Border { Style = StyleOf("CardBorder"), Padding = new Thickness(26, 24, 26, 24), Margin = new Thickness(0, 0, 0, 16), Child = stack };
    }

    /// <summary>A card whose body opens and closes from its header. Works with a controller: the header is a button.</summary>
    public static Border CollapsibleCard(string title, string? subtitle, bool startOpen, params UIElement[] content)
    {
        var chevron = new TextBlock { FontFamily = (FontFamily)Application.Current.FindResource("Icons"), FontSize = 12, Foreground = Res("Muted"), VerticalAlignment = VerticalAlignment.Center };
        var head = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(chevron, Dock.Right);
        head.Children.Add(chevron);
        head.Children.Add(Header(title, subtitle));

        var body = Rows(Flatten(content).ToArray());
        body.Margin = new Thickness(0, 18, 0, 0);

        var toggle = new Button { Style = StyleOf("Ghost"), Content = head, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0), Margin = new Thickness(-4) };
        void Apply(bool open)
        {
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            chevron.Text = open ? "" : "";
            System.Windows.Automation.AutomationProperties.SetName(toggle, $"{title}, {(open ? "expanded" : "collapsed")}");
        }
        Apply(startOpen);
        toggle.Click += (_, _) => Apply(body.Visibility != Visibility.Visible);

        var stack = new StackPanel();
        stack.Children.Add(toggle);
        stack.Children.Add(body);
        return new Border { Style = StyleOf("CardBorder"), Margin = new Thickness(0, 0, 0, 16), Child = stack };
    }

    public static (Brush Back, Brush Fore, Brush Edge) Colors(Tone tone) => tone switch
    {
        Tone.Success => (Res("SuccessSoft"), Res("SuccessText"), Res("Success")),
        Tone.Warning => (Res("WarningSoft"), Res("WarningText"), Res("Warning")),
        Tone.Danger => (Res("DangerSoft"), Res("DangerText"), Res("Danger")),
        Tone.Accent => (Res("AccentSoft"), Res("AccentText"), Res("Accent")),
        _ => (Res("CardRaised"), Res("Muted"), Res("Rim")),
    };

    /// <summary>A small rounded label, such as "Ready" or "Driver not installed".</summary>
    public static Border Badge(string text, Tone tone)
    {
        var (back, fore, _) = Colors(tone);
        return new Border
        {
            Background = back, CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 1, 7, 2), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = text, Foreground = fore, FontSize = 11, FontWeight = FontWeights.SemiBold },
        };
    }

    /// <summary>A tinted notice with an icon, text and optional buttons.</summary>
    public static Border Callout(string glyph, string text, Tone tone, params UIElement[] actions)
    {
        var (back, fore, edge) = Colors(tone);
        var edgeBrush = edge.CloneCurrentValue();
        edgeBrush.Opacity = 0.35;
        var icon = new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("Icons"), FontSize = 15, Foreground = fore, Margin = new Thickness(0, 1, 12, 0), VerticalAlignment = VerticalAlignment.Top };
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = text, Foreground = Res("Text"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 18 });
        if (actions.Length > 0)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (var a in actions)
            {
                if (a is FrameworkElement fe) fe.Margin = new Thickness(0, 0, 8, 0);
                row.Children.Add(a);
            }
            body.Children.Add(row);
        }
        var dock = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        dock.Children.Add(body);
        return new Border { Background = back, BorderBrush = edgeBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 12, 14, 12), Child = dock };
    }

    /// <summary>Icon glyph followed by text, for button content.</summary>
    public static StackPanel IconText(string glyph, string text, double gap = 8)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("Icons"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, gap, 0) });
        p.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return p;
    }

    public static Button Button(string text, Action click, bool primary = false, string? style = null, string? glyph = null)
    {
        var b = new Button
        {
            Content = glyph != null ? IconText(glyph, text) : text,
            Style = StyleOf(style ?? (primary ? "Primary" : "Action")),
            Padding = new Thickness(14, 7, 14, 7),
            Margin = new Thickness(0, 0, 8, 0),
        };
        if (glyph != null) System.Windows.Automation.AutomationProperties.SetName(b, text);
        b.Click += (_, _) => click();
        return b;
    }

    // ---------------- Console menu rows ----------------

    /// <summary>A small capitals heading over a group of menu rows ("STREAM", "SESSION &amp; SYSTEM").</summary>
    public static TextBlock MenuSection(string text) => new()
    {
        Text = text.ToUpperInvariant(), Foreground = Res("Dim"), FontSize = 11, FontWeight = FontWeights.Bold,
        Margin = new Thickness(16, 18, 0, 6),
    };

    /// <summary>
    /// "Label ...... value ›" as one focusable row. <paramref name="trail"/> is "›" for a choice, "→" for
    /// a jump to somewhere else, or empty. Change <see cref="MenuItemRow.Value"/> to update what it shows.
    /// </summary>
    public static MenuItemRow MenuRow(string label, string value, Action? click, string trail = "›", string? hint = null)
    {
        var valueText = new TextBlock { Text = value, Foreground = Res("Muted"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 240 };
        var trailText = new TextBlock { Text = trail, Foreground = Res(trail == "→" ? "AccentText" : "Muted"), FontSize = 15, Margin = new Thickness(trail.Length > 0 ? 10 : 0, -1, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(valueText);
        right.Children.Add(trailText);
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 9, 14, 9) };
        var labelText = new TextBlock { Text = label, Foreground = Res("Text"), FontSize = 14.5, TextTrimming = TextTrimming.CharacterEllipsis };
        left.Children.Add(labelText);
        TextBlock? hintText = null;
        if (hint != null)
        {
            hintText = new TextBlock { Text = hint, Foreground = Res("Dim"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
            left.Children.Add(hintText);
        }
        var dock = new DockPanel();
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);
        dock.Children.Add(left);
        var button = new Button { Style = StyleOf("MenuRow"), Content = dock };
        System.Windows.Automation.AutomationProperties.SetName(button, label);
        if (click != null) button.Click += (_, _) => click();
        return new MenuItemRow(button, labelText, valueText, trailText, hintText);
    }

    /// <summary>
    /// A value row that steps through <paramref name="choices"/>: A / Enter / click moves to the next,
    /// Left / Right (keyboard or controller) step either way. A current value that isn't in the list is
    /// shown with <paramref name="otherLabel"/> and kept until a choice is made.
    /// </summary>
    public static MenuItemRow ChoiceRow<T>(string label, IReadOnlyList<(string Label, T Value)> choices, Func<T> get, Action<T> set,
        string? hint = null, Func<T, string>? otherLabel = null, Func<T, bool>? highlight = null)
    {
        MenuItemRow? row = null;
        int Index() => choices.ToList().FindIndex(c => EqualityComparer<T>.Default.Equals(c.Value, get()));
        void Show()
        {
            int i = Index();
            row!.Show(i >= 0 ? choices[i].Label : otherLabel?.Invoke(get()) ?? "Custom", highlight?.Invoke(get()) ?? false);
        }
        void Step(int step)
        {
            int i = Index();
            int next = i < 0 ? (step > 0 ? 0 : choices.Count - 1) : ((i + step) % choices.Count + choices.Count) % choices.Count;
            set(choices[next].Value);
            Show();
        }
        row = MenuRow(label, "", () => Step(1), "‹ ›", hint);
        row.Trail.FontSize = 13;
        SpatialFocus.SetStepper(row.Button, Step);
        row.Button.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is System.Windows.Input.Key.Left or System.Windows.Input.Key.Right)
            {
                Step(e.Key == System.Windows.Input.Key.Right ? 1 : -1);
                e.Handled = true;
            }
        };
        Show();
        return row;
    }

    /// <summary>An On / Off row.</summary>
    public static MenuItemRow ToggleRow(string label, Func<bool> get, Action<bool> set, string? hint = null) =>
        ChoiceRow(label, new[] { ("Off", false), ("On", true) }, get, set, hint, highlight: v => v);

    /// <summary>A card of menu rows in the console style: title and subtitle, then the rows edge to edge.</summary>
    public static Border MenuCard(string title, string? subtitle, params UIElement[] rows)
    {
        var stack = new StackPanel();
        // Title and subtitle line up with the row labels (card 10 + row 16), with the same gap under the header
        // whether or not there is a subtitle; rows sit 4 px apart so a focused row never touches its neighbour.
        stack.Children.Add(new TextBlock { Text = title, Foreground = Res("Text"), FontSize = 19, FontWeight = FontWeights.SemiBold, Margin = new Thickness(16, 12, 16, subtitle == null ? 14 : 0) });
        if (subtitle != null) stack.Children.Add(new TextBlock { Text = subtitle, Foreground = Res("Muted"), FontSize = 13.5, Margin = new Thickness(16, 5, 16, 14), TextWrapping = TextWrapping.Wrap, LineHeight = 19 });
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0 && rows[i] is FrameworkElement fe && fe.Margin == default) fe.Margin = new Thickness(0, 4, 0, 0);
            stack.Children.Add(rows[i]);
        }
        return new Border { Style = StyleOf("CardBorder"), Padding = new Thickness(10, 12, 10, 12), Child = stack };
    }

    public static StackPanel Horizontal(params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    // ---------------- Stream profile ----------------

    /// <summary>Drop-downs for a stream profile. <paramref name="unsetLabel"/> names what an unset field falls back to.</summary>
    public static UIElement ProfileEditor(StreamProfile p, string unsetLabel, Action changed) => Rows(
        Row("Resolution", Combo(new[]
        {
            new Choice(unsetLabel, null), new Choice("720p", 720), new Choice("1080p", 1080),
            new Choice("1440p", 1440), new Choice("Native (up to 4K)", 2160),
        }, p.MaxHeight, v => { p.MaxHeight = (int?)v; changed(); }), "Highest stream height. Larger desktops are scaled down."),
        Row("Frame rate cap", Combo(
            new[] { new Choice(unsetLabel, null) }.Concat(new[] { 30, 60, 90, 120, 144, 165, 240 }.Select(f => new Choice($"{f} FPS", f))),
            p.Fps, v => { p.Fps = (int?)v; changed(); }), "The stream can't run faster than the monitor's refresh rate."),
        Row("Bitrate", Combo(
            new[] { new Choice(unsetLabel, null) }.Concat(new[] { 10, 20, 30, 50, 80, 100, 150, 200, 300, 500, 1000 }.Select(b => new Choice($"{b} Mbps", b))),
            p.BitrateMbps, v => { p.BitrateMbps = (int?)v; changed(); }), "Lower it if the picture breaks up on weak Wi-Fi."),
        Row("Video codec", Combo(new[]
        {
            new Choice(unsetLabel, null), new Choice("H.264 (works everywhere)", VideoCodec.H264),
            new Choice("HEVC", VideoCodec.Hevc), new Choice("AV1 (newest GPUs)", VideoCodec.Av1),
        }, p.Codec, v => { p.Codec = (VideoCodec?)v; changed(); }), "Only steps down from what the phone asks for, because the phone may not decode a newer codec."),
        Row("Playback on the phone", Combo(new[]
        {
            new Choice(unsetLabel, null), new Choice("Smooth", PlaybackMode.Smooth), new Choice("Lowest latency", PlaybackMode.LowestLatency),
        }, p.Playback, v => { p.Playback = (PlaybackMode?)v; changed(); }), "Smooth paces frames evenly; lowest latency shows each frame as soon as it arrives. Needs OmniDeck 1.1 or later on the phone."));

    // ---------------- Display and sound automation ----------------

    private static readonly (string Label, int W, int H)[] Sizes =
    {
        ("1280×720 (16:9)", 1280, 720), ("1920×1080 (16:9)", 1920, 1080), ("2560×1440 (16:9)", 2560, 1440),
        ("3840×2160 (16:9)", 3840, 2160), ("1920×1200 (16:10)", 1920, 1200), ("2340×1080 (19.5:9 phone)", 2340, 1080),
        ("2400×1080 (20:9 phone)", 2400, 1080), ("3200×1440 (20:9 phone)", 3200, 1440), ("2560×1080 (21:9)", 2560, 1080),
    };

    public static UIElement AutomationEditor(AutomationOptions o, Action changed)
    {
        TextBox SizeBox(int value, string name)
        {
            var box = new TextBox { Text = value.ToString(), ToolTip = "640–7680 wide, 360–4320 high" };
            SpatialFocus.SetStep(box, 8); // controller Left/Right nudge the size
            System.Windows.Automation.AutomationProperties.SetName(box, name);
            return box;
        }
        var width = SizeBox(o.Width, "Display width");
        var height = SizeBox(o.Height, "Display height");
        void ReadSize()
        {
            bool okW = int.TryParse(width.Text, out int w) && w is >= 640 and <= 7680;
            bool okH = int.TryParse(height.Text, out int h) && h is >= 360 and <= 4320;
            width.ClearValue(Control.BorderBrushProperty);
            height.ClearValue(Control.BorderBrushProperty);
            if (!okW) width.BorderBrush = Res("Danger");
            if (!okH) height.BorderBrush = Res("Danger");
            if (!okW || !okH) return;
            o.Width = w;
            o.Height = h;
            changed();
        }
        width.LostFocus += (_, _) => ReadSize();
        height.LostFocus += (_, _) => ReadSize();

        var preset = Combo(new[] { new Choice("Custom size", null) }.Concat(Sizes.Select(s => new Choice(s.Label, (s.W, s.H)))),
            Sizes.Any(s => s.W == o.Width && s.H == o.Height) ? (o.Width, o.Height) : null,
            v =>
            {
                if (v is ValueTuple<int, int> size)
                {
                    width.Text = size.Item1.ToString();
                    height.Text = size.Item2.ToString();
                    ReadSize();
                }
            });
        var sizeGrid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        sizeGrid.ColumnDefinitions.Add(new ColumnDefinition());
        sizeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        sizeGrid.ColumnDefinitions.Add(new ColumnDefinition());
        var times = new TextBlock { Text = "×", Foreground = Res("Muted"), Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(times, 1);
        Grid.SetColumn(height, 2);
        sizeGrid.Children.Add(width);
        sizeGrid.Children.Add(times);
        sizeGrid.Children.Add(height);
        var sizeControl = new StackPanel();
        sizeControl.Children.Add(preset);
        sizeControl.Children.Add(sizeGrid);

        var refresh = Combo(new[] { new Choice("Keep current", 0) }.Concat(new[] { 60, 90, 120, 144, 165, 240 }.Select(hz => new Choice($"{hz} Hz", hz))),
            o.RefreshHz, v => { o.RefreshHz = (int)v!; changed(); });

        var vdd = DisplayControl.FindVirtualDisplay();
        var vddBadge = vdd.State switch
        {
            VirtualDisplayState.Ready => Badge("Driver ready", Tone.Success),
            VirtualDisplayState.InstalledButOff => Badge("Driver off", Tone.Warning),
            _ => Badge("Driver not installed", Tone.Warning),
        };

        var devices = AudioControl.OutputDevices();
        var deviceBox = Combo(devices.Select(d => new Choice(d.Name, d.Id)), o.AudioDeviceId, v =>
        {
            o.AudioDeviceId = v as string;
            o.AudioDeviceName = devices.FirstOrDefault(d => d.Id == o.AudioDeviceId)?.Name;
            changed();
        });
        if (devices.Count == 0) deviceBox.ItemsSource = new[] { new Choice("No sound outputs found", null) };
        deviceBox.IsEnabled = o.Audio == AudioAction.RouteToDevice && devices.Count > 0;
        var sound = Combo(new[]
        {
            new Choice("Leave it alone", AudioAction.None),
            new Choice("Mute the PC speakers", AudioAction.MutePc),
            new Choice("Play on another device", AudioAction.RouteToDevice),
        }, o.Audio, v =>
        {
            o.Audio = (AudioAction)v!;
            deviceBox.IsEnabled = o.Audio == AudioAction.RouteToDevice && devices.Count > 0;
            if (o.Audio == AudioAction.RouteToDevice && o.AudioDeviceId == null && deviceBox.SelectedItem is Choice { Value: string id } c)
            {
                o.AudioDeviceId = id;
                o.AudioDeviceName = c.Label;
            }
            changed();
        });

        return Rows(
            Check("Change the display mode while streaming", o.ChangeDisplayMode, v => { o.ChangeDisplayMode = v; changed(); },
                "Switches the streamed display to the size and refresh rate below while the phone is connected."),
            Row("Display size", sizeControl, "Phone sizes (20:9 and similar) fill the phone screen without black bars. Also used for the virtual display."),
            Row("Refresh rate", refresh),
            Check("Stream a virtual display when one is turned on", o.UseVirtualDisplay, v => { o.UseVirtualDisplay = v; changed(); },
                vdd.Describe() + " Works with Virtual Display Driver, Parsec VDD and similar drivers, which you install separately.", vddBadge),
            Row("PC sound", sound, "On some PCs muting also silences the stream. If so, choose \"Play on another device\" and pick an output nobody listens to (for example a virtual audio cable)."),
            Row("Other device", deviceBox, "Used when PC sound is set to play on another device."),
            Callout("", "Everything is put back when the stream ends. If the PC crashes mid-stream, it's put back the next time OmniDeck starts.", Tone.Accent));
    }
}
