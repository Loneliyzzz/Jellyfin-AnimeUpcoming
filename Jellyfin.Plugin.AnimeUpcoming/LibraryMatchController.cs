using System.Globalization;
using System.Net.Mime;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.AnimeUpcoming;

/// <summary>
/// Finds an AniList show in the signed-in user's library, so the home rows can open its Jellyfin
/// page instead of the Discover panel. Authorised (the home script sends the user's token) and run
/// as that user, so it only ever sees libraries the user can see.
///
/// Matching, strongest first: an AniList provider id on the series (the AniList metadata plugin sets
/// one), then the show's titles and synonyms, then the same with "Season 2" / "2nd Season" / "Part 2"
/// style suffixes removed (libraries usually hold all seasons under one series), then its prequel's
/// titles. When a season number can be read from the title and the series has that season, the
/// season's page is returned.
/// </summary>
[ApiController]
[Route("AnimeUpcoming")]
[Authorize]
public class LibraryMatchController : ControllerBase
{
    private static readonly Regex SeasonSuffix = new(
        @"\s*(?:[:\-]\s*)?(?:(?:season|series)\s*(\d+)|(\d+)(?:st|nd|rd|th)\s*season|part\s*\d+|cour\s*\d+|(\d+)(?:st|nd|rd|th)\s*cour|\(\d{4}\)|\b(ii|iii|iv|v)\b)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly ILibraryManager _library;
    private readonly IUserManager _users;

    public LibraryMatchController(ILibraryManager library, IUserManager users)
    {
        _library = library;
        _users = users;
    }

    [HttpGet("LibraryMatch")]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> Match([FromQuery] int id, CancellationToken cancellationToken)
    {
        if (id <= 0)
        {
            return BadRequest();
        }

        string? claim = User.Claims.FirstOrDefault(c => c.Type == "Jellyfin-UserId")?.Value;
        var user = Guid.TryParse(claim, out Guid userId) ? _users.GetUserById(userId) : null;
        if (user == null)
        {
            return Unauthorized();
        }

        string json = await AniListClient
            .GetDetailsAsync(id, Plugin.Instance.Configuration.CacheMinutes, cancellationToken)
            .ConfigureAwait(false);

        Show? show = Show.Parse(json, id);
        if (show == null)
        {
            return Ok(new { found = false });
        }

        IReadOnlyList<BaseItem> series = _library.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.Series },
            Recursive = true
        }).ToList();

        // 1. AniList id on the series: this show's (then no season guess - the id names this exact
        //    show), or its prequel's (seasons grouped under the first one's id).
        BaseItem? hit = series.FirstOrDefault(s => HasAniList(s, show.Id));
        int? seasonNumber = null;
        if (hit == null)
        {
            seasonNumber = show.Titles.Select(t => Strip(t).Season).FirstOrDefault(n => n != null);
            hit = series.FirstOrDefault(s => show.PrequelIds.Any(p => HasAniList(s, p)));
        }

        // 2-4. Titles: exact, then without season suffixes, then the prequel's (also without).
        if (hit == null)
        {
            Dictionary<string, List<BaseItem>> byTitle = new();
            foreach (BaseItem s in series)
            {
                foreach (string key in new[] { s.Name, s.OriginalTitle }.Select(Normalize).Where(k => k.Length > 0).Distinct())
                {
                    if (!byTitle.TryGetValue(key, out List<BaseItem>? list))
                    {
                        byTitle[key] = list = new List<BaseItem>();
                    }

                    list.Add(s);
                }
            }

            hit = Find(byTitle, show.Titles, show.Year)
                  ?? Find(byTitle, show.Titles.Select(t => Strip(t).Title), show.Year)
                  ?? Find(byTitle, show.PrequelTitles.Select(t => Strip(t).Title), show.Year);
            if (hit != null && Find(byTitle, show.Titles, show.Year) != null)
            {
                seasonNumber = null;   // the exact title is its own series in this library
            }
        }

        if (hit == null)
        {
            return Ok(new { found = false });
        }

        // The season's page when the title names a season the library has; the series otherwise.
        BaseItem target = hit;
        if (seasonNumber is int n && n > 1)
        {
            BaseItem? season = _library.GetItemList(new InternalItemsQuery(user)
            {
                ParentId = hit.Id,
                IncludeItemTypes = new[] { BaseItemKind.Season }
            }).FirstOrDefault(s => s.IndexNumber == n);
            target = season ?? hit;
        }

        return Ok(new
        {
            found = true,
            id = target.Id.ToString("N", CultureInfo.InvariantCulture),
            seriesId = hit.Id.ToString("N", CultureInfo.InvariantCulture),
            name = hit.Name
        });
    }

    private static bool HasAniList(BaseItem item, int anilistId) =>
        item.ProviderIds != null &&
        item.ProviderIds.TryGetValue("AniList", out string? v) &&
        v == anilistId.ToString(CultureInfo.InvariantCulture);

    /// <summary>First title with a library match. Several series with that title (remakes): the one
    /// that started closest before the show, else the closest after.</summary>
    private static BaseItem? Find(Dictionary<string, List<BaseItem>> byTitle, IEnumerable<string> titles, int? year)
    {
        foreach (string t in titles)
        {
            if (!byTitle.TryGetValue(Normalize(t), out List<BaseItem>? items))
            {
                continue;
            }

            if (items.Count == 1 || year is not int y)
            {
                return items[0];
            }

            return items
                .OrderBy(i => i.ProductionYear is int py ? (py <= y ? y - py : 1000 + py - y) : 2000)
                .First();
        }

        return null;
    }

    /// <summary>Removes trailing season / part / cour / year markers; the season number, if one was named.</summary>
    private static (string Title, int? Season) Strip(string title)
    {
        string current = title;
        int? season = null;
        for (int i = 0; i < 3; i++)
        {
            Match m = SeasonSuffix.Match(current);
            if (!m.Success || m.Index == 0)
            {
                break;
            }

            string number = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (season == null && int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n))
            {
                season = n;
            }
            else if (season == null && m.Groups[4].Success)
            {
                season = m.Groups[4].Value.ToLowerInvariant() switch { "ii" => 2, "iii" => 3, "iv" => 4, _ => 5 };
            }

            current = current[..m.Index];
        }

        return (current, season);
    }

    /// <summary>
    /// Letters and digits only, lower case, accents removed, compatibility forms folded (½ -> 1/2,
    /// full-width -> ASCII): "Frieren: Beyond Journey’s End" == "frieren beyond journeys end",
    /// "Ranma ½" == "Ranma 1/2" == "Ranma1/2".
    /// </summary>
    private static string Normalize(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
        {
            return string.Empty;
        }

        StringBuilder sb = new(s.Length);
        foreach (char c in s.Normalize(NormalizationForm.FormKD))
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }

    private sealed class Show
    {
        public int Id { get; init; }

        public int? Year { get; init; }

        public List<string> Titles { get; } = new();

        public List<int> PrequelIds { get; } = new();

        public List<string> PrequelTitles { get; } = new();

        public static Show? Parse(string json, int id)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("data", out JsonElement data) ||
                    !data.TryGetProperty("Media", out JsonElement media) ||
                    media.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                int? year = media.TryGetProperty("seasonYear", out JsonElement sy) && sy.ValueKind == JsonValueKind.Number
                    ? sy.GetInt32()
                    : media.TryGetProperty("startDate", out JsonElement sd) && sd.ValueKind == JsonValueKind.Object &&
                      sd.TryGetProperty("year", out JsonElement y) && y.ValueKind == JsonValueKind.Number
                        ? y.GetInt32()
                        : null;
                Show show = new() { Id = id, Year = year };
                AddTitles(media, show.Titles);
                if (media.TryGetProperty("synonyms", out JsonElement syn) && syn.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement s in syn.EnumerateArray())
                    {
                        if (s.ValueKind == JsonValueKind.String && s.GetString() is { Length: > 0 } v)
                        {
                            show.Titles.Add(v);
                        }
                    }
                }

                if (media.TryGetProperty("relations", out JsonElement rel) &&
                    rel.TryGetProperty("edges", out JsonElement edges) && edges.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement edge in edges.EnumerateArray())
                    {
                        string? type = edge.TryGetProperty("relationType", out JsonElement t) ? t.GetString() : null;
                        if ((type != "PREQUEL" && type != "PARENT") ||
                            !edge.TryGetProperty("node", out JsonElement node) || node.ValueKind != JsonValueKind.Object ||
                            (node.TryGetProperty("type", out JsonElement nt) && nt.GetString() != "ANIME"))
                        {
                            continue;
                        }

                        if (node.TryGetProperty("id", out JsonElement nid) && nid.ValueKind == JsonValueKind.Number)
                        {
                            show.PrequelIds.Add(nid.GetInt32());
                        }

                        AddTitles(node, show.PrequelTitles);
                    }
                }

                return show;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static void AddTitles(JsonElement media, List<string> into)
        {
            if (!media.TryGetProperty("title", out JsonElement title) || title.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (string key in new[] { "english", "romaji", "native" })
            {
                if (title.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s)
                {
                    into.Add(s);
                }
            }
        }
    }
}
