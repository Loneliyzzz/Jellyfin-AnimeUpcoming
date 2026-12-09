using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AnimeUpcoming;

/// <summary>
/// Minimal AniList GraphQL client. Queries run server-side and are cached, because AniList's
/// API is currently in a degraded state limited to 30 requests per minute, which every viewer
/// of the page would otherwise share. The home view is a single request using aliased Page
/// queries rather than one request per row.
/// </summary>
public static class AniListClient
{
    private const string Endpoint = "https://graphql.anilist.co";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, (DateTime When, string Json)> Cache = new();

    public static ILogger? Logger { get; set; }

    private const string Fields = @"
  id
  siteUrl
  title { romaji english native }
  coverImage { large color }
  averageScore
  format
  episodes
  status
  season
  seasonYear
  genres
  startDate { year month day }
  nextAiringEpisode { episode airingAt }";

    private static readonly string HomeQuery = $@"
query ($season: MediaSeason, $seasonYear: Int, $nextSeason: MediaSeason, $nextYear: Int, $perPage: Int) {{
  trending: Page(page: 1, perPage: $perPage) {{
    media(type: ANIME, isAdult: false, sort: TRENDING_DESC) {{{Fields} }}
  }}
  season: Page(page: 1, perPage: $perPage) {{
    media(type: ANIME, isAdult: false, season: $season, seasonYear: $seasonYear, sort: POPULARITY_DESC) {{{Fields} }}
  }}
  nextSeason: Page(page: 1, perPage: $perPage) {{
    media(type: ANIME, isAdult: false, season: $nextSeason, seasonYear: $nextYear, sort: POPULARITY_DESC) {{{Fields} }}
  }}
  popular: Page(page: 1, perPage: $perPage) {{
    media(type: ANIME, isAdult: false, sort: POPULARITY_DESC) {{{Fields} }}
  }}
  top: Page(page: 1, perPage: $perPage) {{
    media(type: ANIME, isAdult: false, sort: SCORE_DESC) {{{Fields} }}
  }}
}}";

    private static readonly string SearchQuery = $@"
query ($page: Int, $perPage: Int, $search: String, $genre: [String], $seasonYear: Int,
       $season: MediaSeason, $format: [MediaFormat], $status: MediaStatus, $sort: [MediaSort]) {{
  Page(page: $page, perPage: $perPage) {{
    pageInfo {{ currentPage hasNextPage }}
    media(type: ANIME, isAdult: false, search: $search, genre_in: $genre, seasonYear: $seasonYear,
          season: $season, format_in: $format, status: $status, sort: $sort) {{{Fields} }}
  }}
}}";

    /// <summary>Everything the detail panel shows, for one anime.</summary>
    private const string DetailsQuery = @"
query ($id: Int) {
  Media(id: $id, type: ANIME) {
    id
    siteUrl
    title { romaji english native }
    synonyms
    coverImage { extraLarge large color }
    bannerImage
    description(asHtml: false)
    format
    status
    episodes
    duration
    season
    seasonYear
    startDate { year month day }
    endDate { year month day }
    averageScore
    popularity
    favourites
    genres
    source
    countryOfOrigin
    studios(isMain: true) { nodes { name } }
    trailer { id site thumbnail }
    nextAiringEpisode { episode airingAt }
    externalLinks { site url type color }
    characters(sort: [ROLE, RELEVANCE, ID], perPage: 12) {
      edges {
        role
        node { name { full } image { medium } }
        voiceActors(language: JAPANESE, sort: [RELEVANCE, ID]) { name { full } image { medium } }
      }
    }
    relations {
      edges {
        relationType(version: 2)
        node { id type format status seasonYear title { romaji english } coverImage { large color } }
      }
    }
  }
}";

    public static Task<string> GetDetailsAsync(int id, int cacheMinutes, CancellationToken ct)
    {
        Dictionary<string, object?> variables = new() { ["id"] = id };
        return RunAsync($"details:{id}", DetailsQuery, variables, cacheMinutes, ct);
    }

    public static Task<string> GetHomeAsync(int cacheMinutes, CancellationToken ct)
    {
        (string season, int year) current = CurrentSeason(DateTime.UtcNow);
        (string season, int year) next = NextSeason(current);

        Dictionary<string, object?> variables = new()
        {
            ["perPage"] = 20,   // enough to scroll a row sideways
            ["season"] = current.season,
            ["seasonYear"] = current.year,
            ["nextSeason"] = next.season,
            ["nextYear"] = next.year
        };

        return RunAsync("home", HomeQuery, variables, cacheMinutes, ct);
    }

    /// <summary>One list, paged. Valid keys: trending, season, next-season, popular, top.</summary>
    public static Task<string> GetListAsync(string list, int page, int cacheMinutes, CancellationToken ct)
    {
        string key = (list ?? "trending").ToLowerInvariant();
        (string season, int year) current = CurrentSeason(DateTime.UtcNow);
        (string season, int year) next = NextSeason(current);

        Dictionary<string, object?> variables = new()
        {
            ["page"] = Math.Clamp(page, 1, 20),
            ["perPage"] = 30
        };

        switch (key)
        {
            case "season":
                variables["sort"] = new[] { "POPULARITY_DESC" };
                variables["season"] = current.season;
                variables["seasonYear"] = current.year;
                break;
            case "next-season":
                variables["sort"] = new[] { "POPULARITY_DESC" };
                variables["season"] = next.season;
                variables["seasonYear"] = next.year;
                break;
            case "popular":
                variables["sort"] = new[] { "POPULARITY_DESC" };
                break;
            case "top":
                variables["sort"] = new[] { "SCORE_DESC" };
                break;
            default:
                key = "trending";
                variables["sort"] = new[] { "TRENDING_DESC" };
                break;
        }

        return RunAsync($"list:{key}:{variables["page"]}", SearchQuery, variables, cacheMinutes, ct);
    }

    public static Task<string> SearchAsync(
        string? search, string? genre, int? year, string? season, string? format, string? status,
        int page, int cacheMinutes, CancellationToken ct)
    {
        Dictionary<string, object?> variables = new()
        {
            ["page"] = Math.Clamp(page, 1, 20),
            ["perPage"] = 30
        };

        if (!string.IsNullOrWhiteSpace(search))
        {
            variables["search"] = search.Trim();
            variables["sort"] = new[] { "SEARCH_MATCH" };
        }
        else
        {
            variables["sort"] = new[] { "POPULARITY_DESC" };
        }

        if (!string.IsNullOrWhiteSpace(genre)) { variables["genre"] = new[] { genre.Trim() }; }
        if (year is > 1900 and < 2200) { variables["seasonYear"] = year; }
        if (IsEnum(season)) { variables["season"] = season!.ToUpperInvariant(); }
        if (IsEnum(format)) { variables["format"] = new[] { format!.ToUpperInvariant() }; }
        if (IsEnum(status)) { variables["status"] = status!.ToUpperInvariant(); }

        string key = "search:" + string.Join('|', variables.OrderBy(k => k.Key)
            .Select(k => k.Key + "=" + (k.Value is string[] a ? string.Join(',', a) : k.Value)));

        // Searches are typed, so cache them briefly rather than for the full configured window.
        return RunAsync(key, SearchQuery, variables, Math.Min(cacheMinutes, 10), ct);
    }

    /// <summary>Guards against anything that isn't a bare GraphQL enum name.</summary>
    private static bool IsEnum(string? v) =>
        !string.IsNullOrWhiteSpace(v) && v.All(c => char.IsAsciiLetter(c) || c == '_');

    private static async Task<string> RunAsync(
        string cacheKey, string query, Dictionary<string, object?> variables, int cacheMinutes, CancellationToken ct)
    {
        const string Empty = "{\"data\":null}";

        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            TimeSpan ttl = TimeSpan.FromMinutes(Math.Max(1, cacheMinutes));
            if (Cache.TryGetValue(cacheKey, out var hit) && DateTime.UtcNow - hit.When < ttl)
            {
                return hit.Json;
            }

            string body = JsonSerializer.Serialize(new { query, variables });

            using HttpRequestMessage req = new(HttpMethod.Post, Endpoint)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            req.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));

            using HttpResponseMessage resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                Logger?.LogWarning("Anime Upcoming: AniList returned HTTP {Code} for '{Key}'.", (int)resp.StatusCode, cacheKey);
                return Cache.TryGetValue(cacheKey, out var stale) ? stale.Json : Empty;
            }

            // Keep the cache from growing without bound on a busy search box.
            if (Cache.Count > 200)
            {
                foreach (string old in Cache.OrderBy(k => k.Value.When).Take(100).Select(k => k.Key).ToList())
                {
                    Cache.Remove(old);
                }
            }

            Cache[cacheKey] = (DateTime.UtcNow, json);
            return json;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Logger?.LogWarning(ex, "Anime Upcoming: AniList request failed.");
            return Cache.TryGetValue(cacheKey, out var stale) ? stale.Json : Empty;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static (string, int) CurrentSeason(DateTime utc) => utc.Month switch
    {
        12 => ("WINTER", utc.Year + 1),
        1 or 2 => ("WINTER", utc.Year),
        >= 3 and <= 5 => ("SPRING", utc.Year),
        >= 6 and <= 8 => ("SUMMER", utc.Year),
        _ => ("FALL", utc.Year)
    };

    private static (string, int) NextSeason((string season, int year) c) => c.season switch
    {
        "WINTER" => ("SPRING", c.year),
        "SPRING" => ("SUMMER", c.year),
        "SUMMER" => ("FALL", c.year),
        _ => ("WINTER", c.year + 1)
    };
}
