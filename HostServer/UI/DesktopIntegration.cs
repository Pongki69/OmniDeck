using System.IO;
using System.Windows;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace RemoteGameStreamer.Host.UI;

/// <summary>The notification-area icon and its menu.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ToolStripMenuItem _endStream;
    private bool _hintShown;

    public TrayIcon(Action open, Action openLibrary, Action endStream, Action quit)
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open OmniDeck", null, (_, _) => open());
        menu.Items.Add("Game library", null, (_, _) => openLibrary());
        _endStream = new WinForms.ToolStripMenuItem("End stream", null, (_, _) => endStream()) { Enabled = false };
        menu.Items.Add(_endStream);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Quit OmniDeck", null, (_, _) => quit());

        _icon = new WinForms.NotifyIcon
        {
            Text = "OmniDeck",
            Icon = LoadIcon(),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => open();
    }

    public void SetStatus(string status, bool streaming)
    {
        string text = $"OmniDeck: {status}";
        _icon.Text = text.Length > 63 ? text[..63] : text; // Windows' limit for tray tooltips
        _endStream.Enabled = streaming;
    }

    /// <summary>Tells the user once per run that closing the window keeps OmniDeck running.</summary>
    public void ShowHiddenHint()
    {
        if (_hintShown) return;
        _hintShown = true;
        _icon.ShowBalloonTip(4000, "OmniDeck is still running",
            "It keeps waiting for your phone here. Right-click this icon and choose Quit to close it.", WinForms.ToolTipIcon.None);
    }

    private static System.Drawing.Icon LoadIcon()
    {
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/omnideck.ico"));
        if (resource == null) return System.Drawing.SystemIcons.Application;
        using var stream = resource.Stream;
        return new System.Drawing.Icon(stream);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}

/// <summary>Start with Windows through the current user's Run key (no administrator rights needed).</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "OmniDeck";

    /// <summary>Where Task Manager's Startup tab (and Settings › Apps › Startup) records an entry being switched off.</summary>
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string && !DisabledByWindows();
    }

    /// <summary>True when the entry was turned off in Task Manager › Startup apps: Windows then skips it at sign-in.</summary>
    public static bool DisabledByWindows()
    {
        using var key = Registry.CurrentUser.OpenSubKey(ApprovedKey);
        // The first byte is 2 (or 6) when allowed, 3 (or 7) when switched off.
        return key?.GetValue(ValueName) is byte[] { Length: > 0 } state && (state[0] & 1) == 1;
    }

    /// <summary>Adds or removes the entry. The entry always points at the running copy, so updates keep it valid.</summary>
    public static void Set(bool enabled, bool minimized)
    {
        // A developer copy (OMNIDECK_DATA_DIR) shares this registry value with the installed app: leave it alone.
        if (Environment.GetEnvironmentVariable("OMNIDECK_DATA_DIR") is { Length: > 0 }) return;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled && Environment.ProcessPath is { } exe && File.Exists(exe))
            {
                key.SetValue(ValueName, $"\"{exe}\"{(minimized ? " --tray" : "")}");
                // Turning it on in OmniDeck also turns it back on where Windows lists startup apps.
                if (DisabledByWindows())
                {
                    using var approved = Registry.CurrentUser.CreateSubKey(ApprovedKey);
                    approved.SetValue(ValueName, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
                    AppLog.Info("Start with Windows was switched off in Windows' startup apps; switched it back on.");
                }
            }
            else
                key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            AppLog.Warn($"Couldn't change start-with-Windows: {ex.Message}");
        }
    }
}
