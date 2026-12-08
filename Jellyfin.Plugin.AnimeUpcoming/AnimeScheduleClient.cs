using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AnimeUpcoming;

public sealed record AnimeEntry(
    string Title,
    string AirType,
    int? EpisodeNumber,
    int? FirstEpisodeNumber,
    DateTimeOffset EpisodeDate,
    string? PosterUrl,
    string? PageUrl,
    int? Episodes = null,
    string? English = null,
    string? Romaji = null);

public static class AnimeScheduleClient
{
    private const string ApiBase = "https://animeschedule.net/api/v3";
    private const string ImageBase = "https://img.animeschedule.net/production/assets/public/img/";
    private const string SiteBase = "https://animeschedule.net/anime/";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static IReadOnlyList<AnimeEntry> _cache = Array.Empty<AnimeEntry>();
    private static string _cacheKey = string.Empty;
    private static DateTime _cacheUtc = DateTime.MinValue;

    public static ILogger? Logger { get; set; }

    public static async Task<IReadOnlyList<AnimeEntry>> GetRecentlyAiredAsync(PluginConfiguration cfg, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cfg.ApiToken))
        {
            Logger?.LogWarning("Anime Upcoming: no AnimeSchedule API token configured.");
            return Array.Empty<AnimeEntry>();
        }

        string key = $"{cfg.ApiToken}|{cfg.IncludeDub}|{cfg.WeeksBack}|{cfg.TimeZone}";

        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            TimeSpan ttl = TimeSpan.FromMinutes(Math.Max(5, cfg.CacheMinutes));
            if (key == _cacheKey && DateTime.UtcNow - _cacheUtc < ttl)
            {
                return _cache;
            }

            // Sub first, always.
            List<AnimeEntry> all = await FetchAsync(cfg, "sub", ct).ConfigureAwait(false);
            if (cfg.IncludeDub)
            {
                all.AddRange(await FetchAsync(cfg, "dub", ct).ConfigureAwait(false));
            }

            _cache = all;
            _cacheKey = key;
            _cacheUtc = DateTime.UtcNow;
            return _cache;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            Logger?.LogWarning(ex, "Anime Upcoming: AnimeSchedule request failed; serving cached data (if any).");
            return key == _cacheKey ? _cache : Array.Empty<AnimeEntry>();
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<List<AnimeEntry>> FetchAsync(PluginConfiguration cfg, string airType, CancellationToken ct)
    {
        int weeks = Math.Clamp(cfg.WeeksBack, 1, 4);
        DateTime now = DateTime.UtcNow;
        List<AnimeEntry> found = new();

        for (int w = 0; w < weeks; w++)
        {
            DateTime d = now.AddDays(-7 * w);
            List<string> query = new();
            if (w > 0)
            {
                // Assumes AnimeSchedule uses ISO week numbers; the docs only say "the week's number in a year".
                query.Add($"week={ISOWeek.GetWeekOfYear(d)}");
                query.Add($"year={ISOWeek.GetYear(d)}");
            }

            if (!string.IsNullOrWhiteSpace(cfg.TimeZone))
            {
                query.Add($"tz={Uri.EscapeDataString(cfg.TimeZone.Trim())}");
            }

            string url = $"{ApiBase}/timetables/{airType}" + (query.Count > 0 ? "?" + string.Join("&", query) : string.Empty);

            using HttpRequestMessage req = new(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiToken.Trim());
            using HttpResponseMessage resp = await Http.SendAsync(req, ct).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                if (w == 0)
                {
                    resp.EnsureSuccessStatusCode(); // throws -> handled by caller
                }

                Logger?.LogWarning("Anime Upcoming: {Url} returned HTTP {Code}; skipping that week.", url, (int)resp.StatusCode);
                continue;
            }

            await using Stream stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                Logger?.LogWarning("Anime Upcoming: unexpected timetable response shape.");
                continue;
            }

            foreach (JsonElement el in doc.RootElement.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string? title = Str(el, "Title");
                if (string.IsNullOrWhiteSpace(title) || !Date(el, "EpisodeDate", out DateTimeOffset when))
                {
                    continue;
                }

                if (when > DateTimeOffset.UtcNow)
                {
                    continue; // not aired yet
                }

                // Docs: "sub" falls back to "raw" when no sub release exists, so trust the entry's own airType.
                string actualType = (Str(el, "AirType") ?? airType).ToLowerInvariant();
                if (actualType != "sub" && actualType != "dub" && actualType != "raw")
                {
                    actualType = airType;
                }

                string? route = Str(el, "Route");
                string? img = Str(el, "ImageVersionRoute");

                found.Add(new AnimeEntry(
                    title,
                    actualType,
                    Int(el, "EpisodeNumber"),
                    Int(el, "SubtractedEpisodeNumber"),
                    when,
                    string.IsNullOrEmpty(img) ? null : ImageBase + img,
                    string.IsNullOrEmpty(route) ? null : SiteBase + route,
                    Int(el, "Episodes") is int total && total > 0 ? total : null,
                    Str(el, "English"),
                    Str(el, "Romaji")));
            }
        }

        // One card per show (its latest aired episode), most recent first.
        return found
            .GroupBy(e => e.PageUrl ?? e.Title)
            .Select(g => g.OrderByDescending(e => e.EpisodeDate).First())
            .OrderByDescending(e => e.EpisodeDate)
            .ToList();
    }

    private static JsonElement? Find(JsonElement el, string name)
    {
        foreach (JsonProperty p in el.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return p.Value;
            }
        }

        return null;
    }

    private static string? Str(JsonElement el, string name)
    {
        JsonElement? v = Find(el, name);
        return v is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;
    }

    private static int? Int(JsonElement el, string name)
    {
        JsonElement? v = Find(el, name);
        return v is { ValueKind: JsonValueKind.Number } n && n.TryGetInt32(out int i) ? i : null;
    }

    private static bool Date(JsonElement el, string name, out DateTimeOffset result)
    {
        result = default;
        string? s = Str(el, name);
        return s != null && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out result);
    }
}
