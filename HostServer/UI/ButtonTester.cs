using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using RemoteGameStreamer.Host.Input;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// A live picture of an Xbox controller: bumpers, triggers (filling as they're squeezed), View / Menu,
/// both sticks (the dot follows the stick, the ring lights on a click), the d-pad and A / B / X / Y.
/// Fed from <see cref="ControllerNavigator.SnapshotChanged"/>; read-only.
/// </summary>
public sealed class ButtonTester : Border
{
    private const double StickSize = 92, StickDot = 22;

    private readonly Dictionary<PadButtons, Border> _buttons = new();
    private readonly Border _lt, _rt;
    private readonly Border _ltFill = new(), _rtFill = new();
    private readonly Ellipse _leftRing, _rightRing;
    private readonly TranslateTransform _leftDot = new(), _rightDot = new();
    private readonly TextBlock _signal = new() { FontSize = 11.5, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _hint = new() { FontSize = 13, Foreground = Forms.Res("Muted"), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

    public ButtonTester()
    {
        var top = new UniformGrid { Columns = 6, Margin = new Thickness(0, 0, 0, 22) };
        _lt = Trigger("LT", _ltFill);
        top.Children.Add(_lt);
        top.Children.Add(Chip("LB", PadButtons.LeftShoulder));
        top.Children.Add(Chip("View", PadButtons.Back));
        top.Children.Add(Chip("Menu", PadButtons.Start));
        top.Children.Add(Chip("RB", PadButtons.RightShoulder));
        _rt = Trigger("RT", _rtFill);
        top.Children.Add(_rt);

        var middle = new UniformGrid { Columns = 4 };
        middle.Children.Add(Stick("L", out _leftRing, _leftDot));
        middle.Children.Add(DPad());
        middle.Children.Add(FaceButtons());
        middle.Children.Add(Stick("R", out _rightRing, _rightDot));

        var body = new StackPanel();
        body.Children.Add(top);
        body.Children.Add(middle);
        var guide = Chip("Xbox", PadButtons.Guide);
        guide.HorizontalAlignment = HorizontalAlignment.Center;
        guide.Margin = new Thickness(0, 18, 0, 0);
        guide.MinWidth = 70;
        body.Children.Add(guide);
        body.Children.Add(new Border { Height = 1, Background = Forms.Res("Rim"), Margin = new Thickness(0, 20, 0, 14) });
        body.Children.Add(_signal);
        body.Children.Add(_hint);
        Child = body;
        Show(PadSnapshot.Disconnected);
    }

    private static Brush Idle => Forms.Res("CardRaised");

    private Border Chip(string label, PadButtons button)
    {
        var chip = new Border
        {
            Background = Idle, BorderBrush = Forms.Res("RimStrong"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9),
            MinHeight = 36, Margin = new Thickness(4, 0, 4, 0),
            Child = new TextBlock { Text = label, Foreground = Forms.Res("TabText"), FontSize = 12.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        _buttons[button] = chip;
        return chip;
    }

    private static Border Trigger(string label, Border fill)
    {
        fill.Background = Forms.Res("AccentSoft");
        fill.HorizontalAlignment = HorizontalAlignment.Left;
        fill.Width = 0;
        fill.CornerRadius = new CornerRadius(8);
        var grid = new Grid();
        grid.Children.Add(fill);
        grid.Children.Add(new TextBlock { Text = label, Foreground = Forms.Res("TabText"), FontSize = 12.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        return new Border { Background = Idle, BorderBrush = Forms.Res("RimStrong"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), MinHeight = 36, Margin = new Thickness(4, 0, 4, 0), Child = grid, ClipToBounds = true };
    }

    private Grid Stick(string label, out Ellipse ring, TranslateTransform dot)
    {
        ring = new Ellipse { Width = StickSize, Height = StickSize, Stroke = Forms.Res("RimStrong"), StrokeThickness = 2, Fill = Forms.Res("CardRaised") };
        var knob = new Ellipse { Width = StickDot, Height = StickDot, Fill = Forms.Res("Muted"), RenderTransform = dot };
        var grid = new Grid { Width = StickSize, Height = StickSize, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(ring);
        grid.Children.Add(knob);
        grid.Children.Add(new TextBlock { Text = label, Foreground = Forms.Res("Dim"), FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, -20) });
        return grid;
    }

    private Grid DPad()
    {
        var grid = new Grid { Width = 96, Height = 96, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 3; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition());
        }
        void Add(PadButtons button, int row, int col, string arrow)
        {
            var b = new Border
            {
                Background = Idle, BorderBrush = Forms.Res("RimStrong"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Margin = new Thickness(1),
                Child = new TextBlock { Text = arrow, FontFamily = (FontFamily)Application.Current.FindResource("Icons"), FontSize = 9, Foreground = Forms.Res("TabText"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            Grid.SetRow(b, row);
            Grid.SetColumn(b, col);
            grid.Children.Add(b);
            _buttons[button] = b;
        }
        Add(PadButtons.DpadUp, 0, 1, "");
        Add(PadButtons.DpadLeft, 1, 0, "");
        Add(PadButtons.DpadRight, 1, 2, "");
        Add(PadButtons.DpadDown, 2, 1, "");
        var centre = new Border { Background = Idle, Margin = new Thickness(1) };
        Grid.SetRow(centre, 1);
        Grid.SetColumn(centre, 1);
        grid.Children.Add(centre);
        return grid;
    }

    private Grid FaceButtons()
    {
        var grid = new Grid { Width = 104, Height = 104, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        void Add(PadButtons button, string label, HorizontalAlignment h, VerticalAlignment v)
        {
            var b = new Border
            {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = Idle, BorderBrush = PadGlyphs.FaceBrush(label), BorderThickness = new Thickness(1.5),
                HorizontalAlignment = h, VerticalAlignment = v,
                Child = new TextBlock { Text = label, Foreground = PadGlyphs.FaceBrush(label), FontSize = 13, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -1, 0, 0) },
            };
            grid.Children.Add(b);
            _buttons[button] = b;
        }
        Add(PadButtons.Y, "Y", HorizontalAlignment.Center, VerticalAlignment.Top);
        Add(PadButtons.X, "X", HorizontalAlignment.Left, VerticalAlignment.Center);
        Add(PadButtons.B, "B", HorizontalAlignment.Right, VerticalAlignment.Center);
        Add(PadButtons.A, "A", HorizontalAlignment.Center, VerticalAlignment.Bottom);
        return grid;
    }

    /// <summary>Lights what's pressed. Call on the UI thread.</summary>
    public void Show(PadSnapshot s)
    {
        foreach (var (button, chip) in _buttons)
        {
            bool on = (s.Buttons & button) != 0;
            // Face buttons light in their own Xbox colour; everything else in the accent.
            string l = button switch { PadButtons.A => "A", PadButtons.B => "B", PadButtons.X => "X", PadButtons.Y => "Y", _ => "" };
            var face = PadGlyphs.FaceBrush(l);
            chip.Background = on ? face ?? Forms.Res("Accent") : Idle;
            chip.BorderBrush = face ?? (on ? Forms.Res("Accent") : Forms.Res("RimStrong"));
            if (chip.Child is TextBlock t) t.Foreground = face != null ? (on ? (l == "Y" ? Brushes.Black : Brushes.White) : face) : Forms.Res(on ? "OnAccent" : "TabText");
        }
        SetTrigger(_lt, _ltFill, s.LeftTrigger);
        SetTrigger(_rt, _rtFill, s.RightTrigger);
        SetStick(_leftRing, _leftDot, s.LeftX, s.LeftY, (s.Buttons & PadButtons.LeftThumb) != 0);
        SetStick(_rightRing, _rightDot, s.RightX, s.RightY, (s.Buttons & PadButtons.RightThumb) != 0);

        bool live = s.Connected && (s.Buttons != PadButtons.None || Math.Abs(s.LeftX) > 0.1 || Math.Abs(s.LeftY) > 0.1 || Math.Abs(s.RightX) > 0.1 ||
                                    Math.Abs(s.RightY) > 0.1 || s.LeftTrigger > 0.05 || s.RightTrigger > 0.05);
        _signal.Text = !s.Connected ? "NO INPUT SIGNAL" : live ? "INPUT LIVE" : "CONTROLLER READY";
        _signal.Foreground = Forms.Res(!s.Connected ? "Dim" : "AccentText");
        _hint.Text = !s.Connected
            ? "Connect a controller, or pair your phone and use its controller. Then press a button or move a stick to see it here."
            : "Press a button or move a stick to see its input here. OmniDeck only reads the controller; games see the same presses.";
    }

    private static void SetTrigger(Border chip, Border fill, double value)
    {
        double width = chip.ActualWidth > 2 ? chip.ActualWidth - 2 : 0;
        fill.Width = Math.Clamp(value, 0, 1) * width;
        fill.Background = Forms.Res(value > 0.95 ? "Accent" : "AccentSoft");
    }

    private static void SetStick(Ellipse ring, TranslateTransform dot, double x, double y, bool clicked)
    {
        double travel = (StickSize - StickDot) / 2 - 4;
        dot.X = Math.Clamp(x, -1, 1) * travel;
        dot.Y = -Math.Clamp(y, -1, 1) * travel;
        ring.Stroke = Forms.Res(clicked ? "Accent" : Math.Abs(x) > 0.1 || Math.Abs(y) > 0.1 ? "AccentHover" : "RimStrong");
        ring.StrokeThickness = clicked ? 3 : 2;
    }
}
