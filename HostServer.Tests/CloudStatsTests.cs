using System.IO;
using RemoteGameStreamer.Host.Cloud;
using RemoteGameStreamer.Host.Library;
using Xunit;

namespace HostServer.Tests;

public class CloudStatsTests
{
    private static GameEntry Game(string id, string name, params (DateTime Start, int Minutes)[] sessions)
    {
        var g = new GameEntry { Id = id, Name = name, ExePath = $@"C:\Games\{name}.exe" };
        foreach (var (start, minutes) in sessions)
        {
            g.Sessions.Add(new PlaySession { Start = start, End = start.AddMinutes(minutes), RunSeconds = minutes * 60, ActiveSeconds = minutes * 60 });
            g.PlaytimeSeconds += minutes * 60;
            g.LastPlayed = start.AddMinutes(minutes);
        }
        return g;
    }

    private static readonly DateTime T0 = new(2026, 12, 1, 20, 0, 0, DateTimeKind.Local);

    [Fact]
    public void ExportThenImportIntoAnEmptyLibraryRestoresEveryGameAndSession()
    {
        var source = new List<GameEntry> { Game("a", "Halo", (T0, 30), (T0.AddDays(1), 45)), Game("b", "Forza", (T0, 10)), new GameEntry { Id = "c", Name = "Never played" } };
        var json = StatsFile.Write(StatsFile.FromLibrary(source, 482913075, "DESK"));

        var doc = StatsFile.Read(json);
        Assert.Equal(2, doc.Games.Count); // games with no play aren't exported
        Assert.Equal("482913075", doc.Games[0].PcId);

        var target = new List<GameEntry>();
        var result = StatsFile.MergeInto(target, doc);
        Assert.Equal(new StatsImportResult(0, 2, 3), result);
        var halo = target.Single(g => g.Name == "Halo");
        Assert.Equal(2, halo.Sessions.Count);
        Assert.Equal(75 * 60, halo.PlaytimeSeconds);
        Assert.Equal(T0, halo.Sessions[0].Start);
        Assert.Null(halo.ExePath);
    }

    [Fact]
    public void ImportingTheSameFileTwiceAddsNothing()
    {
        var lib = new List<GameEntry> { Game("a", "Halo", (T0, 30)) };
        var doc = StatsFile.Read(StatsFile.Write(StatsFile.FromLibrary(lib, 1, "PC")));
        var result = StatsFile.MergeInto(lib, doc);
        Assert.Equal(0, result.SessionsAdded);
        Assert.Single(lib[0].Sessions);
        Assert.Equal(30 * 60, lib[0].PlaytimeSeconds);
    }

    [Fact]
    public void ImportMatchesByNameWhenTheIdChangedAfterAReinstall()
    {
        var old = new List<GameEntry> { Game("old-id", "Halo", (T0, 30)) };
        var doc = StatsFile.Read(StatsFile.Write(StatsFile.FromLibrary(old, 1, "PC")));
        var fresh = new List<GameEntry> { Game("new-id", "halo ", (T0.AddDays(2), 20)) };
        var result = StatsFile.MergeInto(fresh, doc);
        Assert.Equal(new StatsImportResult(1, 0, 1), result);
        Assert.Single(fresh);
        Assert.Equal(2, fresh[0].Sessions.Count);
        Assert.Equal(T0, fresh[0].Sessions[0].Start); // kept in time order
        Assert.Equal(50 * 60, fresh[0].PlaytimeSeconds);
    }

    [Fact]
    public void AFileWithTotalsOnlyRaisesTheTotalButNeverLowersIt()
    {
        var lib = new List<GameEntry> { Game("a", "Halo", (T0, 30)) };
        var doc = new StatsDocument { App = "phone", Games = { new StatsGame { Id = "x", Name = "Halo", PlaytimeSeconds = 7200 } } };
        StatsFile.MergeInto(lib, doc);
        Assert.Equal(7200, lib[0].PlaytimeSeconds);
        doc.Games[0].PlaytimeSeconds = 60;
        StatsFile.MergeInto(lib, doc);
        Assert.Equal(7200, lib[0].PlaytimeSeconds);
    }

    /// <summary>A file the phone app really exported (captured from the emulator), so the two apps stay compatible.</summary>
    [Fact]
    public void ReadsAFileExportedByThePhone()
    {
        string json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "phone-stats-export.json"));
        var doc = StatsFile.Read(json);
        Assert.Equal("phone", doc.App);
        Assert.Equal(new[] { "Forza Horizon 5", "Elden Ring", "Hades II" }, doc.Games.Select(g => g.Name));

        var lib = new List<GameEntry>();
        var result = StatsFile.MergeInto(lib, doc);
        Assert.Equal(new StatsImportResult(0, 3, 1), result);
        Assert.Equal(41000, lib.Single(g => g.Name == "Forza Horizon 5").PlaytimeSeconds); // totals kept for games without sessions
        Assert.Equal(25000, lib.Single(g => g.Name == "Elden Ring").PlaytimeSeconds);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"format\":\"something-else\",\"version\":1}")]
    [InlineData("{\"format\":\"omnideck-stats\",\"version\":99}")]
    public void ReadRejectsFilesThatArentStatsFiles(string json) =>
        Assert.Throws<InvalidDataException>(() => StatsFile.Read(json));

    [Fact]
    public void ARescanFillsInTheProgramOfARestoredGameInsteadOfAddingItAgain()
    {
        string path = Path.Combine(Path.GetTempPath(), $"lib-{Guid.NewGuid():N}.json");
        try
        {
            var lib = new GameLibrary(path);
            lib.ImportStats(StatsFile.Read(StatsFile.Write(StatsFile.FromLibrary(new[] { Game("old", "Halo", (T0, 30)) }, 1, "PC"))));
            int added = lib.Merge(new[] { new GameEntry { Id = "steam:1", Name = "Halo", Source = GameSource.Steam, InstallDir = @"C:\Steam\Halo" } });
            Assert.Equal(0, added);
            var halo = Assert.Single(lib.Snapshot());
            Assert.Equal(@"C:\Steam\Halo", halo.InstallDir);
            Assert.Single(halo.Sessions);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void FirestoreValuesUseTheTypedJsonFormat()
    {
        var doc = FirestoreClient.Document(new Dictionary<string, object?>
        {
            ["name"] = "Halo",
            ["seconds"] = 90L,
            ["share"] = 0.5,
            ["on"] = true,
            ["when"] = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero),
            ["none"] = null,
            ["map"] = new Dictionary<string, object?> { ["x"] = 1 },
        }).ToJsonString();
        Assert.Contains("\"name\":{\"stringValue\":\"Halo\"}", doc);
        Assert.Contains("\"seconds\":{\"integerValue\":\"90\"}", doc);
        Assert.Contains("\"share\":{\"doubleValue\":0.5}", doc);
        Assert.Contains("\"on\":{\"booleanValue\":true}", doc);
        Assert.Contains("\"when\":{\"timestampValue\":\"2026-12-01T12:00:00.000Z\"}", doc);
        Assert.Contains("\"none\":{\"nullValue\":null}", doc);
        Assert.Contains("\"map\":{\"mapValue\":{\"fields\":{\"x\":{\"integerValue\":\"1\"}}}}", doc);
    }

    [Fact]
    public void MonthSummariesSplitDaysAtMidnightAndSkipOldOrEmptyMonths()
    {
        var now = new DateTime(2026, 12, 7, 12, 0, 0);
        var games = new[]
        {
            Game("a", "Halo", (new DateTime(2026, 11, 30, 23, 0, 0), 120)), // an hour each side of the month change
            Game("b", "Forza", (new DateTime(2025, 6, 1, 10, 0, 0), 60)),   // older than 13 months
        };
        var months = CloudSync.MonthFields(games, "1", now).ToList();
        Assert.Equal(new[] { "2026-11", "2026-12" }, months.Select(m => m.Month));
        var nov = (Dictionary<string, object?>)months[0].Fields["days"]!;
        Assert.Equal(3600L, ((Dictionary<string, object?>)nov["30"]!)["a"]);
        var dec = (Dictionary<string, object?>)months[1].Fields["days"]!;
        Assert.Equal(3600L, ((Dictionary<string, object?>)dec["01"]!)["a"]);
        Assert.Equal("Halo", ((Dictionary<string, object?>)months[1].Fields["names"]!)["a"]);
    }

    [Fact]
    public void GameIconIsTheCoversMiddleSquareAt72Pixels()
    {
        string path = Path.Combine(Path.GetTempPath(), $"cover-{Guid.NewGuid():N}.png");
        try
        {
            // A 300 x 150 picture: the icon is its middle 150 x 150, scaled down.
            var pixels = new byte[300 * 150 * 4];
            for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = 40; pixels[i + 1] = 200; pixels[i + 2] = 120; pixels[i + 3] = 255; }
            var bmp = System.Windows.Media.Imaging.BitmapSource.Create(300, 150, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, 300 * 4);
            using (var file = File.Create(path))
            {
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                enc.Save(file);
            }
            string? icon = null;
            var worker = new Thread(() => icon = GameIcons.For(new GameEntry { Id = Guid.NewGuid().ToString("N"), Name = "X", CoverPath = path }));
            worker.Start();
            worker.Join(); // made off the UI thread, as cloud sync does

            Assert.NotNull(icon);
            var decoded = System.Windows.Media.Imaging.BitmapDecoder.Create(new MemoryStream(Convert.FromBase64String(icon!)),
                System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
            Assert.Equal(72, decoded.PixelWidth);
            Assert.Equal(72, decoded.PixelHeight);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AGameWithoutAPictureHasNoIcon() =>
        Assert.Null(GameIcons.For(new GameEntry { Id = "none", Name = "X", ExePath = @"C:\does
ot\exist.exe" }));
}
