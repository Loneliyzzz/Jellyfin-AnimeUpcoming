using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using Jellyfin.Data.Enums;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AnimeUpcoming;

/// <summary>HSS deserialises its section payload into whatever type the results method declares.</summary>
public class AnimeSectionPayload
{
    public Guid UserId { get; set; }

    public string? AdditionalData { get; set; }
}

/// <summary>
/// Invoked by Home Screen Sections via reflection. Needs a public parameterless constructor
/// (in case HSS instantiates the class) and a static method (works whether or not it does).
///
/// Items imitate HSS's own Sonarr upcoming items (Type Episode plus the EpisodeInfo, FormattedDate
/// and SonarrPoster provider ids), which is what its upcoming-card renderer reads, so this row has
/// the same text layout as Anime Calendar's "Upcoming Anime" row.
/// </summary>
public class AnimeSectionResults
{
    /// <summary>"Episode 10 of 12", a premiere or finale, or just "Episode 10" when the total is unknown.</summary>
    private static string EpisodeInfo(RecentAiring e) =>
        e.Episode == 1 ? "Episode 1 - Premiere"
        : e.TotalEpisodes is int total && e.Episode == total ? $"Episode {e.Episode} - Finale"
        : e.TotalEpisodes is int n ? $"Episode {e.Episode} of {n}"
        : $"Episode {e.Episode}";

    /// <summary>"16 Hours Ago - 08/12/2026", in the date format chosen in HSS.</summary>
    private static string AiredText(DateTimeOffset aired, string format, string delimiter)
    {
        TimeSpan ago = DateTimeOffset.UtcNow - aired;
        DateTime local = aired.UtcDateTime.ToLocalTime();
        int days = Math.Max(1, (DateTime.Now.Date - local.Date).Days);

        string text = ago.TotalMinutes < 60
            ? "Just Aired"
            : ago.TotalHours < 24
                ? $"{(int)ago.TotalHours} {((int)ago.TotalHours == 1 ? "Hour" : "Hours")} Ago"
                : $"{days} {(days == 1 ? "Day" : "Days")} Ago";

        return $"{text} - {FormatDate(local, format, delimiter)}";
    }

    public static QueryResult<BaseItemDto> GetResults(AnimeSectionPayload payload)
    {
        List<BaseItemDto> items = new();

        try
        {
            PluginConfiguration cfg = Plugin.Instance.Configuration;
            IReadOnlyList<RecentAiring> entries = AniListRecent
                .GetRecentAsync(cfg, Math.Clamp(cfg.MaxItems, 1, 100), CancellationToken.None)
                .GetAwaiter()
                .GetResult();

            (string format, string delimiter) = HssDateFormat();

            foreach (RecentAiring e in entries)
            {
                string id = e.MediaId.ToString(CultureInfo.InvariantCulture);
                Dictionary<string, string> ids = new()
                {
                    ["AniList"] = id,
                    ["EpisodeInfo"] = EpisodeInfo(e),
                    ["FormattedDate"] = AiredText(e.AiredAt, format, delimiter)
                };

                if (e.PosterUrl != null)
                {
                    // The fragment tells the home script which show the card is and which badge to
                    // draw (HSS's upcoming cards render no item data). Browsers ignore it when
                    // loading the image.
                    ids["SonarrPoster"] = e.PosterUrl + "#au&id=" + id + "&air=aired";
                }

                items.Add(new BaseItemDto
                {
                    // Stable per airing, so the home screen doesn't see "new" items on every load.
                    Id = new Guid(MD5.HashData(Encoding.UTF8.GetBytes($"anime-upcoming-recent-{e.MediaId}-{e.Episode}"))),
                    Name = e.Title,
                    SeriesName = e.Title,
                    Type = BaseItemKind.Episode,
                    IndexNumber = e.Episode,
                    PremiereDate = e.AiredAt.UtcDateTime,
                    ProviderIds = ids
                });
            }
        }
        catch (Exception ex)
        {
            AniListRecent.Logger?.LogError(ex, "Anime Upcoming: failed to build section results.");
        }

        return new QueryResult<BaseItemDto>
        {
            Items = items,
            StartIndex = 0,
            TotalRecordCount = items.Count
        };
    }

    private static string FormatDate(DateTime date, string format, string d) => format.ToUpperInvariant() switch
    {
        "DD/MM/YYYY" => date.ToString($"dd'{d}'MM'{d}'yyyy", CultureInfo.InvariantCulture),
        "MM/DD/YYYY" => date.ToString($"MM'{d}'dd'{d}'yyyy", CultureInfo.InvariantCulture),
        "DD/MM" => date.ToString($"dd'{d}'MM", CultureInfo.InvariantCulture),
        "MM/DD" => date.ToString($"MM'{d}'dd", CultureInfo.InvariantCulture),
        _ => date.ToString($"yyyy'{d}'MM'{d}'dd", CultureInfo.InvariantCulture)
    };

    /// <summary>Use the date format the admin picked in HSS, so this row matches its other rows.</summary>
    private static (string Format, string Delimiter) HssDateFormat()
    {
        try
        {
            Type? pluginType = AssemblyLoadContext.All
                .SelectMany(c => c.Assemblies)
                .FirstOrDefault(a => a.FullName?.Contains(".HomeScreenSections") ?? false)?
                .GetType("Jellyfin.Plugin.HomeScreenSections.HomeScreenSectionsPlugin");

            object? instance = pluginType?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            object? config = instance?.GetType().GetProperty("Configuration")?.GetValue(instance);
            string? format = config?.GetType().GetProperty("DateFormat")?.GetValue(config) as string;
            string? delimiter = config?.GetType().GetProperty("DateDelimiter")?.GetValue(config) as string;

            return (string.IsNullOrEmpty(format) ? "YYYY/MM/DD" : format, delimiter ?? "/");
        }
        catch (Exception)
        {
            return ("YYYY/MM/DD", "/");
        }
    }
}
