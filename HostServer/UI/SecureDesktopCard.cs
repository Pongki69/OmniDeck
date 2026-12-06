using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using RemoteGameStreamer.Host.SecureDesktop;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// Settings card for the Secure Desktop Helper: whether it's installed, running and trusts this copy of
/// OmniDeck, with Install / Approve / Repair / Remove. Every change goes through Windows' own UAC prompt.
/// </summary>
public sealed class SecureDesktopCard : ContentControl
{
    private const string ShieldGlyph = "", WarningGlyph = "", InfoGlyph = "";

    private readonly SecureDesktopClient? _client = SecureDesktopClient.Current;
    private string? _message;
    private bool _busy;

    public SecureDesktopCard()
    {
        Focusable = false;
        Rebuild();
        if (_client == null) return;
        Loaded += (_, _) => _client.Changed += OnChanged;
        Unloaded += (_, _) => _client.Changed -= OnChanged;
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Rebuild);

    private void Rebuild()
    {
        var status = _client?.Status ?? HelperStatus.NotInstalled;
        var (badgeText, tone, summary) = status switch
        {
            HelperStatus.Ready when _client!.SecureActive => ("Showing a security prompt", Tone.Accent,
                "A UAC prompt or the lock screen is up. It's being streamed to your phone, and you can answer it there."),
            HelperStatus.Ready => ("Ready", Tone.Success,
                "The phone's mouse and keyboard work in admin windows such as Task Manager, and UAC prompts and the lock screen appear on your phone so you can answer them there."),
            HelperStatus.Starting => ("Starting", Tone.Warning,
                "The helper service is running and is starting its part in your Windows session."),
            HelperStatus.Stopped => ("Stopped", Tone.Warning,
                "The helper is installed but its service isn't running. Repair starts it again."),
            HelperStatus.NeedsApproval => ("Needs approval", Tone.Warning,
                "OmniDeck changed since the helper was set up (usually after an update), so the helper won't take orders from it until you approve this version."),
            _ => ("Not installed", Tone.Neutral,
                "Windows blocks the phone's mouse and keyboard in windows that run as administrator (Task Manager, Registry Editor, some games), and hides UAC prompts and the lock screen. The helper is a small Windows service that gets around this, like RustDesk and AnyDesk do."),
        };

        var buttons = new List<UIElement>();
        void Add(string text, string argument, bool primary = false) =>
            buttons.Add(Disable(Forms.Button(text, () => RunElevated(argument, text), primary)));

        switch (status)
        {
            case HelperStatus.NotInstalled:
                Add("Install helper…", HelperProtocol.InstallArgument, primary: true);
                break;
            case HelperStatus.NeedsApproval:
                Add("Approve this version…", HelperProtocol.InstallArgument, primary: true);
                Add("Remove", HelperProtocol.RemoveArgument);
                break;
            default:
                Add("Repair…", HelperProtocol.InstallArgument);
                Add("Remove…", HelperProtocol.RemoveArgument);
                break;
        }
        if (File.Exists(HelperLog.PathName))
            buttons.Add(Forms.Button("Open helper log", OpenLog, style: "Ghost"));

        var items = new List<UIElement>
        {
            Forms.Row("Helper status", new ContentControl { Content = Forms.Badge(badgeText, tone), Focusable = false, HorizontalAlignment = HorizontalAlignment.Left }, summary),
        };
        if (_message != null)
            items.Add(Forms.Callout(InfoGlyph, _message, Tone.Neutral));
        if (status == HelperStatus.NeedsApproval && _client?.LastError is { Length: > 0 } why)
            items.Add(Forms.Callout(WarningGlyph, $"The helper said: {why}.", Tone.Warning));
        items.Add(Forms.Callout(ShieldGlyph,
            "Installing, approving or removing asks Windows for administrator approval. Windows' own UAC settings aren't changed: prompts still appear on the secure desktop as usual. " +
            "The helper only acts while a secure screen is showing or an admin window has the focus or the mouse, and only for this approved copy of OmniDeck.",
            Tone.Accent, buttons.ToArray()));

        Content = Forms.Card("Admin windows, UAC prompts and lock screen", "Secure Desktop Helper", items.ToArray());
    }

    private Button Disable(Button b)
    {
        b.IsEnabled = !_busy;
        return b;
    }

    private async void RunElevated(string argument, string action)
    {
        if (_busy) return;
        _busy = true;
        _message = "Waiting for Windows to approve…";
        Rebuild();
        try
        {
            int code = await HelperInstaller.RunElevatedAsync(argument);
            _message = $"{action.TrimEnd('…')}: {HelperInstaller.Describe(code)}";
            if (code == HelperInstaller.Ok) AppLog.Info($"Secure Desktop Helper: {action.TrimEnd('…').ToLowerInvariant()} finished.");
            else if (code != HelperInstaller.Cancelled) AppLog.Warn($"Secure Desktop Helper: {action.TrimEnd('…').ToLowerInvariant()} failed. See {HelperLog.PathName}.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _message = $"Couldn't start it: {ex.Message}";
        }
        finally
        {
            _busy = false;
            Rebuild();
        }
    }

    private void OpenLog()
    {
        try
        {
            Process.Start(new ProcessStartInfo(HelperLog.PathName) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _message = $"Couldn't open the log: {ex.Message}";
            Rebuild();
        }
    }
}
