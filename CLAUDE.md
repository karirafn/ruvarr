# CLAUDE.md

## Decision records

Architecture decision records live under `docs/adr/`, one file per decision, named `NNNN-kebab-slug.md`.
`scripts/check-adr.sh` enforces the file names, unique prefixes and the `reaches:` front matter in the `build` job.

When implementing an issue, add a file under `docs/adr/` only when the issue carries a `## Decision record` section; commit it with the code, changing it only where the implementation forced a change, and say so in the PR description. Put every other decision's reasoning in a code comment, the PR, or the commit message.

### The ADR gate

An ADR qualifies only when **both** hold:

1. **The decision reaches beyond one class or feature slice.** It shapes one of:
   - the system's structure
   - a contract between modules
   - a contract with an external system
   - a non-functional property (security, performance, availability, data retention)
   - a dependency choice
   - an invariant that a change elsewhere could break without knowing why
2. **Reversing it needs meaningful rework.**

Front matter records which one it reaches, and holds only this key:

```yaml
---
reaches: structure | module-contract | external-contract | non-functional | dependency | hidden-invariant
---
```

Exactly one value. `status:`, `supersedes:` and `superseded-by:` are no longer used.
The allowed values are also the `ALLOWED_REACHES` constant in `scripts/check-adr.sh`; change both together.

These never get an ADR. Each one's reasoning goes elsewhere instead:

| Decision | Where its reasoning goes |
|---|---|
| A choice inside one class, endpoint, DTO or UI widget | A short why-comment at that code, only when the why is not obvious from the code |
| A migration step, or "X stays until Y" | The issue or PR |
| Applying an existing ADR or convention | A citation of that ADR or convention |
| The fix itself | The commit message. A lasting rule a fix establishes is judged by the gate. |
| Design not built yet | An issue |

One ADR records one decision.

**Amend in place.** A changed decision rewrites Context or Decision to state current truth and adds one line to a trailing `## Revisions` list:

```markdown
## Revisions
- 2026-11-20 — <what changed> (<ADR NNNN or #issue>)
```

A wholly replaced ADR is deleted, and every citation of it is re-pointed to the successor. ADR numbers are never reused or renumbered, and gaps stay.

## Running the app for visual review

`dotnet run --project src/Ruvarr` runs with `src/Ruvarr` as its working directory, so the app reads `src/Ruvarr/data/ruvarr.db` and `src/Ruvarr/data/settings.json`. Both are gitignored. The seed needs only the .NET SDK, not a `sqlite3` CLI or Python.

From the repository root, seed a database and a settings file:

```bash
dotnet run --project tests/Ruvarr.DevSeed -- --data-dir src/Ruvarr/data
```

It migrates the database through `AddRuvarr`, then inserts 5 programs (one with an Icelandic title) with 14 episodes, some matched to TVDB. It also inserts one Downloaded, one Failed, one Exhausted and one Interrupted download. It writes placeholder TVDB, TMDB and Sonarr settings, which satisfy `RuvarrSettings.IsReady`, so no `.setup-banner` appears. It refuses to replace an existing database unless `--force` is passed. It also seeds a long Pending queue for the Downloads page's "Up next" list. `DownloadQueueProcessor` would try FFmpeg on those items, so start the app with `Ruvarr__PauseDownloadQueue=true`, which makes the processor skip every pick.

Start the app on port 5156, with the RÚV and TVDB base addresses pointed at a closed port so background jobs reach no real service:

```bash
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://127.0.0.1:5156 \
Ruvarr__DownloadsRoot=$PWD/src/Ruvarr/data/downloads Ruvarr__PauseDownloadQueue=true \
Ruv__BaseAddress=http://127.0.0.1:1 Tvdb__BaseAddress=http://127.0.0.1:1 \
dotnet run --project src/Ruvarr --no-launch-profile > /tmp/ruvarr.log 2>&1 &
echo $! > /tmp/ruvarr.pid
```

Stop it with `kill "$(cat /tmp/ruvarr.pid)"`. Background jobs log connection errors; ignore them.

Screenshot these pages at 1280 and 390 px wide: `/` (Dashboard), `/programs`, `/program/1001`, `/downloads`, `/movies` and `/settings`. Set the theme before navigating by adding the cookie `ruvarr-theme` with value `light`, then `dark`, for `127.0.0.1`. The server renders `data-theme` from it. Tables render after the Blazor circuit connects, so wait about 2 seconds before measuring or capturing.
