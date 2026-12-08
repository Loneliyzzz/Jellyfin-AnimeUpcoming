using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AnimeUpcoming;

/// <summary>One show's most recent episode, from AniList's airing schedule.</summary>
public sealed record RecentAiring(
    int MediaId,
    string Title,
    int Episode,
    int? TotalEpisodes,
    DateTimeOffset AiredAt,
    string? PosterUrl);

/// <summary>
/// Recently aired episodes from AniList's airing schedule (the original Japanese broadcast).
/// Fetched newest first and cached, because AniList's API is rate limited and shared by every
/// home page load; paging stops as soon as the row has enough shows.
/// </summary>
public static class AniListRecent
{
    private const string Endpoint = "https://graphql.anilist.co";
    private const int PerPage = 50;   // AniList's maximum
    private const int MaxPages = 8;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static (string Key, DateTime When, List<RecentAiring> Items)? _cache;

    public static ILogger? Logger { get; set; }

    private const string Query = @"
query ($start: Int, $end: Int, $page: Int, $perPage: Int) {
  Page(page: $page, perPage: $perPage) {
    pageInfo { hasNextPage }
    airingSchedules(airingAt_greater: $start, airingAt_lesser: $end, sort: TIME_DESC) {
      episode
      airingAt
      media {
        id
        isAdult
        episodes
        averageScore
        popularity
        title { romaji english native }
        coverImage { extraLarge large }
      }
    }
  }
}";

    /// <summary>The filters in use: Anime Calendar's when it is installed and the option is on, else this plugin's.</summary>
    public static (bool HideAdult, int MinScore, int MinPopularity) Filters(PluginConfiguration cfg)
    {
        if (cfg.UseCalendarFilters && CalendarFilters() is { } calendar)
        {
            return calendar;
        }

        return (cfg.HideAdult, cfg.MinScore, cfg.MinPopularity);
    }

    /// <summary>Up to <paramref name="max"/> shows, one card each (their latest episode), newest first.</summary>
    public static async Task<IReadOnlyList<RecentAiring>> GetRecentAsync(PluginConfiguration cfg, int max, CancellationToken ct)
    {
        (bool hideAdult, int minScore, int minPopularity) = Filters(cfg);
        int days = Math.Clamp(cfg.DaysBack, 1, 14);

        // The window ends at the top of the next hour and is cached for CacheMinutes; entries that
        // haven't aired yet are dropped when reading, so the cache can be reused all hour.
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long end = now - (now % 3600) + 3600;
        long start = end - (days * 86400L) - 3600;
        string key = $"{end}:{days}:{max}:{hideAdult}:{minScore}:{minPopularity}";

        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            TimeSpan ttl = TimeSpan.FromMinutes(Math.Clamp(cfg.CacheMinutes, 5, 1440));
            List<RecentAiring> items;
            if (_cache is { } hit && hit.Key == key && DateTime.UtcNow - hit.When < ttl)
            {
                items = hit.Items;
            }
            else
            {
                items = await FetchAsync(start, end, max, hideAdult, minScore, minPopularity, ct).ConfigureAwait(false)
                        ?? (_cache?.Items ?? new List<RecentAiring>());
                _cache = (key, DateTime.UtcNow, items);
            }

            DateTimeOffset cutoff = DateTimeOffset.UtcNow;
            return items.Where(i => i.AiredAt <= cutoff).Take(max).ToList();
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Null when AniList fails, so the caller can keep showing the last good result.</summary>
    private static async Task<List<RecentAiring>?> FetchAsync(
        long start, long end, int max, bool hideAdult, int minScore, int minPopularity, CancellationToken ct)
    {
        List<RecentAiring> items = new();
        HashSet<int> seen = new();
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        try
        {
            // Not-yet-aired entries in the last hour of the window come first (newest first); they
            // don't count toward the limit, so fetch until max shows have aired.
            for (int page = 1; page <= MaxPages; page++)
            {
                string body = JsonSerializer.Serialize(new
                {
                    query = Query,
                    variables = new { start, end, page, perPage = PerPage }
                });

                using HttpRequestMessage req = new(HttpMethod.Post, Endpoint)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
                req.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));

                using HttpResponseMessage resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
                string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    Logger?.LogWarning("Anime Upcoming: AniList returned HTTP {Code} for recent airings.", (int)resp.StatusCode);
                    return page == 1 ? null : items;
                }

                using JsonDocument doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("data", out JsonElement data) ||
                    !data.TryGetProperty("Page", out JsonElement pageEl) ||
                    !pageEl.TryGetProperty("airingSchedules", out JsonElement list) ||
                    list.ValueKind != JsonValueKind.Array)
                {
                    Logger?.LogWarning("Anime Upcoming: unexpected AniList response for recent airings.");
                    return page == 1 ? null : items;
                }

                foreach (JsonElement entry in list.EnumerateArray())
                {
                    if (!entry.TryGetProperty("media", out JsonElement media) || media.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    int id = Int(media, "id") ?? 0;
                    long airedAt = Long(entry, "airingAt");
                    if (id == 0 || seen.Contains(id) || !Passes(media, hideAdult, minScore, minPopularity))
                    {
                        continue;
                    }

                    // An upcoming episode in the window's last hour: skip it without claiming the show,
                    // so its previous episode can still be listed.
                    if (airedAt > now)
                    {
                        continue;
                    }

                    seen.Add(id);
                    items.Add(new RecentAiring(
                        id,
                        Title(media),
                        Int(entry, "episode") ?? 0,
                        Int(media, "episodes") is int total && total > 0 ? total : null,
                        DateTimeOffset.FromUnixTimeSeconds(airedAt),
                        Poster(media)));
                }

                bool more = pageEl.TryGetProperty("pageInfo", out JsonElement info) &&
                            info.TryGetProperty("hasNextPage", out JsonElement next) &&
                            next.ValueKind == JsonValueKind.True;
                if (!more || items.Count >= max)
                {
                    break;
                }
            }

            return items;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            Logger?.LogWarning(ex, "Anime Upcoming: AniList request for recent airings failed.");
            return items.Count > 0 ? items : null;
        }
    }

    /// <summary>Same rule as Anime Calendar: a show with no score yet passes the score check, but still needs the popularity.</summary>
    private static bool Passes(JsonElement media, bool hideAdult, int minScore, int minPopularity)
    {
        if (hideAdult && media.TryGetProperty("isAdult", out JsonElement adult) && adult.ValueKind == JsonValueKind.True)
        {
            return false;
        }

        if (minPopularity > 0 && (Int(media, "popularity") ?? 0) < minPopularity)
        {
            return false;
        }

        return minScore <= 0 || Int(media, "averageScore") is not int score || score >= minScore;
    }

    /// <summary>Anime Calendar's filter settings, read by reflection so neither plugin needs the other.</summary>
    private static (bool, int, int)? CalendarFilters()
    {
        try
        {
            Type? pluginType = AssemblyLoadContext.All
                .SelectMany(c => c.Assemblies)
                .FirstOrDefault(a => a.GetName().Name == "Jellyfin.Plugin.AnimeCalendar")?
                .GetType("Jellyfin.Plugin.AnimeCalendar.Plugin");

            object? instance = pluginType?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            object? config = instance?.GetType().GetProperty("Configuration")?.GetValue(instance);
            if (config == null)
            {
                return null;
            }

            Type t = config.GetType();
            return (
                t.GetProperty("HideAdult")?.GetValue(config) as bool? ?? true,
                t.GetProperty("MinScore")?.GetValue(config) as int? ?? 0,
                t.GetProperty("MinPopularity")?.GetValue(config) as int? ?? 0);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string Title(JsonElement media) =>
        media.TryGetProperty("title", out JsonElement t) && t.ValueKind == JsonValueKind.Object
            ? Str(t, "english") ?? Str(t, "romaji") ?? Str(t, "native") ?? "Untitled"
            : "Untitled";

    private static string? Poster(JsonElement media) =>
        media.TryGetProperty("coverImage", out JsonElement c) && c.ValueKind == JsonValueKind.Object
            ? Str(c, "extraLarge") ?? Str(c, "large")
            : null;

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    private static long Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
}
