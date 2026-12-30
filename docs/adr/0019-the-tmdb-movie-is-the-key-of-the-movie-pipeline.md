---
reaches: hidden-invariant
---

# 0019. The TMDB movie is the key of the movie pipeline

## Context

RÚV re-broadcasts a film under a new program id, so several RÚV programs can match one TMDB movie
(187 matched programs shared 181 movies at the time of writing). RÚV also re-tags programs: whether a
program is a movie candidate (single episode, category `kvikmyndir` or `heimildarefni`) can change on any
refresh. Radarr tracks one movie per TMDB id.

## Decision

The movie pipeline keys on the program's `TmdbMovie` match, not on RÚV program identity or
candidacy.

- The Radarr movie status (Downloaded / Missing / Not tracked) is stored on `TmdbMovie`, once per
  movie.
- A transition into Missing raises one `MovieMissingEvent` for the movie. Its handler queues the RÚV
  episode with the newest first-run date among the movie's programs, leaving out versions with burned-in
  English subtitles while a plain version is available, and queues nothing while any of those episodes
  has an unfinished download. At most one unfinished download exists per movie.
- Candidacy decides only which programs get an automatic TMDB lookup. A program that holds a TMDB
  match stays in the movie pipeline and on the Movies page when RÚV re-tags it.

## Consequences

- Radarr never receives two imports of one movie from parallel RÚV broadcasts.
- A change that keys movie downloads per program or per episode, such as raising the event from
  `RuvEpisode`, breaks the one-download invariant. The unique unfinished index on `episode_id` does
  not enforce it across programs.
- A manual match survives upstream re-tagging.

## Revisions
- 2026-12-30 — A movie's plain version is preferred over its English-subtitled one (#750)
