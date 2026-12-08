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
/// </summary>
public class AnimeSectionResults
{
    /// <summary>
    /// "E12", or "E7-12" when several episodes drop at once. AnimeSchedule's timetable
    /// carries no episode titles, so there is nothing to put after the number.
    /// </summary>
    private static string? EpisodeLabel(AnimeEntry e)
    {
        if (e.EpisodeNumber is not int last)
        {
            return null;
        }

        return e.FirstEpisodeNumber is int first && first > 0 && first < last
            ? $"E{first}-{last}"
            : $"E{last}";
    }

    public static QueryResult<BaseItemDto> GetResults(AnimeSectionPayload payload)
    {
        List<BaseItemDto> items = new();

        try
        {
            PluginConfiguration cfg = Plugin.Instance.Configuration;
            IReadOnlyList<AnimeEntry> entries = AnimeScheduleClient
                .GetRecentlyAiredAsync(cfg, CancellationToken.None)
                .GetAwaiter()
                .GetResult();

            foreach (AnimeEntry e in entries.Take(Math.Max(1, cfg.MaxItems)))
            {
                Dictionary<string, string> ids = new();

                // This is the key HSS's own Discover section uses to hand a poster URL to the frontend.
                if (e.PosterUrl != null)
                {
                    ids["JellyseerrPoster"] = e.PosterUrl;
                }

                ids["AirType"] = e.AirType;

                if (e.PageUrl != null)
                {
                    ids["AnimeSchedule"] = e.PageUrl;
                }

                items.Add(new BaseItemDto
                {
                    Name = e.Title,
                    Overview = EpisodeLabel(e),
                    SourceType = "tv",
                    PremiereDate = e.EpisodeDate.UtcDateTime,
                    ProviderIds = ids
                });
            }
        }
        catch (Exception ex)
        {
            AnimeScheduleClient.Logger?.LogError(ex, "Anime Upcoming: failed to build section results.");
        }

        return new QueryResult<BaseItemDto>
        {
            Items = items,
            StartIndex = 0,
            TotalRecordCount = items.Count
        };
    }
}
