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

## Consequences

- An Icelandic or ambiguous title can't be imported as the wrong item.
- Ruvarr must resolve the *arr's internal ids (series and episode ids, movie id) on each import.
- The completed directory must be visible to the *arr at the same path, which the folder checks
  verify.

## Revisions
- 2026-12-24 — An accepted import is confirmed by its file leaving the completed directory (#558)
