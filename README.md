# Anime Upcoming (Jellyfin plugin)

Adds a "Recently Aired Anime" section to Home Screen Sections, fed by AniList's airing
schedule (original Japanese broadcast times), using the same filters as Anime Calendar.

The row uses HSS's own upcoming-show cards (title, "Episode 10 of 12", "3 Hours Ago - date"),
the same look as Anime Calendar's "Upcoming Anime" row. The plugin's home script relabels the
badge AIRED and makes the cards of both rows clickable: a show that's already in the
user's library opens its Jellyfin page (the right season when the title names one, e.g.
"Blue Box Season 2"); anything else opens the Discover detail panel (trailer, cast, request).
Library matching uses an AniList id on the series if a metadata plugin set one, otherwise
the show's titles, with season suffixes removed and the prequel's titles as a fallback.

## Install from repository (recommended)
1. Dashboard -> Plugins -> Repositories (Catalog -> gear icon on 10.11+) -> add:
   - Name: `Anime Upcoming`
   - URL: `https://raw.githubusercontent.com/Loneliyzzz/Jellyfin-AnimeUpcoming/main/manifest.json`
2. Catalog -> Anime Upcoming -> Install, then restart Jellyfin.

Requires Jellyfin 12.x and the Home Screen Sections plugin.

## Releasing a new version
GitHub -> Actions -> Release -> Run workflow, enter a version like `1.0.1.0`.
The workflow builds the DLL, publishes a GitHub release with the zip, and adds the
version (with its MD5 checksum) to `manifest.json`.

## Build manually
    dotnet publish Jellyfin.Plugin.AnimeUpcoming -c Release -o out
Copy `out/Jellyfin.Plugin.AnimeUpcoming.dll` into a new folder under your Jellyfin
`plugins/` directory (e.g. `plugins/AnimeUpcoming_1.0.0.0/`), make sure that folder is
owned by the jellyfin user, then restart Jellyfin.

## Setup
1. Optional: Dashboard -> Plugins -> Anime Upcoming to change days, card count or filters.
2. Restart Jellyfin (the section registers with HSS at startup).
3. Home menu -> Modular Home -> enable sections -> tick "Recently Aired Anime" -> save -> hard refresh.
4. Dashboard -> JavaScript Injector -> add a script (enabled, runs for all users):

       (function(){var b=location.pathname.split('/web/')[0];var s=document.createElement('script');
       s.src=b+'/AnimeUpcoming/HomeScript';document.head.appendChild(s);})();

   Remove the old `anime-upcoming-cards.js` script if you had it.
