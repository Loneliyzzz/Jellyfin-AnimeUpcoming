# Anime Upcoming (Jellyfin plugin)

Adds a "Recently Aired Anime" section to Home Screen Sections, fed by AnimeSchedule.net.
Sub episodes come first; dub episodes are appended if enabled in the plugin settings.

Pair it with `anime-upcoming-cards.js` (JavaScript Injector) for the poster cards and
the SUB / DUB / RAW badge. Without that script HSS renders the row with Jellyfin's
standard card builder, which expects real library items.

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
1. Dashboard -> Plugins -> Anime Upcoming: paste your AnimeSchedule token, save.
2. Restart Jellyfin (the section registers with HSS at startup).
3. Home menu -> Modular Home -> enable sections -> tick "Recently Aired Anime" -> save -> hard refresh.

## If the settings page doesn't open
Edit `config/plugins/configurations/Jellyfin.Plugin.AnimeUpcoming.xml` (created on first run)
and set <ApiToken>, then restart.
