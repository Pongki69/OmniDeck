using System.IO;
using System.Windows;
using Microsoft.Win32;
using RemoteGameStreamer.Host.Cloud;

namespace RemoteGameStreamer.Host.UI;

/// <summary>Export and Import of the play-stats file (the same JSON the phone and the Drive backup use).</summary>
public static class StatsTransfer
{
    private const string Filter = "OmniDeck stats (*.json)|*.json|All files (*.*)|*.*";

    public static async void Export(Window? owner, AppServices app)
    {
        var dialog = new SaveFileDialog
        {
            FileName = StatsFile.DefaultFileName(DateTime.Now),
            Filter = Filter,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Title = "Export play stats",
        };
        if (dialog.ShowDialog(owner) != true) return;
        string path = dialog.FileName;
        try
        {
            var doc = StatsFile.FromLibrary(app.Library.Snapshot(), app.Settings.Current.DeviceId, Environment.MachineName);
            await File.WriteAllTextAsync(path, StatsFile.Write(doc));
            AppLog.Info($"Play stats exported to {path} ({doc.Games.Count} games).");
            Toast.Show($"Exported stats for {doc.Games.Count} game{(doc.Games.Count == 1 ? "" : "s")}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error($"Couldn't export play stats: {ex.Message}");
            Toast.Show("Couldn't save the stats file");
        }
    }

    public static async void Import(Window? owner, AppServices app)
    {
        var dialog = new OpenFileDialog { Filter = Filter, Title = "Import play stats" };
        if (dialog.ShowDialog(owner) != true) return;
        try
        {
            var doc = StatsFile.Read(await File.ReadAllTextAsync(dialog.FileName));
            var result = app.Library.ImportStats(doc);
            AppLog.Info($"Play stats imported from {dialog.FileName}: {result.GamesMatched} games matched, {result.GamesAdded} added, {result.SessionsAdded} sessions added.");
            Toast.Show(Describe(result));
        }
        catch (InvalidDataException ex)
        {
            Toast.Show(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error($"Couldn't import play stats: {ex.Message}");
            Toast.Show("Couldn't read the stats file");
        }
    }

    public static string Describe(StatsImportResult r) =>
        r.SessionsAdded == 0 && r.GamesAdded == 0
            ? "Nothing new: this history is already here"
            : $"Added {r.SessionsAdded} session{(r.SessionsAdded == 1 ? "" : "s")}" + (r.GamesAdded > 0 ? $" and {r.GamesAdded} game{(r.GamesAdded == 1 ? "" : "s")}" : "");
}
