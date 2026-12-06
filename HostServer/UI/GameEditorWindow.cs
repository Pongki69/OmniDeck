using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using RemoteGameStreamer.Host.Library;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.UI;

/// <summary>Edits one game: name, program, cover, and its own stream profile and automation.</summary>
public sealed class GameEditorWindow : Window
{
    private readonly GameEntry _draft;
    private readonly TextBox _name, _exe, _launcher, _args, _trailer;
    private readonly CoverCropper _cropper = new();
    private readonly WrapPanel _padHints = new() { Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
    private readonly string? _originalCover;
    private bool _saved;
    private readonly AutomationOptions _automation;
    private bool _ownAutomation;

    /// <summary>The edited copy, set when the user presses Save.</summary>
    public GameEntry? Result { get; private set; }

    public GameEditorWindow(GameEntry game, AutomationOptions globalAutomation)
    {
        Title = $"Edit {game.Name}";
        Width = 760;
        Height = 820;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MinWidth = 520;
        MinHeight = 480;
        Background = Forms.Res("Page");
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        System.Windows.Documents.Typography.SetNumeralAlignment(this, FontNumeralAlignment.Tabular);
        ShowInTaskbar = false;

        _draft = Copy(game);
        _ownAutomation = game.Automation != null;
        _automation = (game.Automation ?? globalAutomation).Clone();

        _name = new TextBox { Text = game.Name };
        _exe = new TextBox { Text = game.ExePath ?? "" };
        _launcher = new TextBox { Text = game.LauncherPath ?? "" };
        _args = new TextBox { Text = game.Arguments ?? "" };
        _trailer = new TextBox { Text = game.TrailerUrl ?? "" };
        AutomationProperties.SetName(_trailer, "Trailer video link");
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_exe, "Program");
        AutomationProperties.SetName(_launcher, "Start with launcher");
        AutomationProperties.SetName(_args, "Launch options");
        _originalCover = game.CoverPath;
        LoadCover(_draft.CoverPath, _draft.CoverCrop, quiet: true, banner: _draft.BannerFraming);

        var browse = Forms.Button("Browse…", BrowseExe);
        browse.Margin = new Thickness(8, 0, 0, 0);
        var program = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        program.Children.Add(browse);
        program.Children.Add(_exe);

        var findLauncher = Forms.Button("Browse…", BrowseLauncher);
        findLauncher.Margin = new Thickness(8, 0, 0, 0);
        var noLauncher = Forms.Button("Clear", () => _launcher.Clear(), style: "Ghost");
        noLauncher.Margin = new Thickness(8, 0, 0, 0);
        var launcher = new DockPanel();
        DockPanel.SetDock(noLauncher, Dock.Right);
        DockPanel.SetDock(findLauncher, Dock.Right);
        launcher.Children.Add(noLauncher);
        launcher.Children.Add(findLauncher);
        launcher.Children.Add(_launcher);

        var rows = new List<FrameworkElement>
        {
            Forms.Row("Name", _name, wide: true),
            Forms.Row("Program", program,
                game.LaunchUri != null ? $"Started through {(game.Source == GameSource.Steam ? "Steam" : "its launcher")}; the program is used to spot it running." : "The game itself. Playtime and this game's settings follow it.", wide: true),
        };
        // Steam and Epic games already start through their store's link, so a launcher program has no say there.
        if (game.LaunchUri == null)
            rows.Add(Forms.Row("Start with", launcher,
                "Optional. For games that open a launcher first: Play starts this program instead, and OmniDeck still waits for the game above. Leave empty to start the game directly.", wide: true));
        rows.Add(Forms.Row("Launch options", _args, "Extra command-line options, if the game needs any. They go to whatever Play starts.", wide: true));
        var details = Forms.Rows(rows.ToArray());

        var choose = Forms.Button("Choose picture…", ChooseCover, glyph: "");
        var icon = Forms.Button("Use program icon", UseIcon, glyph: "");
        var clear = Forms.Button("No picture", ClearCover, style: "Ghost");
        _cropper.Actions.Children.Add(choose);
        _cropper.Actions.Children.Add(icon);
        _cropper.Actions.Children.Add(clear);
        foreach (var (button, label) in new[] { ("LS", "Pan"), ("LT", "Zoom out"), ("RT", "Zoom in"), ("Y", "Reset"), (PadGlyphs.OkToken, "Save") })
            _padHints.Children.Add(PadGlyphs.Prompt(button, label));

        var automationPanel = new ContentControl { Content = Forms.AutomationEditor(_automation, () => { }), IsEnabled = _ownAutomation, Focusable = false };
        var own = Forms.Check("Use different display and sound settings for this game", _ownAutomation, v =>
        {
            _ownAutomation = v;
            automationPanel.IsEnabled = v;
        }, "Off: this game follows the settings on the Settings page.");

        var body = new StackPanel { Margin = new Thickness(18) };
        body.Children.Add(Forms.Card("Game", null, details));
        body.Children.Add(Forms.Card("Cover art", "Frame the library poster and the details banner separately. Your framing is saved with the game.", _cropper, _padHints));
        body.Children.Add(Forms.Card("Trailer video", "Plays with sound, looping and in the best quality YouTube has, on the right of the game's page, next to the cover. Stops when you start the game.",
            Forms.Row("YouTube link", _trailer, "Paste a video or playlist link (youtube.com or youtu.be). A playlist plays through and starts over. Leave empty for no video.", wide: true)));
        body.Children.Add(Forms.Card("Stream profile for this game",
            "Used while this game is running or was just launched from the library. Anything left on \"Use global setting\" follows Settings.",
            Forms.ProfileEditor(_draft.Profile, "Use global setting", () => { })));
        body.Children.Add(Forms.Card("Display and sound for this game", null, own, automationPanel));
        body.Children.Add(Forms.Card("Phone mouse and keyboard", null,
            Forms.Check("Turn on while the launcher is open", _draft.LauncherMouseKeyboard, v => _draft.LauncherMouseKeyboard = v,
                "For games that open a launcher first (log in, press Play): the phone gets the mouse and keyboard when you start the game here, " +
                "they turn off once the game itself is running, and go back to how they were when it closes.")));

        var save = Forms.Button("Save", Save, primary: true);
        save.IsDefault = true;
        var cancel = Forms.Button("Cancel", () => { }); // IsCancel closes the dialog
        cancel.IsCancel = true;
        var buttons = Forms.Horizontal(save, cancel);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Margin = new Thickness(18, 0, 10, 14);

        var root = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
        Loaded += (_, _) => Keyboard.Focus(_name);
    }

    /// <summary>Dark Windows title bar so the dialog matches the app (Windows 10 2004 and later; ignored elsewhere).</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        int on = 1;
        _ = DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int));
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void BrowseExe()
    {
        var dialog = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe", Title = "Choose the game's program" };
        if (File.Exists(_exe.Text)) dialog.InitialDirectory = Path.GetDirectoryName(_exe.Text);
        if (dialog.ShowDialog(this) == true) _exe.Text = dialog.FileName;
    }

    private void BrowseLauncher()
    {
        var dialog = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe", Title = "Choose the launcher that starts this game" };
        string near = File.Exists(_launcher.Text) ? _launcher.Text : _exe.Text;
        if (File.Exists(near)) dialog.InitialDirectory = Path.GetDirectoryName(near);
        if (dialog.ShowDialog(this) == true) _launcher.Text = dialog.FileName;
    }

    /// <summary>Pictures imported while this editor was open; the ones not kept are deleted when it closes.</summary>
    private readonly List<string> _imported = new();

    /// <summary>Shows a picture in the cropper. Returns false (and says why) if it can't be read.</summary>
    private bool LoadCover(string? path, CoverCrop? crop, bool quiet = false, CoverCrop? banner = null)
    {
        CoverImages.Forget(path);
        var image = path != null ? CoverImages.Load(path, CoverCrop.MaxZoom, baseWidth: 360) : null;
        if (path != null && image == null)
        {
            if (!quiet) MessageBox.Show(this, "That picture couldn't be read. Try a PNG or JPG file.", "OmniDeck", MessageBoxButton.OK, MessageBoxImage.Warning);
            _cropper.SetImage(null, null);
            return false;
        }
        _cropper.SetImage(image, crop, banner);
        return true;
    }

    private void ChooseCover()
    {
        var dialog = new OpenFileDialog { Filter = "Pictures (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp", Title = "Choose a cover picture" };
        if (dialog.ShowDialog(this) != true) return;
        if (CoverArt.Import(_draft.Id, dialog.FileName) is not { } path)
        {
            MessageBox.Show(this, "That picture couldn't be used. Try a PNG or JPG file.", "OmniDeck", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _imported.Add(path);
        if (LoadCover(path, null))
        {
            _draft.CoverPath = path;
            Toast.Show("Picture added. Drag it to frame it.");
        }
    }

    private void UseIcon()
    {
        string exe = _exe.Text.Trim();
        if (CoverArt.FromExeIcon(_draft.Id, exe) is { } path && LoadCover(path, null))
        {
            _draft.CoverPath = path;
            Toast.Show("Using the program icon");
        }
        else MessageBox.Show(this, "Pick the game's program first. Some programs have no icon to use.", "OmniDeck");
    }

    private void ClearCover()
    {
        _draft.CoverPath = null;
        _cropper.SetImage(null, null);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        // Keep only the picture that ended up in use. The old one goes once the new one is saved.
        string? kept = _saved ? _draft.CoverPath : _originalCover;
        foreach (var path in _imported.Where(p => !string.Equals(p, kept, StringComparison.OrdinalIgnoreCase)))
            CoverArt.Delete(path);
        if (_saved && _originalCover != null && !string.Equals(_originalCover, kept, StringComparison.OrdinalIgnoreCase))
        {
            CoverImages.Forget(_originalCover);
            if (!_originalCover.EndsWith("-icon.png", StringComparison.OrdinalIgnoreCase)) CoverArt.Delete(_originalCover);
        }
    }

    /// <summary>Lets the controller layer reach the cropper (stick pans, triggers zoom, Y resets).</summary>
    public CoverCropper Cropper => _cropper;

    /// <summary>Controller A on the framing area: save, same as the Save button.</summary>
    public void SaveFromController() => Save();

    /// <summary>Shows or hides the controller button hints under the cropper.</summary>
    public void ShowControllerHints(bool show) => _padHints.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

    private void Save()
    {
        string exe = _exe.Text.Trim();
        if (string.IsNullOrWhiteSpace(_name.Text))
        {
            MessageBox.Show(this, "Give the game a name.", "OmniDeck");
            return;
        }
        if (exe.Length > 0 && !File.Exists(exe))
        {
            MessageBox.Show(this, "That program doesn't exist. Check the path or press Browse.", "OmniDeck");
            return;
        }
        if (exe.Length == 0 && _draft.LaunchUri == null && _draft.InstallDir == null)
        {
            MessageBox.Show(this, "Choose the game's program so OmniDeck can start it.", "OmniDeck");
            return;
        }
        string launcher = _draft.LaunchUri == null ? _launcher.Text.Trim().Trim('"') : "";
        if (launcher.Length > 0 && !File.Exists(launcher))
        {
            MessageBox.Show(this, "That launcher doesn't exist. Check the path, press Browse, or press Clear to start the game directly.", "OmniDeck");
            return;
        }
        if (launcher.Length > 0 && string.Equals(launcher, exe, StringComparison.OrdinalIgnoreCase)) launcher = ""; // same program: nothing to go through
        _draft.Name = _name.Text.Trim();
        _draft.ExePath = exe.Length > 0 ? exe : null;
        _draft.LauncherPath = launcher.Length > 0 ? launcher : null;
        _draft.Arguments = string.IsNullOrWhiteSpace(_args.Text) ? null : _args.Text.Trim();
        _draft.Automation = _ownAutomation ? _automation : null;
        string trailer = _trailer.Text.Trim();
        if (trailer.Length > 0 && TrailerPlayer.Parse(trailer) == null)
        {
            MessageBox.Show(this, "That doesn't look like a YouTube link. Paste a video (youtube.com/watch?v=… or youtu.be/…) or a playlist (youtube.com/playlist?list=…) link, or leave it empty.", "OmniDeck");
            return;
        }
        _draft.TrailerUrl = trailer.Length > 0 ? trailer : null;
        _draft.CoverCrop = _draft.CoverPath != null ? _cropper.Crop : null;
        _draft.BannerCrop = _draft.CoverPath != null ? _cropper.BannerCrop : null;
        _saved = true;
        Result = _draft;
        DialogResult = true;
    }

    private static GameEntry Copy(GameEntry g) => new()
    {
        Id = g.Id, Name = g.Name, Source = g.Source, ExePath = g.ExePath, Arguments = g.Arguments, LauncherPath = g.LauncherPath, LaunchUri = g.LaunchUri,
        InstallDir = g.InstallDir, CoverPath = g.CoverPath, CoverCrop = g.CoverCrop?.Clone(), BannerCrop = g.BannerCrop?.Clone(), TrailerUrl = g.TrailerUrl, Developer = g.Developer, Notes = g.Notes, Favorite = g.Favorite,
        Hidden = g.Hidden, Added = g.Added, PlaytimeSeconds = g.PlaytimeSeconds, LastPlayed = g.LastPlayed,
        Sessions = g.Sessions, Profile = g.Profile.Clone(), Automation = g.Automation?.Clone(), LauncherMouseKeyboard = g.LauncherMouseKeyboard,
    };
}
