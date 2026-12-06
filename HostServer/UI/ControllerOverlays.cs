using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// A small on-screen keyboard for typing into a search box with a controller. Letters go straight into
/// the box, so results filter as you type. X deletes, Y adds a space, Menu or Done closes.
/// </summary>
public sealed class OnScreenKeyboard : Border
{
    private static readonly string[] Rows = { "1234567890", "qwertyuiop", "asdfghjkl'", "zxcvbnm-.:" };

    private readonly TextBox _target;
    private readonly TextBlock _preview = new() { FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Action _close;

    public OnScreenKeyboard(TextBox target, string title, Action close)
    {
        _target = target;
        _close = close;
        Style = Forms.StyleOf("CardBorder");
        Padding = new Thickness(18, 16, 18, 18);
        Width = 560;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Contained);

        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = title, Style = Forms.StyleOf("SectionTitle") });
        var field = new Border
        {
            Background = Forms.Res("Page"), BorderBrush = Forms.Res("Accent"), BorderThickness = new Thickness(1), CornerRadius = (CornerRadius)Application.Current.Resources["TileRadius"],
            Padding = new Thickness(12, 0, 12, 0), Height = 44, Margin = new Thickness(0, 10, 0, 12), Child = _preview,
        };
        body.Children.Add(field);

        foreach (string row in Rows)
        {
            var line = new UniformGrid { Rows = 1, Columns = row.Length, Margin = new Thickness(0, 0, 0, 6) };
            foreach (char c in row) line.Children.Add(Key(c.ToString(), () => Type(c.ToString())));
            body.Children.Add(line);
        }
        var actions = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        AddAction(actions, 0, Key("Space", Space, glyph: ""));
        AddAction(actions, 1, Key("Delete", Backspace, glyph: ""));
        AddAction(actions, 2, Key("Clear", () => { _target.Clear(); Refresh(); }));
        var done = Key("Done", () => _close(), glyph: "");
        done.Style = Forms.StyleOf("Primary");
        AddAction(actions, 3, done);
        body.Children.Add(actions);

        var hints = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        hints.Children.Add(PadGlyphs.Prompt(PadGlyphs.OkToken, "Type"));
        hints.Children.Add(PadGlyphs.Prompt("X", "Delete"));
        hints.Children.Add(PadGlyphs.Prompt("Y", "Space"));
        hints.Children.Add(PadGlyphs.Prompt("Menu", "Done"));
        hints.Children.Add(PadGlyphs.Prompt(PadGlyphs.BackToken, "Close"));
        body.Children.Add(hints);
        Child = body;
        Refresh();
    }

    private static void AddAction(Grid grid, int column, Button button)
    {
        Grid.SetColumn(button, column);
        button.Margin = new Thickness(column == 0 ? 0 : 6, 0, 0, 0);
        grid.Children.Add(button);
    }

    private Button Key(string label, Action press, string? glyph = null)
    {
        var button = glyph != null ? Forms.Button(label, press, glyph: glyph) : Forms.Button(label, press);
        button.MinHeight = 44;
        button.Padding = new Thickness(0);
        button.Margin = new Thickness(0, 0, 6, 0);
        button.FontSize = 15;
        AutomationProperties.SetName(button, label == " " ? "Space" : label);
        return button;
    }

    private void Type(string text)
    {
        _target.Text += text;
        Refresh();
    }

    public void Space() => Type(" ");

    public void Backspace()
    {
        if (_target.Text.Length == 0) return;
        _target.Text = _target.Text[..^1];
        Refresh();
    }

    private void Refresh()
    {
        _target.CaretIndex = _target.Text.Length;
        _preview.Text = _target.Text.Length > 0 ? _target.Text + "▏" : "Start typing…";
        _preview.Foreground = Forms.Res(_target.Text.Length > 0 ? "Text" : "Dim");
    }

    /// <summary>Key to focus first: the "a" key, in the middle of the board.</summary>
    public FrameworkElement? FirstKey => (Child as StackPanel)?.Children.OfType<UniformGrid>().Skip(2).FirstOrDefault()?.Children.OfType<FrameworkElement>().FirstOrDefault();
}

/// <summary>A small "are you sure?" sheet. The safe choice (Cancel) gets focus first.</summary>
public sealed class ConfirmSheet : Border
{
    public Button Cancel { get; }

    public ConfirmSheet(string title, string text, string confirmLabel, string confirmStyle, Action confirm, Action cancel)
    {
        Style = Forms.StyleOf("CardBorder");
        Padding = new Thickness(22, 18, 22, 18);
        MaxWidth = 440;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Contained);

        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = title, Style = Forms.StyleOf("SectionTitle"), FontSize = 17 });
        body.Children.Add(new TextBlock { Text = text, Style = Forms.StyleOf("Hint"), FontSize = 13, Margin = new Thickness(0, 6, 0, 18) });
        var ok = Forms.Button(confirmLabel, confirm);
        ok.Style = Forms.StyleOf(confirmStyle);
        ok.MinWidth = 120;
        Cancel = Forms.Button("Cancel", cancel);
        Cancel.MinWidth = 100;
        Cancel.Margin = new Thickness(8, 0, 0, 0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(Cancel);
        body.Children.Add(buttons);
        Child = body;
        AutomationProperties.SetName(this, title);
    }
}

/// <summary>Draws a battery with 0–4 bars, or a plug for wired pads.</summary>
public static class BatteryIcon
{
    public static FrameworkElement For(Input.PadPower power)
    {
        if (power == Input.PadPower.Wired)
            return new TextBlock { Text = "", FontFamily = (FontFamily)Application.Current.Resources["Icons"], FontSize = 12, Foreground = Forms.Res("Muted"), VerticalAlignment = VerticalAlignment.Center };
        int bars = power switch { Input.PadPower.Full => 4, Input.PadPower.Medium => 2, Input.PadPower.Low => 1, _ => 0 };
        Brush fill = Forms.Res(power is Input.PadPower.Low or Input.PadPower.Empty ? "Danger" : "Success");
        var cells = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(1.5) };
        for (int i = 0; i < 4; i++)
            cells.Children.Add(new Border { Width = 3, Height = 6, Margin = new Thickness(0, 0, i < 3 ? 1 : 0, 0), Background = i < bars ? fill : Brushes.Transparent });
        var shell = new Border { BorderBrush = Forms.Res("Muted"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Child = cells };
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(shell);
        row.Children.Add(new Border { Width = 2, Height = 4, Background = Forms.Res("Muted"), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }
}
