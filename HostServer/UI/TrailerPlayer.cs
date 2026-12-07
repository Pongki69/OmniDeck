using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using RemoteGameStreamer.Host.Settings;

namespace RemoteGameStreamer.Host.UI;

/// <summary>
/// Plays a game's YouTube trailer on its page: with sound, looping, at the best quality YouTube has, with YouTube's controls and overlays hidden. Uses the Edge
/// WebView2 runtime that comes with Windows. The browser is only created while a trailer is on screen and is
/// torn down when the page closes or a game starts, so it never runs alongside a game.
/// </summary>
public sealed partial class TrailerPlayer : ContentControl
{
    private const string Host = "trailer.omnideck.local";
    private WebView2CompositionControl? _web;
    private Source? _source;

    public TrailerPlayer()
    {
        Focusable = false;
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) Stop();
            else if (_source != null) Start();
        };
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
        if (source == _source && _web != null) return;
        _source = source;
        if (source == null) Stop();
        else if (IsVisible) Start();
    }

    /// <summary>Tears the browser down: no sound, no GPU or CPU use. <see cref="Show"/> brings it back.</summary>
    public void Stop()
    {
        if (_web == null) return;
        var web = _web;
        _web = null;
        Content = null;
        try
        {
            web.Dispose();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            AppLog.Warn($"Trailer player didn't close cleanly: {ex.Message}"); // never take the app down over a video
        }
    }

    private async void Start()
    {
        Stop();
        if (_source is not { } source) return;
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
            if (!ReferenceEquals(_web, web)) return; // closed while starting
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
            core.Navigate($"https://{Host}/index.html?v={source.Video}&list={source.List}");
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            AppLog.Warn($"Trailer couldn't play: {ex.Message}");
            Stop();
            Content = new TextBlock
            {
                Text = "The trailer needs Microsoft Edge WebView2, which comes with Windows 11.", Foreground = Forms.Res("Muted"), FontSize = 13,
                TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18),
            };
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
        const common = 'autoplay=1&loop=1&rel=0&playsinline=1&controls=0&disablekb=1&fs=0&iv_load_policy=3&cc_load_policy=0&vq=hd2160';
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
        }
        </script></body></html>
        """;
}
