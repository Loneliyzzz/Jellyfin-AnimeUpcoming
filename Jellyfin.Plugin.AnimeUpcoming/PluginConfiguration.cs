using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.AnimeUpcoming;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>AnimeSchedule app token (account settings -> API).</summary>
    public string ApiToken { get; set; } = string.Empty;

    /// <summary>Sub is always shown first. When true, dubbed episodes are appended after the subbed ones.</summary>
    public bool IncludeDub { get; set; }

    /// <summary>How many timetable weeks to read, counting back from the current week. 1 = current week only.</summary>
    public int WeeksBack { get; set; } = 2;

    /// <summary>Maximum cards in the row.</summary>
    public int MaxItems { get; set; } = 30;

    /// <summary>How long to cache the timetable.</summary>
    public int CacheMinutes { get; set; } = 60;

    /// <summary>Optional IANA timezone passed to the API (e.g. Australia/Sydney). Empty = API default (Europe/London).</summary>
    public string TimeZone { get; set; } = string.Empty;

    public string SectionTitle { get; set; } = "Recently Aired Anime";
}
