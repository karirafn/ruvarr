# Running the app for visual review

`dotnet run --project src/Ruvarr` runs with `src/Ruvarr` as its working directory, so the app reads `src/Ruvarr/data/ruvarr.db` and `src/Ruvarr/data/settings.json`. Both are gitignored. The seed needs only the .NET SDK, not a `sqlite3` CLI or Python.

From the repository root, seed a database and a settings file:

```bash
dotnet run --project tests/Ruvarr.DevSeed -- --data-dir src/Ruvarr/data
```

It migrates the database through `AddRuvarr`, then inserts programs (some with Icelandic titles) and episodes, some matched to TVDB. It also inserts one Downloaded, one Failed, one Exhausted and one Interrupted download. It writes placeholder TVDB, TMDB and Sonarr settings, which satisfy `RuvarrSettings.IsReady`, so no `.setup-banner` appears. It refuses to replace an existing database unless `--force` is passed. It also seeds a long Pending queue for the Downloads page's "Up next" list. `DownloadQueueProcessor` would try FFmpeg on those items, so start the app with `Ruvarr__PauseDownloadQueue=true`, which makes the processor skip every pick.

Start the app on port 5156, so background jobs reach no real service. RÚV traffic goes to a closed port. TVDB calls are answered in-process by a Development-only fake (`Tvdb__UseFake=true`) with canned series and episodes:

```bash
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://127.0.0.1:5156 \
Ruvarr__DownloadsRoot=$PWD/src/Ruvarr/data/downloads Ruvarr__PauseDownloadQueue=true \
Ruv__BaseAddress=http://127.0.0.1:1 Tvdb__UseFake=true \
dotnet run --project src/Ruvarr --no-launch-profile > /tmp/ruvarr.log 2>&1 &
echo $! > /tmp/ruvarr.pid
```

Stop it with `kill "$(cat /tmp/ruvarr.pid)"`. Background jobs log connection errors; ignore them.

Screenshot these pages at 1280 and 390 px wide: `/` (Dashboard), `/programs`, `/program/1001`, `/downloads`, `/movies` and `/settings`. Also capture the episode match dialog: open `/program/1008` and click 'Match to TVDB' on an episode row. Set the theme before navigating by adding the cookie `ruvarr-theme` with value `light`, then `dark`, for `127.0.0.1`. The server renders `data-theme` from it. Tables render after the Blazor circuit connects, so wait about 2 seconds before measuring or capturing.
