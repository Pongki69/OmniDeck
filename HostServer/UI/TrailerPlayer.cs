using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// Plays a game's YouTube trailer on its page: with sound, looping, at the best quality YouTube has, with YouTube's controls and overlays hidden. Uses the Edge
/// WebView2 runtime that comes with Windows. The browser is created the first time a trailer is shown and then
/// kept: each WebView2CompositionControl that is created and disposed leaves about 100 MB and hundreds of threads
/// behind in OmniDeck, so switching games only navigates the one browser. When the page closes or a game starts it
/// loads an empty page, hides, stops its frame capture and is suspended, so nothing plays or draws alongside a game.
/// While OmniDeck isn't the app in front (Alt+Tab, a game or another program took over) it is muted and paused with
/// its frame capture stopped, and it carries on when OmniDeck comes back.
/// </summary>
public sealed partial class TrailerPlayer : ContentControl
{
    private const string Host = "trailer.omnideck.local";
    private WebView2CompositionControl? _web;
    private Task<bool>? _init;
    private Source? _source;
    /// <summary>What the browser has loaded: the trailer's query, "" for the empty page, null before the first load.</summary>
    private string? _loaded;

    /// <summary>OmniDeck isn't the app in front, so nothing may be heard or played.</summary>
    private bool _away = Application.Current is { } app && !app.Windows.OfType<Window>().Any(w => w.IsActive);

    public TrailerPlayer()
    {
        Focusable = false;
        if (Application.Current is { } app)
        {
            app.Deactivated += (_, _) => SetAway(true);
            app.Activated += (_, _) => SetAway(false);
        }
        IsVisibleChanged += (_, _) => Sync();
    }

    /// <summary>What to play: one video, a playlist, or a playlist starting at a video.</summary>
    public sealed record Source(string? Video, string? List);

    /// <summary>
    /// Reads a YouTube link: watch?v=, youtu.be/, shorts/, embed/ or live/ video links, playlist?list= links,
    /// a video link inside a playlist (&amp;list=), or a bare video or playlist id. Null for anything else, so a
    /// pasted link can't point the player anywhere but YouTube.
    /// </summary>
    public static Source? Parse(string? link)
    {
        if (string.IsNullOrWhiteSpace(link)) return null;
        link = link.Trim();
        if (IdPattern().IsMatch(link)) return new Source(link, null);
        if (BareListPattern().IsMatch(link)) return new Source(null, link);
        if (!Uri.TryCreate(link.Contains("://") ? link : "https://" + link, UriKind.Absolute, out var uri)) return null;
        string host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.")) host = host[4..];
        if (host.StartsWith("m.")) host = host[2..];
        string? id = null;
        if (host == "youtu.be") id = uri.AbsolutePath.Trim('/').Split('/')[0];
        else if (host is "youtube.com" or "youtube-nocookie.com" or "music.youtube.com")
        {
            var parts = uri.AbsolutePath.Trim('/').Split('/');
            if (parts is ["watch"]) id = QueryValue(uri.Query, "v");
            else if (parts is ["playlist"] or ["embed", "videoseries"]) id = null;
            else if (parts is ["shorts" or "embed" or "live" or "v", var x, ..]) id = x;
        }
        else return null;
        string? video = id != null && IdPattern().IsMatch(id) ? id : null;
        string? list = QueryValue(uri.Query, "list");
        // Mixes (RD…) are made for each viewer and won't play embedded; play the video they started from instead.
        if (list == null || !ListPattern().IsMatch(list) || list.StartsWith("RD", StringComparison.Ordinal)) list = null;
        return video == null && list == null ? null : new Source(video, list);
    }

    /// <summary>The 11-character video id in a YouTube link, or null.</summary>
    public static string? VideoId(string? link) => Parse(link)?.Video;

    private static string? QueryValue(string query, string key)
    {
        foreach (var pair in query.TrimStart('?').Split('&'))
        {
            int eq = pair.IndexOf('=');
            if (eq > 0 && pair[..eq] == key) return Uri.UnescapeDataString(pair[(eq + 1)..]);
        }
        return null;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[A-Za-z0-9_-]{2,64}$")]
    private static partial Regex ListPattern();

    // A bare playlist id pasted on its own: the usual prefixes (playlist, album, uploads, favourites).
    [GeneratedRegex("^(PL|OL|UU|FL)[A-Za-z0-9_-]{10,62}$")]
    private static partial Regex BareListPattern();

    /// <summary>Plays <paramref name="source"/>, or stops and clears the player when it's null.</summary>
    public void Show(Source? source)
    {
        _source = source;
        Sync();
    }

    /// <summary>Mutes and pauses the trailer while OmniDeck is in the background, and resumes it after.</summary>
    private void SetAway(bool away)
    {
        if (_away == away) return;
        _away = away;
        ApplyAway();
    }

    private void ApplyAway()
    {
        if (_loaded is not { Length: > 0 } || _web?.CoreWebView2 is not { } core) return; // nothing playing: leave it asleep
        SetCapture(!_away);
        try
        {
            core.IsMuted = _away; // immediate, even before the player inside the page is ready for commands
            _ = core.ExecuteScriptAsync(_away ? "window.odSet && odSet(false)" : "window.odSet && odSet(true)");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // The browser is closing; there is nothing left to pause.
        }
    }

    /// <summary>
    /// Brings the browser in line with what should be on screen: the chosen trailer while the player is visible,
    /// otherwise the empty page, hidden and suspended. Safe to call any number of times, also while starting.
    /// </summary>
    private async void Sync()
    {
        if (_init == null)
        {
            if (!IsVisible || _source == null) return; // never shown: nothing to create or stop
            _init = Create();
        }
        if (!await _init || _web?.CoreWebView2 is not { } core) return;

        // Read the wanted state after the wait: Show and visibility may have changed while the browser started.
        var source = IsVisible ? _source : null;
        string want = source == null ? "" : $"v={source.Video}&list={source.List}";
        if (want == _loaded) return;
        _loaded = want;
        try
        {
            // Stop copying frames before hiding; showing restarts it by itself once the player has a size.
            if (source == null || _away) SetCapture(false);
            _web.Visibility = source != null ? Visibility.Visible : Visibility.Collapsed;
            if (source != null && !_away) SetCapture(true);
            core.IsMuted = _away || source == null;
            // The page with no video draws nothing and plays nothing, which leaves the browser idle enough to suspend.
            core.Navigate(source == null
                ? $"https://{Host}/index.html"
                : $"https://{Host}/index.html?{want}&play={(_away ? 0 : 1)}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            AppLog.Warn($"Trailer couldn't play: {ex.Message}");
        }
    }

    /// <summary>Once the empty page is up, puts the browser to sleep: no CPU or GPU until the next trailer.</summary>
    private async void SuspendIfStopped(CoreWebView2 core)
    {
        if (_loaded != "") return;
        try
        {
            await core.TrySuspendAsync(); // a navigation wakes it again by itself
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // Still visible for a moment, or closing: it stays awake on an empty page, which costs nothing much.
        }
    }

    // WebView2CompositionControl draws by screen-capturing the browser's own surface (Windows.Graphics.Capture) into
    // a D3DImage, and it keeps that capture running for as long as the control exists: hiding the control, suspending
    // the browser or loading an empty page doesn't stop it. Every captured frame costs a new GPU buffer, which some
    // drivers (AMD's, seen on an RX 9070 XT) only hand back in bulk, so a parked player climbed past 20 GB of commit
    // and filled the VRAM beside a running game. The SDK has no switch for it, so its capture object is stopped here.
    internal const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    internal static readonly FieldInfo? CaptureField = typeof(WebView2CompositionControl).GetField("_d3dImage", Private);
    internal static readonly MethodInfo? StopCaptureMethod = CaptureField?.FieldType.GetMethod("ResetState", Private, Type.EmptyTypes);
    internal static readonly MethodInfo? StartCaptureMethod = CaptureField?.FieldType.GetMethod("UpdateSize", Private, new[] { typeof(int), typeof(int) });
    private static bool _captureWarned;

    /// <summary>The WebView2 SDK in use still has the capture object this player stops (checked by a test, for SDK updates).</summary>
    public static bool CanPauseCapture => StopCaptureMethod != null && StartCaptureMethod != null;

    /// <summary>
    /// Starts or stops the frame copying of the browser. Starting needs the player's size; when it has none yet (just
    /// made visible) the control starts it by itself on the size change that follows.
    /// </summary>
    private void SetCapture(bool on)
    {
        if (_web is not { } web) return;
        try
        {
            if (CaptureField?.GetValue(web) is not { } capture) return; // not drawn yet: nothing is capturing
            if (!on) StopCaptureMethod!.Invoke(capture, null);
            else if (web.ActualWidth > 0 && web.ActualHeight > 0)
            {
                double dpi = VisualTreeHelper.GetDpi(web).DpiScaleX;
                StartCaptureMethod!.Invoke(capture, new object[] { (int)(web.ActualWidth * dpi), (int)(web.ActualHeight * dpi) });
            }
        }
        catch (Exception ex) when (ex is TargetInvocationException or NullReferenceException or ArgumentException or InvalidOperationException)
        {
            if (_captureWarned) return;
            _captureWarned = true;
            AppLog.Warn($"Couldn't pause the trailer's frame capture: {(ex as TargetInvocationException)?.InnerException?.Message ?? ex.Message}");
        }
    }

    /// <summary>Creates the one browser this player keeps. False when it can't, after showing why.</summary>
    private async Task<bool> Create()
    {
        var web = new WebView2CompositionControl { DefaultBackgroundColor = System.Drawing.Color.Transparent };
        _web = web;
        Content = web;
        try
        {
            string folder = Path.Combine(AppPaths.Root, "WebView");
            string page = Path.Combine(folder, "trailer");
            Directory.CreateDirectory(page);
            await File.WriteAllTextAsync(Path.Combine(page, "index.html"), Html);
            // Trailers play with sound as soon as the page opens, like a console's game page, so the browser
            // mustn't hold back unmuted autoplay until a click (nobody clicks with a controller).
            var options = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
            var env = await CoreWebView2Environment.CreateAsync(null, folder, options);
            await web.EnsureCoreWebView2Async(env);
            var core = web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            // The page is served from a private https name so YouTube sees a normal embedding site.
            core.SetVirtualHostNameToFolderMapping(Host, page, CoreWebView2HostResourceAccessKind.DenyCors);
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
            };
            core.NewWindowRequested += (_, e) =>
            {
                // "Watch on YouTube" and similar links open in the user's browser, never inside OmniDeck.
                e.Handled = true;
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps)
                    Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
            };
            core.NavigationCompleted += (_, _) =>
            {
                ApplyAway(); // started while OmniDeck was in the background
                SuspendIfStopped(core);
            };
            return true;
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            AppLog.Warn($"Trailer couldn't play: {ex.Message}");
            _web = null;
            Content = new TextBlock
            {
                Text = "The trailer needs Microsoft Edge WebView2, which comes with Windows 11.", Foreground = Forms.Res("Muted"), FontSize = 13,
                TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18),
            };
            try { web.Dispose(); } catch (Exception) { } // half-made: let go of what there is
            return false;
        }
    }

    private const string Html = """
        <!doctype html>
        <html><head><meta charset="utf-8"><meta name="referrer" content="strict-origin-when-cross-origin">
        <style>
        html,body{margin:0;height:100%;background:transparent;overflow:hidden;position:relative}
        /* Taller than the frame and centred: the picture still fills it edge to edge, while YouTube's title bar,
           logo and "More videos" strip sit on the hidden top and bottom edges. No pointer, so no hover chrome.
           The frame is laid out at 4K size and scaled down to fit (see fit() below): YouTube picks the stream
           from the player's size, so a big player gets its sharpest one. */
        iframe{border:0;position:absolute;left:0;top:-90px;display:block;pointer-events:none;transform-origin:0 0}
        </style>
        </head><body><script>
        const q = new URLSearchParams(location.search);
        const v = q.get('v') || '', list = q.get('list') || '';
        const okV = /^[A-Za-z0-9_-]{11}$/.test(v), okL = /^[A-Za-z0-9_-]{2,64}$/.test(list);
        // YouTube shows previous / pause / next buttons, with a thin line through them, over every embedded video
        // for its first few seconds, whatever the player settings; an embed can't turn them off. They fade by themselves.
        // enablejsapi lets odSet() below pause and resume the player while OmniDeck is in the background.
        const playing0 = q.get('play') !== '0';
        const common = 'enablejsapi=1&origin=' + encodeURIComponent(location.origin) + '&autoplay=' + (playing0 ? 1 : 0) + '&loop=1&rel=0&playsinline=1&controls=0&disablekb=1&fs=0&iv_load_policy=3&cc_load_policy=0&vq=hd2160';
        const PlayerWidth = 3840; // device pixels YouTube should see: asks for its 4K stream, or the best below it
        function fit(f) {
          const w = document.body.clientWidth, h = document.body.clientHeight + 180;
          const k = Math.max(1, PlayerWidth / (window.devicePixelRatio || 1) / Math.max(1, w));
          f.style.width = (w * k) + 'px';
          f.style.height = (h * k) + 'px';
          f.style.transform = 'scale(' + (1 / k) + ')';
        }
        let src = null;
        if (okL) src = 'https://www.youtube-nocookie.com/embed/' + (okV ? v : 'videoseries') + '?list=' + list + '&' + common;
        else if (okV) src = 'https://www.youtube-nocookie.com/embed/' + v + '?playlist=' + v + '&' + common;
        if (src) {
          const f = document.createElement('iframe');
          f.allow = 'autoplay; encrypted-media; picture-in-picture; fullscreen';
          f.allowFullscreen = true;
          f.src = src;
          fit(f);
          document.body.appendChild(f);
          window.addEventListener('resize', () => fit(f));
          // Pause or play. The player ignores commands until it has loaded, so the wanted state is sent again
          // a few times after each change and after the frame loads.
          let want = playing0;
          const send = () => f.contentWindow && f.contentWindow.postMessage(JSON.stringify({ event: 'command', func: want ? 'playVideo' : 'pauseVideo', args: [] }), '*');
          const sendSoon = () => [0, 400, 1200, 3000].forEach(ms => setTimeout(send, ms));
          window.odSet = play => { want = play; sendSoon(); };
          f.addEventListener('load', sendSoon);
        }
        </script></body></html>
        """;
}
