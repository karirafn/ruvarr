---
reaches: non-functional
---

# Failed Downloads Exit Automatically When Their Cause Clears

## Context

[ADR 0004](0004-bounded-download-retry-with-exhausted-terminal-state.md) originally made `Exhausted` terminal, with a manual `RetryNow()` as its only exit.
In production, three downloads exhausted their budget on a cause no retry could fix.
Ruvarr and Sonarr mounted the same share at different container paths, so every Sonarr manual-import scan of Ruvarr's folder came back without the file.
One of the three had meanwhile been imported into Sonarr by another route, so retrying it would only have imported a duplicate.
Both causes clear outside the retry loop, and neither the backoff schedule nor the budget observes them.

ADR 0004 now defers to this ADR for how `Failed` and `Exhausted` items exit when their cause clears.

## Decision

A `Failed` or `Exhausted` item leaves that state automatically when the condition that caused it clears, in addition to the backoff schedule and the manual `RetryNow()`.

- **Superseded** — when the episode's combined Sonarr status is `Downloaded`, or, for a movie item, the movie's Radarr movie status is `Downloaded`, the item is dismissed.
  `DownloadRetryJob` checks this on every pass, before it re-queues anything, so a superseded item is never retried into a duplicate import.
  The check is level-triggered rather than raised on the status transition, so it also clears items that were already superseded and transitions Ruvarr did not observe.
- **Sonarr cannot see the download folder** — import failures carry a typed failure kind instead of only a free-text reason.
  The Sonarr folder check writes a fixed-name empty `.mkv` into the completed directory, looks for it in Sonarr's manual-import scan, then deletes it.
  Every passing check re-queues each `Failed` or `Exhausted` item whose kind is the folder-visibility failure, with `RetryNow()` semantics: `RetryCount` is preserved and the completed file is reused.
  The re-queue is level-triggered rather than keyed on a failing-to-passing transition, because the redeploy that fixes a mount also restarts the app and would lose an in-memory transition.
  An import that fails while the latest check is passing is recorded as an unclassified failure, since Sonarr can see the folder; this keeps a persistent non-path failure from being re-queued on every check.
  The check runs at startup, on settings save, and on the 10-minute Sonarr reconcile interval.
- **Radarr cannot see the movie folder** — the same rule for movie items.
  The Radarr folder check writes the same fixed-name `.mkv` into the movie download directory and looks for it in Radarr's manual-import scan.
  Every passing check re-queues each `Failed` or `Exhausted` item whose kind is the Radarr folder-visibility failure, with the same `RetryNow()` semantics and the same level trigger.
  A movie import that fails while the latest Radarr check is passing is recorded as an unclassified failure.
  The check runs at startup, on settings save, and on the 10-minute Radarr reconcile interval.
- **RÚV dropped the episode** — when RÚV no longer lists an episode, a `Failed` or `Exhausted` item without a file in the completed directory has nothing left to download or import, so the episode sync dismisses it and removes the episode.
  An episode is kept while a download of it is running, while an accepted import is unconfirmed (ADR 0018), or while an unfinished item's file is in the completed directory: a file there is whole (ADR 0002) and can be the only copy left.
  A missing completed directory counts as unknown, and the episode is kept.
  Every later sync judges the episode again, so it is removed once its item is settled.

The superseded check takes precedence over both re-queues.

## Considered Options

**Re-queue on the failing-to-passing transition only**: held in memory, the transition is lost on the restart that a mount fix requires; persisting it adds state for no gain over the level-triggered rule.

**Warning only, keep exits manual**: the folder check surfaces the mismatch, but stranded items wait for their backoff rung or a manual retry after the cause is fixed.
This was rejected because the condition that clears the state is observable, so a manual-only exit leaves avoidable work for the operator.

**Edge-triggered dismiss on a `Downloaded` transition event**: mirrors `EpisodeMissingEvent`, but misses items that were already superseded and any transition that happened while Ruvarr was not syncing.

## Consequences

- A dismiss, whether automatic or manual, deletes Ruvarr's own completed and incomplete files at the paths recorded on the item.
  Otherwise auto-dismissed items would leave files that nothing else cleans up.
- Rows that failed before the typed failure kind existed keep their free-text reason and are not re-queued by the folder check.
  They recover through the manual retry.

## Revisions
- 2026-12-21 — Superseded also covers movie items by Radarr movie status; the Radarr folder check re-queues its failure kind (#519)
- 2026-12-29 — An episode RÚV dropped is kept until its finished download is imported; its other failed items are dismissed (#724)
