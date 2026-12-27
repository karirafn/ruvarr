---
reaches: external-contract
---

# 0018. Imports name their target through the ManualImport command

## Context

Ruvarr downloads RÚV broadcasts whose titles are Icelandic and often differ from the catalogue
title, so a file name alone does not identify the series episode or movie it holds. Sonarr and
Radarr can import a file in two ways: by scanning a folder and parsing names
(`DownloadedEpisodesScan` / `DownloadedMoviesScan`), or by the `ManualImport` command with explicit
ids. Ruvarr already knows the exact TVDB episodes or TMDB movie when it downloads.

## Decision

Ruvarr imports every finished download with the `ManualImport` command, naming the target
explicitly: `seriesId` and `episodeIds` for Sonarr, `movieId` for Radarr, with
`importMode: "Move"` and release group `RUV`. Before it posts the command, it lists the completed
directory through `GET /api/v3/manualimport?folder=` and finds the file by its recorded download
file name. A file missing from that scan, an unknown series, or a failed command marks the download
item failed; a movie Radarr does not hold skips the import and leaves the item Complete. Failed
items follow the bounded retry (ADR 0004) and the automatic exits (ADR 0015).

Ruvarr never relies on the *arr's own name parsing to identify what a file is.

An accepted command is not yet an import: Sonarr and Radarr run it later, and can report it as successful without importing the file. Because the import mode is `Move`, Ruvarr takes the file leaving the completed directory as the confirmation. An item whose file is still there 30 minutes after the command was accepted is marked failed and follows the bounded retry (ADR 0004), unless Sonarr or Radarr already reports it downloaded or a newer item has replaced it.

An import names the right episode only at the time it runs. Sonarr matches episodes by season and number when it refreshes a series, so when TVDB renumbers an episode, its file stays at the old number under a different episode. Ruvarr therefore records the TVDB id, season and number of every episode it imports, compares them with Sonarr's current numbering, and downloads misplaced episodes again. It replaces a misplaced file only after that file's own episode has been imported at its new number and confirmed, because the replaced file can be the only copy left. Only when episodes have swapped numbers is one file replaced first. Asking Sonarr to reassign the existing file was rejected: it needs a separate rename, and the file keeps its old number in its name when renaming is off.

The library check replaces a library file, from any release group, only after the user confirms it. It downloads the episode again and imports it with the same command. Sonarr moves the replaced file to its recycle bin, or deletes it for good when none is set; Ruvarr does not require one. Ruvarr never writes to the media library itself.

## Consequences

- An Icelandic or ambiguous title can't be imported as the wrong item.
- Ruvarr must resolve the *arr's internal ids (series and episode ids, movie id) on each import.
- The completed directory must be visible to the *arr at the same path, which the folder checks
  verify.

## Revisions
- 2026-12-24 — An accepted import is confirmed by its file leaving the completed directory (#558)
- 2026-12-24 — Misplaced files after a TVDB renumbering are downloaded again in order (#628)
- 2026-12-26 — The library check replaces files the user confirms (#666)
- 2026-12-27 — The library check no longer needs Sonarr's recycle bin (#680)
