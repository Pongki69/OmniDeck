using System.Globalization;

namespace RemoteGameStreamer.Host.Library;

/// <summary>Every time of day OmniDeck shows uses the 12-hour clock: "2:30 PM".</summary>
public static class ClockFormat
{
    /// <summary>"2:30 PM".</summary>
    public static string Time(DateTime t) => t.ToString("h:mm tt", CultureInfo.InvariantCulture);

    /// <summary>"2:30:05 PM".</summary>
    public static string TimeWithSeconds(DateTime t) => t.ToString("h:mm:ss tt", CultureInfo.InvariantCulture);
}
