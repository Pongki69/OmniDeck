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
        // A tray menu only closes on a click elsewhere when it is the foreground window. OmniDeck's own window is
        // often hidden or behind a game, so without this the menu stays open until an item is picked.
        menu.Opened += (_, _) => SetForegroundWindow(menu.Handle);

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

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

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

/// <summary>
/// Start with Windows through the current user's Run key (no administrator rights needed). Windows silently skips
/// Run-key programs that must run as administrator (Properties › Compatibility › "Run this program as an
/// administrator"), so then a Task Scheduler task starts OmniDeck at sign-in with those rights instead.
/// </summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "OmniDeck";
    private const string TaskName = "OmniDeck";

    /// <summary>Where Task Manager's Startup tab (and Settings › Apps › Startup) records an entry being switched off.</summary>
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    /// <summary>Where Windows keeps "Run this program as an administrator" for a program, per user and for everyone.</summary>
    private const string CompatLayers = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";

    /// <summary>The sign-in task registered by this run (its command), so it isn't written again on every settings change.</summary>
    private static string? _taskRegistered;

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        if (key?.GetValue(ValueName) is string && !DisabledByWindows()) return true;
        return _taskRegistered != null || TaskExists();
    }

    /// <summary>True when the entry was turned off in Task Manager › Startup apps: Windows then skips it at sign-in.</summary>
    public static bool DisabledByWindows()
    {
        using var key = Registry.CurrentUser.OpenSubKey(ApprovedKey);
        // The first byte is 2 (or 6) when allowed, 3 (or 7) when switched off.
        return key?.GetValue(ValueName) is byte[] { Length: > 0 } state && (state[0] & 1) == 1;
    }

    /// <summary>True when Windows is told to always run <paramref name="exe"/> as administrator.</summary>
    public static bool AlwaysRunsAsAdmin(string exe)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = hive.OpenSubKey(CompatLayers);
                if (key?.GetValue(exe) is string flags && flags.Split(' ').Contains("RUNASADMIN", StringComparer.OrdinalIgnoreCase)) return true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                // Unreadable: treat as not set.
            }
        }
        return false;
    }

    private static bool IsElevated()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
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
                string args = minimized ? "--tray" : "";
                if (AlwaysRunsAsAdmin(exe))
                {
                    // Windows would skip the Run key at sign-in: use an elevated sign-in task instead. Creating
                    // one needs administrator rights, which this copy has whenever the flag is set and it was allowed.
                    if (!IsElevated())
                    {
                        AppLog.Warn("Start with Windows: OmniDeck is set to run as administrator, which Windows skips at sign-in. " +
                                    "Open OmniDeck as administrator once (or untick \"Run this program as an administrator\") to fix it.");
                        return;
                    }
                    if (RegisterTask(exe, args))
                    {
                        key.DeleteValue(ValueName, throwOnMissingValue: false);
                        return;
                    }
                    // The task couldn't be made: keep the Run key below, it's better than nothing.
                }
                else DeleteTask(); // no longer needed: the Run key works again

                key.SetValue(ValueName, $"\"{exe}\"{(args.Length > 0 ? " " + args : "")}");
                // Turning it on in OmniDeck also turns it back on where Windows lists startup apps.
                if (DisabledByWindows())
                {
                    using var approved = Registry.CurrentUser.CreateSubKey(ApprovedKey);
                    approved.SetValue(ValueName, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
                    AppLog.Info("Start with Windows was switched off in Windows' startup apps; switched it back on.");
                }
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                DeleteTask();
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            AppLog.Warn($"Couldn't change start-with-Windows: {ex.Message}");
        }
    }

    /// <summary>A Task Scheduler task that starts OmniDeck with administrator rights when this user signs in.</summary>
    private static bool RegisterTask(string exe, string args)
    {
        string command = $"{exe}|{args}";
        if (_taskRegistered == command) return true;
        string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        static string X(string v) => System.Security.SecurityElement.Escape(v) ?? "";
        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Starts OmniDeck when you sign in (it runs as administrator, which Windows' startup list skips).</Description></RegistrationInfo>
              <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{X(user)}</UserId></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{X(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{X(exe)}</Command><Arguments>{X(args)}</Arguments></Exec></Actions>
            </Task>
            """;
        string file = Path.Combine(Path.GetTempPath(), $"omnideck-task-{Environment.ProcessId}.xml");
        try
        {
            File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
            var (code, output) = RunSchtasks("/Create", "/TN", TaskName, "/XML", file, "/F");
            if (code != 0)
            {
                AppLog.Warn($"Start with Windows: couldn't create the sign-in task: {output.Trim()}");
                return false;
            }
            _taskRegistered = command;
            _taskGone = false;
            AppLog.Info("Start with Windows: OmniDeck runs as administrator, so a sign-in task in Task Scheduler starts it.");
            return true;
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Known to be gone (removed or never there) this run, so Task Scheduler isn't asked on every settings change.</summary>
    private static bool _taskGone;

    private static bool TaskExists()
    {
        if (_taskGone) return false;
        bool exists = RunSchtasks("/Query", "/TN", TaskName).Code == 0;
        if (!exists) _taskGone = true;
        return exists;
    }

    private static void DeleteTask()
    {
        _taskRegistered = null;
        if (TaskExists() && RunSchtasks("/Delete", "/TN", TaskName, "/F").Code == 0) _taskGone = true;
    }

    private static (int Code, string Output) RunSchtasks(params string[] args)
    {
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("schtasks.exe")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (var a in args) start.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(start)!;
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            if (!p.WaitForExit(10_000)) return (-1, "timed out");
            return (p.ExitCode, output);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return (-1, ex.Message);
        }
    }
}
