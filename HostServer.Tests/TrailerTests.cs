using RemoteGameStreamer.Host.Library;
using RemoteGameStreamer.Host.UI;
using Xunit;

namespace HostServer.Tests;

public class TrailerLinkTests
{
    // A WebView2 SDK update that renames these would bring back the endless frame capture behind games.
    [Fact]
    public void CanStopTheBrowsersFrameCapture() => Assert.True(TrailerPlayer.CanPauseCapture);

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://youtube.com/watch?feature=share&v=dQw4w9WgXcQ&t=30", "dQw4w9WgXcQ")]
    [InlineData("youtu.be/dQw4w9WgXcQ?si=abc", "dQw4w9WgXcQ")]
    [InlineData("https://m.youtube.com/shorts/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    public void ReadsTheVideoId(string link, string id) => Assert.Equal(id, TrailerPlayer.VideoId(link));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://example.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/watch?v=short")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ\"><script>")]
    [InlineData("javascript:alert(1)")]
    public void RejectsAnythingElse(string? link) => Assert.Null(TrailerPlayer.Parse(link));

    [Theory]
    [InlineData("https://www.youtube.com/playlist?list=PLx0sYbCqOb8TBPRdmBHs5Iftvv9TPboYG", null, "PLx0sYbCqOb8TBPRdmBHs5Iftvv9TPboYG")]
    [InlineData("https://youtube.com/watch?v=dQw4w9WgXcQ&list=PLx0sYbCqOb8TBPRdmBHs5Iftvv9TPboYG&index=3", "dQw4w9WgXcQ", "PLx0sYbCqOb8TBPRdmBHs5Iftvv9TPboYG")]
    [InlineData("https://www.youtube.com/embed/videoseries?list=PLx0sYbCqOb8TBPRdmBHs5Iftvv9TPboYG", null, "PLx0sYbCqOb8TBPRdmBHs5Iftvv9TPboYG")]
    [InlineData("PLx0sYbCqOb8TBPRdmBHs5Iftvv9TPboYG", null, "PLx0sYbCqOb8TBPRdmBHs5Iftvv9TPboYG")]
    // A Mix (RD…) won't play embedded, so its video plays on its own.
    [InlineData("https://youtu.be/oJ00ggFb8A0?list=RDoJ00ggFb8A0", "oJ00ggFb8A0", null)]
    public void ReadsPlaylists(string link, string? video, string? list) =>
        Assert.Equal(new TrailerPlayer.Source(video, list), TrailerPlayer.Parse(link));

    [Theory]
    [InlineData("https://www.youtube.com/playlist?list=RDoJ00ggFb8A0")]
    [InlineData("https://www.youtube.com/playlist?list=PL\"><script>")]
    [InlineData("https://example.com/playlist?list=PLx0sYbCqOb8TBPRdmBHs5Iftvv9TPboYG")]
    public void RejectsBadPlaylists(string link) => Assert.Null(TrailerPlayer.Parse(link));
}

public class BannerFramingTests
{
    [Fact]
    public void OldGamesUseThePosterFramingForTheBanner()
    {
        var g = new GameEntry { CoverCrop = new CoverCrop { X = 0.2, Zoom = 2 } };
        Assert.Same(g.CoverCrop, g.BannerFraming);
    }

    [Fact]
    public void ABannerFramingOfItsOwnWins()
    {
        var g = new GameEntry { CoverCrop = new CoverCrop { X = 0.2 }, BannerCrop = new CoverCrop() };
        Assert.Same(g.BannerCrop, g.BannerFraming);
    }
}
