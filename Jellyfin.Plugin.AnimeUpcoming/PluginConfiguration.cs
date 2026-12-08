using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.AnimeUpcoming;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>How many days back the "Recently Aired Anime" row looks.</summary>
    public int DaysBack { get; set; } = 7;

    /// <summary>Maximum cards in the row (one per show, its latest episode).</summary>
    public int MaxItems { get; set; } = 30;

    /// <summary>How long AniList results are reused (the row and the Discover page).</summary>
    public int CacheMinutes { get; set; } = 60;

    /// <summary>Use Anime Calendar's score / popularity / adult filters when that plugin is installed.</summary>
    public bool UseCalendarFilters { get; set; } = true;

    /// <summary>Own filters, used when Anime Calendar isn't installed or UseCalendarFilters is off.</summary>
    public bool HideAdult { get; set; } = true;

    /// <summary>AniList average score 0-100; 0 = no limit. Unscored shows pass.</summary>
    public int MinScore { get; set; }

    /// <summary>AniList members; 0 = no limit.</summary>
    public int MinPopularity { get; set; }

    public string SectionTitle { get; set; } = "Recently Aired Anime";
}
