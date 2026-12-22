# Domain Glossary

The single source of truth for Ruvarr's ubiquitous language. Use these terms exactly in code identifiers — class names, methods, variables, events. When a concept needs clarification, update this file first, then the code.

## Core Entities

- **RuvProgram** — A TV program or movie published by RÚV (Icelandic public broadcaster). Optionally matched to a `TvdbSeries` (TV) or a `TmdbMovie` (film), never both: matching one clears the other. Owns its `RuvEpisode` collection.
- **Movie candidate** — A single-episode `RuvProgram` whose RÚV categories include `kvikmyndir` or `heimildarefni` (`RuvProgram.IsMovieCandidate`, re-read on every program refresh). It is the only program kind that gets an automatic TMDB lookup, and only once its RÚV episode is synced and while it holds neither a `TmdbMovie` nor a `TvdbSeries`. The lookup never guesses: of the TMDB results whose title, original title or Icelandic translation equals the search text, exactly one may have a runtime within ±10 % (inclusive) of the RÚV episode's duration (the episode with the newest first run), and it must have a release date. Zero or several such results leave the candidate unmatched and reschedule the lookup.
- **Episode-synced program** — A `RuvProgram` whose RÚV episodes the episode sync keeps: a multi-episode program, a **movie candidate**, or a program matched to a `TmdbMovie`. Other single-episode programs get no `RuvEpisode` rows. An untitled RÚV episode of a single-episode program is stored with the program's name as its title; untitled episodes of multi-episode programs are skipped.
- **RuvEpisode** — A single episode of a `RuvProgram`, sourced from the RÚV API. Optionally linked to one or more TVDB episodes once matched.
- **TmdbMovie** — TMDB movie metadata (TMDB id, title and release `Year`) a matched `RuvProgram` refers to. Several programs (re-broadcasts under new RÚV program ids) can share one `TmdbMovie`, found by its TMDB id.
- **TvdbSeries** — TVDB series metadata (value object owned by a matched `RuvProgram`).
- **TvdbEpisode** — A link row recording that a `RuvEpisode` corresponds to a specific TVDB season/episode number. Its presence is what makes an episode "matched."

## Episode Matching

The process of linking each `RuvEpisode` to its TVDB season/episode so it can be downloaded and imported.

- **Matched episode** — A `RuvEpisode` that has at least one `TvdbEpisode` link row.
- **Unmatched episode** — A `RuvEpisode` with no `TvdbEpisode` link row. The lookup job repeatedly attempts to match these.
- **Partially-matched program** — A `RuvProgram` where some episodes are matched and some remain unmatched. Commonly arises when RÚV publishes later episodes after the earlier ones were already matched.
- **Multi-episode match** — A `RuvEpisode` linked to more than one `TvdbEpisode` (up to 10), because RÚV publishes as a single video what TVDB lists as separate episodes. Produced only by manual matching — every **matching strategy** links exactly one. Distinct from `RuvProgram.HasMultipleEpisodes`, which means the program is a series rather than a one-off.
- **Multi-episode file** — The download produced by a **multi-episode match**, named in Sonarr's `Repeat` multi-episode style (`S01E01E02`) with one `E` segment per linked TVDB episode.
- **Matching strategy** — A focused rule that attempts to match unmatched episodes. Strategies run in sequence; each only touches episodes still unmatched after the previous ran:
  - **Episode Number matching** — Matches by episode number within the season found by **matching season resolution**, when that TVDB season's episode count equals the program's **expected season length** (a 1:1 season alignment). Runs only when the declared seasons are exactly one season, or none. Handles **generic episode titles**.
  - **Part-One Sibling matching** — Matches a "part two" episode by locating its already-matched "part one" sibling and resolving the adjacent TVDB episode by name within the season of the part-one link.
  - **Translation matching** — Matches by comparing the RÚV title against the episode's Icelandic (`isl`) TVDB title translation, picking among the candidates by **season-constrained translation matching**.
- **Declared season(s)** — The **manual seasons** when set, otherwise the season a RÚV program gives itself: parsed from the last word of its name (a number or Roman numeral), falling back to the foreign name.
- **Manual seasons** — The TVDB season(s) a user assigns to a RÚV program matched to a TVDB series; each must be one of that series' regular seasons. They take precedence over the season parsed from the name, make the season constraint strict to the set, and are cleared when the program is matched to another series. Setting or clearing them requests a **manual refresh**.
- **Expected season length** — How many episodes RÚV says a season has: M from "Þáttur N af M" when every generic title gives the same M, otherwise the number of published episodes.
- **Year-numbered series** — A TVDB series with at least one regular season numbered 1900 or above.
- **Season-constrained translation matching** — Translation matching that picks among a RÚV episode's title candidates using the program's `SeasonConstraint`: strict (only the declared seasons count) for **manual seasons** or a year-named program in a year-numbered series, preferred otherwise (a candidate in the declared season wins, else the candidates are used only when they all sit in one season); ambiguous → no match.
- **Match origin** — How a RÚV episode's links were made: *Automatic* (a matching strategy) or *Manual* (a user action). Stored once per episode.
- **Match re-check** — The step a manual refresh adds to the TVDB episode lookup: judge each Automatic link against season-constrained translation matching, and unmatch it when the rule rejects it outright (with **manual seasons**, any link outside the set). Manual links are never judged.
- **Matching season resolution** — Choosing which TVDB season a program's episodes belong to: the program's **declared season** when it declares exactly one (none when it declares several), otherwise the unique TVDB season whose episode count equals the program's **expected season length**.
- **Default season** — The TVDB season the manual match dialog offers first: the program's lowest **declared season**, else the lowest season already matched by the program's other episodes, falling back to the program's earliest available TVDB season (each only when TVDB has it). Distinct from **matching season resolution**, which is the automated strategy's rule — the default season only shapes what the UI presents.
- **Match suggestion** — The TVDB episode the manual match dialog pre-selects for an unmatched RÚV episode, with a reason. *OutsideDeclaredSeason* means the title matches exactly one TVDB episode outside the program's declared season(s), which season-constrained matching rejected. *EpisodeNumber* means a "Þáttur N" title points to episode N of the **default season**. Accepting it creates a Manual match.
- **Generic episode title** — A RÚV title of the form "Þáttur N af M" ("Episode N of M"), carrying the episode number but no descriptive name. Number-based matching is the only viable strategy for these.

## Sonarr

- **Sonarr episode status** — What Sonarr currently holds for a TVDB episode linked to a RÚV episode (`SonarrEpisodeStatus`, stored on each `TvdbEpisode`). Refreshed on match, on TVDB episode lookup, and on RÚV episode sync, always from Sonarr reads. When the Sonarr read fails, stored statuses are kept rather than cleared.
  - **Downloaded** — Sonarr has a file for the episode (`hasFile`; Sonarr's UI label "Episode Downloaded").
  - **Missing** — The episode is on Sonarr's *Wanted → Missing* list (`api/v3/wanted/missing`), meaning monitored, aired, and with no file (Sonarr: "Episode missing from disk"). A transition into Missing raises `EpisodeMissingEvent`, which queues an automatic download.
  - **Not tracked** — Anything else, such as the series not being in Sonarr, or the episode being unmonitored or not yet aired.

  Not the same as a download queue item's `Downloaded` stage, which means Ruvarr fetched the file, not that Sonarr holds it.
- **Combined Sonarr episode status** — The Sonarr episode status of a `RuvEpisode`, combined from its TVDB links: Downloaded when every link is Downloaded, otherwise Missing when any link is Missing, otherwise Not tracked. None for an unmatched episode.
- **Sonarr webhook** — The Webhook entry named `Ruvarr` in Sonarr's Connect settings, which Ruvarr registers and keeps registered itself. Sonarr posts a **delivery** to Ruvarr when it imports, upgrades, renames, or deletes an episode file. A delivery is a **nudge**: it queues a RÚV episode sync for the programs of that series and is never read as status.
- **Radarr webhook** — The Webhook entry named `Ruvarr` in Radarr's Connect settings, which Ruvarr registers and keeps registered itself. Radarr posts a **delivery** when it imports, upgrades, renames or deletes a movie file, or deletes a movie. A delivery is a **nudge**: it refreshes the Radarr movie status of that `TmdbMovie` from Radarr's API and is never read as status.
- **Callback URL** — The address Sonarr posts deliveries to. Ruvarr discovers it by offering candidate addresses to Sonarr's notification test and keeping the first one Sonarr can reach.
- **Webhook reconcile** — The check that makes Sonarr's entry match what Ruvarr expects, creating or restoring it when missing or changed. Runs at startup, every 10 minutes, and when settings are saved.

## Radarr

- **Radarr movie status** — What Radarr currently holds for a `TmdbMovie` (`RadarrMovieStatus`, stored once per `TmdbMovie`, so every RÚV program matched to the movie shares it). Refreshed when a program is matched to the movie, when Ruvarr adds the movie to Radarr, on RÚV episode sync and on a Radarr webhook delivery, always from Radarr reads, and only while Radarr is configured. When the Radarr read fails, the stored status is kept rather than cleared.
  - **Downloaded** — Radarr has a file for the movie (`hasFile`).
  - **Missing** — The movie is on Radarr's monitored *Wanted → Missing* list (`api/v3/wanted/missing?monitored=true`) and Radarr reports it monitored and available. A transition into Missing raises `MovieMissingEvent`, which queues one download per movie: the RÚV episode with the newest first run among the episodes of all programs matched to the movie, and nothing while any of those episodes has an unfinished download. A Missing movie whose episodes have no download item at all is queued by the next RÚV episode sync (ADR 0019).
  - **Not tracked** — Anything else, such as the movie not being in Radarr, or being unmonitored or not yet available.

## Downloads

The lifecycle of a file from download start to import-ready.

- **Incomplete directory** — `<DownloadsRoot>/incomplete`. Flat, derived from `DownloadsRoot`, not user-configurable. Holds a download while it is being written and trimmed. Shared with other download clients, so Ruvarr only ever touches paths it recorded — it never enumerates the directory.
- **Completed directory** — the resolved `EpisodeDownloadDirectory`. A file arrives here only by a single rename, already downloaded and trimmed. Presence there means the file is final and ready for Sonarr to import.
- **Download file name** — the filename recorded on a `DownloadQueueItem` when its download starts. Both directories are derived from it plus *current* settings, so the item can locate its own file even if the episode is re-matched or the download directories are reconfigured afterwards.
- **Movie file name** — the Download file name of a movie item (one whose program holds a TMDB match): `{TMDB title}.{year}-RUV.mp4`, sanitized with spaces as dots (for example `Home.Alone.1990-RUV.mp4`). It is moved from the incomplete directory to the movie download directory (the resolved `MovieDownloadDirectory`) and imported into Radarr by movie id. Episode items keep the completed directory above and import into Sonarr.
- **Dismiss** — Remove a Failed or Exhausted download queue item without retrying it. The row is deleted, and so are Ruvarr's recorded files for it: the completed file and the incomplete file (with its `.tmp` sibling), each skipped when absent. Use it for a failure you've given up on; import a file by hand before dismissing it. Superseded downloads are dismissed automatically. Pending, Downloading and Complete items can't be dismissed.
- **Superseded download** — A Failed or Exhausted download queue item whose episode's combined Sonarr episode status is Downloaded, or, for a movie item, whose movie's Radarr movie status is Downloaded: Sonarr or Radarr got it some other way, so a retry would import a duplicate. The download retry job dismisses it, ahead of any due retry.
- **Sonarr folder check** — Ruvarr writes the empty file `ruvarr-folder-check.mkv` into the completed directory, asks Sonarr's manual-import scan for that folder, and deletes the file. The result is **Passing** when the scan lists the file, **Failing** when the scan succeeds without it (Sonarr can't see Ruvarr's download folder, usually because the two containers mount the share at different paths), and **Unknown** when Sonarr is not configured, the scan fails, the file can't be written, or no check has run yet. It runs at startup, after every settings save and every 10 minutes. Every Passing result re-queues each Failed or Exhausted item whose failure kind is *Sonarr can't see the download folder*, except superseded downloads. While the check is Passing, a file missing from Sonarr's scan is not given that kind, so such an item is never re-queued by the check. Only Failing shows a warning, on the Dashboard and Settings pages.
- **Radarr folder check** — The movie-directory counterpart of the Sonarr folder check. Ruvarr writes the empty file `ruvarr-folder-check.mkv` into the movie download directory, asks Radarr's manual-import scan for that folder, and deletes the file. The result is **Passing** when the scan lists the file, **Failing** when the scan succeeds without it (Radarr can't see Ruvarr's movie folder), and **Unknown** when Radarr is not configured, the scan fails, the file can't be written, or no check has run yet; while Radarr is not configured no result is kept. It runs at startup, after every settings save and every 10 minutes. Every Passing result re-queues each Failed or Exhausted item whose failure kind is *Radarr can't see the download folder*, except superseded downloads. While the check is Passing, a movie file missing from Radarr's scan is not given that kind. Only Failing shows a warning, under Movie Subdirectory on the Settings page.

## Lookup & Refresh

- **Lookup schedule** — The exponential backoff governing when an unmatched program or episode is next re-attempted (1h → 2h → 4h → 1d → 7d), tracked via `LookupCount` and `NextLookup`.
- **Manual refresh** — A user-initiated re-attempt from the UI. Priority-enqueues a fresh lookup that re-runs the matching strategies on all unmatched episodes immediately, ignoring the lookup schedule backoff. For a matched series it also requests a **match re-check**, run by that lookup before the strategies.
