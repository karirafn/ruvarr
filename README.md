# Ruvarr

Ruvarr automates downloading RÚV (Icelandic public broadcaster) content into Sonarr- and Radarr-managed libraries. It syncs the RÚV program catalogue, matches shows and movies to TVDB/TMDB metadata, identifies which episodes are missing from your Sonarr library, downloads episodes and movies via FFmpeg, and imports them into Sonarr, or into Radarr when Radarr is configured, automatically.

## How it works

### Program sync

Every hour Ruvarr fetches the full RÚV program catalogue and keeps a local copy up to date — adding new programs, updating metadata, and removing programs that are no longer available. Multi-episode programs are queued for episode sync, which runs every 5 seconds and pulls the current episode list from the RÚV API.

### TVDB series matching

Multi-episode programs are matched to a TVDB series so episode numbers can be resolved. Matching runs automatically every 5 seconds and tries several strategies in order:

1. **Icelandic translation** — exact match against a series' registered Icelandic name on TVDB
2. **English / original name** — case-insensitive match with accent normalization and punctuation stripping
3. **Numeral stripping** — retries after removing trailing Roman numerals or numbers from the program name
4. **Foreign name** — same strategies applied to the program's foreign/original-language name
5. **Episode translation disambiguation** — when multiple candidate series remain, fetches Icelandic episode translations from TVDB and picks the series whose episode titles match RÚV's

If no match is found, the program is retried with exponential backoff (1 h → 2 h → 4 h → 1 d → 7 d). Programs can also be matched manually via the UI, which searches TVDB by name and lets you pick the correct series or enter a TVDB ID directly.

### TVDB episode matching

Once a program is matched to a series, its episodes are matched to specific TVDB season/episode entries. Three strategies run in order:

1. **Icelandic translation** — fetches Icelandic episode translations from TVDB and matches by title (most reliable)
2. **Episode number** — extracts the episode number from the RÚV title (Icelandic: "þáttur N") and resolves the correct season from the series structure
3. **Part-one sibling** — detects two-part episodes (", fyrri/síðari hluti") and resolves part two by finding the already-matched part one

Unmatched episodes retry on the same exponential backoff schedule. Manual matching is available per-episode in the UI.

### TMDB movie matching

Only single-episode programs whose RÚV categories include `kvikmyndir` or `heimildarefni` are looked up on TMDB. A match requires exactly one TMDB result whose title, original title or Icelandic translation equals the search text and whose runtime is within ±10 % (inclusive) of the RÚV episode's duration, plus a release date. When that finds nothing and the program description states a production year (`frá 1994`, `frá árinu 1994` or `from 1994`), a fallback also searches the names without a leading `The`/`A`/`An` and accepts the single result whose title equals the name (ignoring accents and a leading article), whose release year equals the production year and whose runtime is within ±15 % (or 1 minute) of the episode's duration. Matched movies are downloaded and imported into Radarr when Radarr is configured. Without Radarr they are matched but not imported.

### Downloads and import

When a matched episode is identified as missing from Sonarr (by comparing matched TVDB episode IDs against Sonarr's wanted list), it is added to the download queue automatically. Matched movies are queued too. Downloads can also be triggered manually.

The download queue processor runs every 5 seconds:

1. Picks the next pending item and downloads the RÚV stream to disk via FFmpeg into `<DownloadsRoot>/incomplete/<file>`
2. Moves the finished file to `<DownloadsRoot>/<EpisodeDownloadDirectory>/<file>` (default `tv`) for an episode, or `<DownloadsRoot>/<MovieDownloadDirectory>/<file>` (default `movies`) for a movie. There is no series subfolder, and an existing file with the same name is overwritten.
3. Asks Sonarr to scan the downloads folder and sends a manual import request with the matched series ID, episode IDs, quality, and release group (`RUV`). For a movie, it does the same with Radarr and the matched movie.
4. Marks the item complete (or failed if any step errors)

File names are `<SeriesName> SxxEyy`, sanitised, with spaces replaced by dots, followed by the quality tags and `-RUV`, for example `Series.Name.S01E02.1080p.WEB-DL.H.264-RUV.mp4`. A multi-episode link gives `Series.Name.S01E01E02.1080p.WEB-DL.H.264-RUV.mp4`, and an unmatched episode uses its title in place of `SxxEyy`. A movie is `<TMDB name> <Year>` in the same form, for example `Movie.Name.2020.1080p.WEB-DL.H.264-RUV.mp4`. The resolution and video codec come from the highest-resolution variant in the RÚV master playlist, so Sonarr and Radarr record the file as WEB-DL at that resolution. A tag Ruvarr can't read is left out (`Series.Name.S01E02.WEB-DL-RUV.mp4` when neither is known). A retry whose earlier file is still in the completed directory keeps that file's name.

A failed download is retried automatically after 1 h, 2 h, 4 h, 1 d and then 7 d. Once the retry budget (5) is spent, the item becomes Exhausted. It leaves Exhausted automatically when the cause of the failure clears ([ADR 0015](docs/adr/0015-failed-downloads-exit-automatically-when-their-cause-clears.md)), or manually through Retry now on the `/downloads` page.

### The Downloads page

`/downloads` shows the queue from top to bottom in this order:

- **Failed**: Exhausted items, newest first, then Failed items, soonest retry first. Each row shows the reason, the tries so far and when it retries, with Retry now and Dismiss buttons.
- **The download panel**: the running download's artwork, program, season and episode, title and progress bar, with the percentage, size of the total, speed and time left. The bar moves without a percentage while the size is unknown, and reads "Finishing up" once the file has arrived. While nothing downloads, the panel names the next item; with nothing in line it explains how items arrive and links to the programs.
- **Up next**: the Pending items, numbered in the order the processor picks them (soonest expiry date first, then oldest queued). Each row shows the artwork, the length as a block on one scale shared by the whole list, and the expiry date when RÚV gives one.
- **Waiting for Sonarr** and **Waiting for Radarr**: episodes or movies whose service is not set up. They are not numbered, are never picked, and link to Settings.

## Prerequisites

- .NET 11 SDK
- Docker Desktop (for containerized running)
- FFmpeg (for local/non-Docker running — must be on PATH)

## Running

Ruvarr has no login, so run it only on a trusted local network ([why](docs/adr/0016-web-ui-has-no-authentication-lan-only.md)).

### Local

```bash
dotnet run --project src/Ruvarr
```

The app will be available at `http://localhost:5156`.

### Docker Compose

The container runs as the `app` user (UID 1654) from `mcr.microsoft.com/dotnet/aspnet:11.0`, so the bind-mounted `./data` and `./downloads` folders must be writable by that UID. A `./data` left root-owned by earlier runs needs this `chown` once:

```bash
mkdir -p data downloads && sudo chown 1654 data downloads
```

```bash
docker compose up
```

The app will be available at `http://localhost:8080`.

### Running on Unraid

1. Copy `unraid/ruvarr.xml` to `/boot/config/plugins/dockerMan/templates-user/my-ruvarr.xml`.
2. Docker tab → Add Container → Template `ruvarr` → Apply.
3. The template restarts Ruvarr after a crash and after the Docker daemon restarts, but not after you stop it by hand. A container that is unhealthy but still running is not restarted.
4. A container installed from an earlier template has no restart policy. To add it: Docker tab → the container → Edit → Advanced View → Extra Parameters → add `--restart unless-stopped` → Apply.
5. For updates, either use the Docker tab's "check for updates" or install the "Auto Update Applications" plugin from Apps.
6. To pin a specific build, change the Repository tag from `main` to a version, such as `ghcr.io/karirafn/ruvarr:2026.12.24`. Every published image gets a version tag, and a version tag names exactly one image: it is never moved or rebuilt. The app shows its version at the bottom of the menu, linked to the commit it was built from.

`ghcr.io/karirafn/ruvarr:main` is published nightly at 20:17 UTC, and only when files that go into the image changed. An image is published only after it has started and answered `/health`. These are the scheduled start times, and GitHub can start a run hours later. It is also rebuilt without the build cache every Saturday at 21:17 UTC, so security updates to the .NET base image and FFmpeg arrive without a code change. Running the "nightly-image" workflow from the Actions tab (`workflow_dispatch`) publishes subject to the same change check, unless the `refresh_base` input is on, which forces a rebuild without the cache. Each published image is versioned by its UTC build date (`2026.12.24`). When an image for that date already exists, the next one that day gets a counter: `2026.12.24.2`, then `2026.12.24.3`, and so on. The version is also the image's `org.opencontainers.image.version` label, and the commit is its `org.opencontainers.image.revision` label.

## Configuration

All settings are configured through the Settings UI after the app starts. Settings are persisted to `data/settings.json`.

Required settings:
- **TVDB API key** — for series/episode metadata matching
- **TMDB API key** — for movie metadata matching
- **Sonarr URL and API key** — for missing episode detection and import triggering

Optional settings:
- **Radarr URL and API key** — for importing downloaded movies. Without them, movies are matched but not imported into Radarr.

Deployment configuration:
- **`Ruvarr:DownloadsRoot`** (environment variable `Ruvarr__DownloadsRoot`) — where downloaded files are written (default: `/downloads`). Mount the downloads share at this path, and use the same container path in Sonarr and Radarr, so they can import the files Ruvarr writes.
- **`Ruvarr:PauseDownloadQueue`** (environment variable `Ruvarr__PauseDownloadQueue`) — when `true`, the download queue processor picks nothing (default: `false`). Meant for visual review of a seeded database, not for production.
- **`GET /health`** (unauthenticated) — returns `Healthy` with 200 when the database opens and the downloads root exists, otherwise `Unhealthy` with 503. The image's Docker `HEALTHCHECK` calls it.

## Database

SQLite, stored in `data/ruvarr.db`. Migrations run automatically on startup.

Before applying migrations to an existing database, Ruvarr writes a backup to `data/backups/`, named `ruvarr-<last applied migration>-<UTC time as yyyyMMddHHmmss>.db`. The newest three backups are kept and older ones are deleted. No backup is written for a new database, or when no migration is pending. If the backup can't be written, no migration is applied and startup fails. When a migration fails, later starts that retry it keep the backup from before the first attempt and write no new backup, so retries neither back up a possibly damaged database nor delete the good backup; the first start that succeeds ends the attempt. A restored backup, or any other replacement for `data/ruvarr.db`, starts a new attempt with its own backup.

To restore a backup after a failed migration:

1. Stop the container.
2. Replace `data/ruvarr.db` with the backup file, renamed to `ruvarr.db`.
3. Delete `data/ruvarr.db-wal` and `data/ruvarr.db-shm` if they exist.
4. Start an image whose version was published before the failed migration, by its version tag (`ghcr.io/karirafn/ruvarr:<version>`). Starting the same image again would apply the migration again. Images published before versioning by date have only commit SHA tags (`ghcr.io/karirafn/ruvarr:<commit sha>`); start one of those to go back further.

## Tests

```bash
dotnet test Ruvarr.slnx
```
