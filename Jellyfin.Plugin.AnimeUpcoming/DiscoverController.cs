using System.Net.Mime;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.AnimeUpcoming;

/// <summary>
/// Serves the Custom Tabs page and proxies AniList.
///
/// Both endpoints are anonymous: an iframe inside a Custom Tab loads without Jellyfin's
/// auth token, so an authorised endpoint would just render an error. Nothing here touches
/// the library or the user - it only relays public AniList data.
/// </summary>
[ApiController]
[Route("AnimeUpcoming")]
[AllowAnonymous]
public class DiscoverController : ControllerBase
{
    [HttpGet("Discover")]
    [Produces(MediaTypeNames.Text.Html)]
    public ActionResult GetPage()
    {
        Assembly assembly = typeof(DiscoverController).Assembly;
        string resource = $"{typeof(Plugin).Namespace}.Configuration.discoverPage.html";

        using Stream? stream = assembly.GetManifestResourceStream(resource);
        if (stream == null)
        {
            return NotFound();
        }

        using StreamReader reader = new(stream);
        return Content(reader.ReadToEnd(), MediaTypeNames.Text.Html);
    }

    /// <summary>
    /// The home screen script (badges + click-to-open panel for the home rows). Loaded through
    /// JavaScript Injector; see the README for the one-line loader.
    /// </summary>
    [HttpGet("HomeScript")]
    [Produces("application/javascript")]
    public ActionResult GetHomeScript()
    {
        Assembly assembly = typeof(DiscoverController).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream($"{typeof(Plugin).Namespace}.Configuration.homeScript.js");
        if (stream == null)
        {
            return NotFound();
        }

        using StreamReader reader = new(stream);
        Response.Headers.CacheControl = "no-cache";
        return Content(reader.ReadToEnd(), "application/javascript");
    }

    /// <summary>The five rows of the landing view, in one AniList request.</summary>
    [HttpGet("DiscoverHome")]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> GetHome(CancellationToken cancellationToken)
    {
        string json = await AniListClient
            .GetHomeAsync(Plugin.Instance.Configuration.CacheMinutes, cancellationToken)
            .ConfigureAwait(false);

        return Content(json, MediaTypeNames.Application.Json);
    }

    /// <summary>One row expanded ("View All"), paged.</summary>
    [HttpGet("DiscoverList")]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> GetList(
        [FromQuery] string? list,
        [FromQuery] int page,
        CancellationToken cancellationToken)
    {
        string json = await AniListClient
            .GetListAsync(list ?? "trending", page <= 0 ? 1 : page, Plugin.Instance.Configuration.CacheMinutes, cancellationToken)
            .ConfigureAwait(false);

        return Content(json, MediaTypeNames.Application.Json);
    }

    /// <summary>One anime in full, for the detail panel.</summary>
    [HttpGet("DiscoverDetails")]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> GetDetails([FromQuery] int id, CancellationToken cancellationToken)
    {
        if (id <= 0)
        {
            return BadRequest();
        }

        string json = await AniListClient
            .GetDetailsAsync(id, Plugin.Instance.Configuration.CacheMinutes, cancellationToken)
            .ConfigureAwait(false);

        return Content(json, MediaTypeNames.Application.Json);
    }

    /// <summary>The filter bar.</summary>
    [HttpGet("DiscoverSearch")]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult> GetSearch(
        [FromQuery] string? q,
        [FromQuery] string? genre,
        [FromQuery] int? year,
        [FromQuery] string? season,
        [FromQuery] string? format,
        [FromQuery] string? status,
        [FromQuery] int page,
        CancellationToken cancellationToken)
    {
        string json = await AniListClient
            .SearchAsync(q, genre, year, season, format, status, page <= 0 ? 1 : page,
                Plugin.Instance.Configuration.CacheMinutes, cancellationToken)
            .ConfigureAwait(false);

        return Content(json, MediaTypeNames.Application.Json);
    }
}
