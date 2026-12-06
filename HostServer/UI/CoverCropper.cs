using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using RemoteGameStreamer.Host.Library;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// Frames a cover picture twice, independently: the library poster and the details banner each have their
/// own drag (move), scroll / slider / + and − (zoom), arrow keys (nudge) and Home (reset). Both previews are
/// drawn by <see cref="CoverImages"/> at the shape the app shows them, so what you frame is what you get.
/// </summary>
public sealed class CoverCropper : Grid
{
    /// <summary>The library grid poster: width ÷ height (the tile picture is 0.94 as tall as it is wide).</summary>
    public const double LibraryAspect = 1 / 0.94;
    /// <summary>The cover on a game's own page (2:3).</summary>
    public const double PosterAspect = 2.0 / 3.0;

    private readonly Frame _poster;
    private readonly Frame _banner;
    private BitmapSource? _image;

    /// <summary>Buttons the editor adds under the previews (choose picture, use program icon).</summary>
    public StackPanel Actions { get; } = new();

    /// <summary>Raised whenever either framing changes.</summary>
    public event Action? Changed;

    public CoverCropper()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _poster = new Frame(this, "LIBRARY POSTER", "The grid in your library", LibraryAspect, 210);
        _banner = new Frame(this, "DETAILS BANNER", "The game's page and the Home banner", PosterAspect, 176);
        Children.Add(_poster.Column);
        SetColumn(_banner.Column, 2);
        Children.Add(_banner.Column);

        var hint = new TextBlock
        {
            Text = "Each picture is framed on its own. Drag to move, scroll or use the slider to zoom. The original file isn't changed.",
            Style = Forms.StyleOf("Hint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 0),
        };
        Actions.Margin = new Thickness(0, 12, 0, 0);
        Actions.Orientation = Orientation.Horizontal;
        var bottom = new StackPanel { Children = { hint, Actions } };
        SetRow(bottom, 1);
        SetColumnSpan(bottom, 4);
        Children.Add(bottom);
    }

    /// <summary>The poster framing to save, or null when it's just centred.</summary>
    public CoverCrop? Crop => _image == null || _poster.Crop.IsDefault ? null : _poster.Crop.Clone();

    /// <summary>The banner framing to save. Saved even when centred, so it no longer falls back to the poster's.</summary>
    public CoverCrop? BannerCrop => _image == null ? null : _banner.Crop.Clone();

    public bool HasImage => _image != null;

    public void SetImage(BitmapSource? image, CoverCrop? poster, CoverCrop? banner = null)
    {
        _image = image;
        _poster.Set(poster);
        _banner.Set(banner ?? poster);
    }

    // ---- Controller: left stick pans, triggers zoom, Y resets (driven by MainWindow's controller mode) ----

    /// <summary>True when <paramref name="element"/> is one of the framing areas.</summary>
    public bool IsPoster(object? element) => ReferenceEquals(element, _poster.Box) || ReferenceEquals(element, _banner.Box);

    private Frame Focused => _banner.Box.IsKeyboardFocused ? _banner : _poster;

    /// <summary>Pans the focused frame by a fraction of the visible area.</summary>
    public void Pan(double dx, double dy) => Focused.Nudge(dx, dy);

    /// <summary>Zooms the focused frame around its centre by <paramref name="factor"/> (above 1 zooms in).</summary>
    public void ZoomBy(double factor) => Focused.ZoomAround(new Point(0.5, 0.5), Focused.Crop.Zoom * factor);

    public void ResetFraming()
    {
        if (_image != null) Focused.Reset();
    }

    /// <summary>One preview with its own framing, zoom slider and reset.</summary>
    private sealed class Frame
    {
        private readonly CoverCropper _owner;
        private readonly double _aspect;
        private readonly Grid _guides = ThirdsGuides();
        private readonly TextBlock _placeholder;
        private readonly Slider _zoom;
        private readonly Button _reset;
        private Point? _dragFrom;
        private bool _syncing;

        public Border Box { get; }
        public StackPanel Column { get; } = new();
        public CoverCrop Crop { get; private set; } = new();

        public Frame(CoverCropper owner, string caption, string where, double aspect, double width)
        {
            _owner = owner;
            _aspect = aspect;
            _placeholder = new TextBlock
            {
                Text = "No picture yet", Foreground = Forms.Res("Dim"), FontSize = 12, TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12),
            };
            Box = new Border
            {
                Width = width, Height = Math.Round(width / aspect), CornerRadius = new CornerRadius(12), BorderBrush = Forms.Res("RimStrong"), BorderThickness = new Thickness(1),
                Cursor = Cursors.SizeAll, Focusable = true, FocusVisualStyle = Forms.StyleOf("FocusRing"),
                ToolTip = "Drag to move · scroll to zoom · arrow keys nudge · Home resets",
                Child = new Grid { Children = { _placeholder, _guides } },
            };
            System.Windows.Automation.AutomationProperties.SetName(Box, $"{caption.ToLowerInvariant()} framing. Arrow keys move the picture, plus and minus zoom, Home resets.");
            Box.MouseLeftButtonDown += OnDragStart;
            Box.MouseMove += OnDrag;
            Box.MouseLeftButtonUp += (_, _) =>
            {
                Box.ReleaseMouseCapture();
                EndDrag();
            };
            Box.LostMouseCapture += (_, _) => EndDrag();
            Box.MouseWheel += OnWheel;
            Box.KeyDown += OnKey;
            Box.GotKeyboardFocus += (_, _) => Box.BorderBrush = Forms.Res("Accent");
            Box.LostKeyboardFocus += (_, _) => Box.BorderBrush = Forms.Res("RimStrong");

            _zoom = new Slider { Minimum = 1, Maximum = CoverCrop.MaxZoom, Value = 1, SmallChange = 0.1, LargeChange = 0.5, VerticalAlignment = VerticalAlignment.Center, Focusable = true };
            System.Windows.Automation.AutomationProperties.SetName(_zoom, $"Zoom {caption.ToLowerInvariant()}");
            _zoom.ValueChanged += (_, e) =>
            {
                if (!_syncing) ZoomAround(new Point(0.5, 0.5), e.NewValue);
            };
            var zoomRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0), Width = width };
            var zoomOut = IconButton("", "Zoom out", () => ZoomAround(new Point(0.5, 0.5), Crop.Zoom / 1.15));
            var zoomIn = IconButton("", "Zoom in", () => ZoomAround(new Point(0.5, 0.5), Crop.Zoom * 1.15));
            DockPanel.SetDock(zoomOut, Dock.Left);
            DockPanel.SetDock(zoomIn, Dock.Right);
            zoomRow.Children.Add(zoomOut);
            zoomRow.Children.Add(zoomIn);
            zoomRow.Children.Add(_zoom);

            _reset = Forms.Button("Reset", () =>
            {
                Reset();
                Toast.Show($"{caption[0]}{caption[1..].ToLowerInvariant()} framing reset");
            }, style: "Ghost", glyph: "");
            _reset.HorizontalAlignment = HorizontalAlignment.Left;
            _reset.Margin = new Thickness(-8, 4, 0, 0);

            Column.Children.Add(new TextBlock { Text = caption, Style = Forms.StyleOf("Caption") });
            Column.Children.Add(new TextBlock { Text = where, Foreground = Forms.Res("Dim"), FontSize = 12, Margin = new Thickness(0, 2, 0, 8) });
            Column.Children.Add(Box);
            Column.Children.Add(zoomRow);
            Column.Children.Add(_reset);
            Render();
        }

        public void Set(CoverCrop? crop)
        {
            Crop = crop?.Clone() ?? new CoverCrop();
            Normalize();
            Render();
        }

        private BitmapSource? Image => _owner._image;

        private (double X, double Y, double W, double H) View() =>
            Image == null ? (0, 0, 1, 1) : CoverCrop.Viewbox(Image.PixelWidth, Image.PixelHeight, Crop, _aspect);

        /// <summary>Stores the centre the frame actually shows, so dragging past an edge doesn't build up hidden slack.</summary>
        private void Normalize()
        {
            Crop.Zoom = Math.Clamp(Crop.Zoom, 1, CoverCrop.MaxZoom);
            var (x, y, w, h) = View();
            Crop.X = x + w / 2;
            Crop.Y = y + h / 2;
        }

        private void Render()
        {
            Box.Background = Image != null ? CoverImages.Brush(Image, Crop, _aspect) : Forms.Res("CardRaised");
            _placeholder.Visibility = Image == null ? Visibility.Visible : Visibility.Collapsed;
            Box.Cursor = Image != null ? Cursors.SizeAll : Cursors.Arrow;
            _zoom.IsEnabled = _reset.IsEnabled = Image != null;
            _syncing = true;
            _zoom.Value = Crop.Zoom;
            _syncing = false;
        }

        private void Update()
        {
            Normalize();
            Render();
            _owner.Changed?.Invoke();
        }

        /// <summary>Zooms keeping the picture point under <paramref name="at"/> (0–1 within the frame) where it is.</summary>
        public void ZoomAround(Point at, double zoom)
        {
            if (Image == null) return;
            var (x, y, w, h) = View();
            double imageX = x + at.X * w, imageY = y + at.Y * h;
            Crop.Zoom = Math.Clamp(zoom, 1, CoverCrop.MaxZoom);
            var (_, _, w2, h2) = View();
            Crop.X = imageX - at.X * w2 + w2 / 2;
            Crop.Y = imageY - at.Y * h2 + h2 / 2;
            Update();
        }

        public void Reset()
        {
            Crop = new CoverCrop();
            Update();
        }

        /// <summary>Moves the picture by a fraction of what the frame shows. Returns false at the edge.</summary>
        public bool Nudge(double dx, double dy)
        {
            if (Image == null) return false;
            var before = (Crop.X, Crop.Y);
            var (_, _, w, h) = View();
            Crop.X += dx * w;
            Crop.Y += dy * h;
            Update();
            return Math.Abs(before.X - Crop.X) > 1e-6 || Math.Abs(before.Y - Crop.Y) > 1e-6;
        }

        private void OnDragStart(object sender, MouseButtonEventArgs e)
        {
            Box.Focus();
            if (Image == null) return;
            _dragFrom = e.GetPosition(Box);
            Box.CaptureMouse();
            _guides.Visibility = Visibility.Visible;
            e.Handled = true;
        }

        private void OnDrag(object sender, MouseEventArgs e)
        {
            if (_dragFrom is not Point from || Image == null) return;
            var now = e.GetPosition(Box);
            var (_, _, w, h) = View();
            Crop.X -= (now.X - from.X) / Math.Max(1, Box.ActualWidth) * w;
            Crop.Y -= (now.Y - from.Y) / Math.Max(1, Box.ActualHeight) * h;
            _dragFrom = now;
            Update();
        }

        private void EndDrag()
        {
            _dragFrom = null;
            _guides.Visibility = Visibility.Collapsed;
        }

        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if (Image == null) return;
            var p = e.GetPosition(Box);
            ZoomAround(new Point(p.X / Math.Max(1, Box.ActualWidth), p.Y / Math.Max(1, Box.ActualHeight)), Crop.Zoom * Math.Pow(1.12, e.Delta / 120.0));
            e.Handled = true;
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.1 : 0.03;
            switch (e.Key)
            {
                // Arrows at the edge aren't handled, so controller and keyboard focus can still move on.
                case Key.Left: e.Handled = Nudge(-step, 0); break;
                case Key.Right: e.Handled = Nudge(step, 0); break;
                case Key.Up: e.Handled = Nudge(0, -step); break;
                case Key.Down: e.Handled = Nudge(0, step); break;
                case Key.Add or Key.OemPlus or Key.PageUp:
                    ZoomAround(new Point(0.5, 0.5), Crop.Zoom * 1.15);
                    e.Handled = true;
                    break;
                case Key.Subtract or Key.OemMinus or Key.PageDown:
                    ZoomAround(new Point(0.5, 0.5), Crop.Zoom / 1.15);
                    e.Handled = true;
                    break;
                case Key.Home:
                    Reset();
                    e.Handled = true;
                    break;
            }
        }

        private static Button IconButton(string glyph, string name, Action click)
        {
            var b = new Button
            {
                Style = Forms.StyleOf("Ghost"), Padding = new Thickness(6), Margin = new Thickness(0), ToolTip = name,
                Content = new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("Icons"), FontSize = 13 },
            };
            System.Windows.Automation.AutomationProperties.SetName(b, name);
            b.Click += (_, _) => click();
            return b;
        }

        private static Grid ThirdsGuides()
        {
            var g = new Grid { Visibility = Visibility.Collapsed, IsHitTestVisible = false };
            for (int i = 0; i < 3; i++)
            {
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.RowDefinitions.Add(new RowDefinition());
            }
            var line = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
            line.Freeze();
            for (int i = 1; i < 3; i++)
            {
                var v = new Rectangle { Width = 1, Fill = line, HorizontalAlignment = HorizontalAlignment.Left };
                SetColumn(v, i);
                SetRowSpan(v, 3);
                var h = new Rectangle { Height = 1, Fill = line, VerticalAlignment = VerticalAlignment.Top };
                SetRow(h, i);
                SetColumnSpan(h, 3);
                g.Children.Add(v);
                g.Children.Add(h);
            }
            return g;
        }
    }
}
