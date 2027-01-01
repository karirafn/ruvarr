using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Ruvarr;
using Ruvarr.Contracts;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

string dataDir = "data";
bool force = false;
Queue<string> pending = new(args);
while (pending.TryDequeue(out string? arg))
{
    if (arg == "--data-dir" && pending.TryDequeue(out string? value))
    {
        dataDir = value;
    }
    else if (arg == "--force")
    {
        force = true;
    }
    else
    {
        await Console.Error.WriteLineAsync("Usage: Ruvarr.DevSeed [--data-dir <dir>] [--force]");
        return 2;
    }
}

Directory.CreateDirectory(dataDir);
string dbPath = Path.Combine(dataDir, "ruvarr.db");
string settingsPath = Path.Combine(dataDir, "settings.json");

if (File.Exists(dbPath))
{
    if (!force)
    {
        await Console.Error.WriteLineAsync($"{dbPath} already exists; pass --force to replace it.");
        return 1;
    }

    File.Delete(dbPath);
}

// Placeholder values that satisfy RuvarrSettings.IsReady so the setup banner stays hidden.
RuvarrSettings settings = new(
    SonarrBaseAddress: "http://127.0.0.1:1",
    SonarrApiKey: "seed-sonarr-key",
    TvdbApiKey: "seed-tvdb-key",
    TmdbApiKey: "seed-tmdb-key",
    RadarrBaseAddress: "http://127.0.0.1:1",
    RadarrApiKey: "seed-radarr-key");
await File.WriteAllTextAsync(
    settingsPath,
    JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));

ServiceCollection services = new();
services.AddLogging();
services.AddRuvarr($"Data Source={dbPath}", settingsPath);

await using ServiceProvider provider = services.BuildServiceProvider();
await using AsyncServiceScope scope = provider.CreateAsyncScope();
RuvarrDbContext db = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
await db.Database.MigrateAsync();

DateTime now = DateTime.UtcNow;
(int Id, string Name, string? Foreign, int Episodes)[] programs =
[
    (1001, "Kiljan", null, 3),
    (1002, "Ráðherrann", "The Minister", 4),
    (1003, "Hvað höfum við gert?", "What Have We Done?", 2),
    (1004, "Íslenskur matur: þættir úr sveitinni", null, 3),
    (1005, "Fjallaskálar á Íslandi", "Mountain Huts of Iceland", 2),
    (1010, "Refurinn Pablo", "Pablo the Little Red Fox", 14),
];

List<RuvEpisode> episodes = [];
foreach ((int id, string name, string? foreign, int count) in programs)
{
    RuvProgram program = new RuvProgramBuilder()
        .WithRuvId(id)
        .WithChannel("RÚV")
        .WithName(name)
        .WithForeignName(foreign)
        .WithMultipleEpisodes()
        .WithSlug($"seed-{id}")
        .WithDescription($"Sample program {name} for visual review.")
        .Build();
    if (id == 1010)
    {
        // More than ten episodes, so the episode table shows its search and filters.
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(8010).Build());
    }

    db.Add(program);

    for (int n = 1; n <= count; n++)
    {
        // Each link of the TVDB-matched program needs its own episode of the series.
        int tvdbId = id == 1010 ? (id * 100) + n : id;
        RuvEpisodeBuilder builder = new RuvEpisodeBuilder()
            .WithProgram(program)
            .WithRuvId($"{id}{n:00}")
            .WithTitle(id == 1010 ? PabloTitle(n) : $"{name} – þáttur {n}")
            .WithDescription(id == 1010 && n % 3 == 1 ? PabloDescription(n) : $"Episode {n} of {name}.")
            .WithFirstRun(now.AddDays(-7 * (count - n)));
        episodes.Add(n % 2 == 1 ? builder.BuildMatched(tvdbId: tvdbId, season: 1, episodeNumber: n) : builder.Build());
    }
}

(int Id, string Name, int Year, int TmdbId, RadarrMovieStatus Status, bool Film)[] movies =
[
    (1006, "Bíódagar", 1994, 9001, RadarrMovieStatus.Downloaded, true),
    (1007, "Djúpið", 2012, 9002, RadarrMovieStatus.Missing, false),
];

List<RuvEpisode> movieEpisodes = [];
foreach ((int id, string name, int year, int tmdbId, RadarrMovieStatus status, bool film) in movies)
{
    RuvProgram program = new RuvProgramBuilder()
        .WithRuvId(id)
        .WithChannel("RÚV")
        .WithName(name)
        .WithMultipleEpisodes(false)
        .WithMovieCandidate()
        .WithFilm(film)
        .WithSlug($"seed-{id}")
        .WithDescription($"Sample movie {name} for visual review.")
        .Build();
    TmdbMovie movie = new TmdbMovieBuilder().WithId(tmdbId).WithName(name).WithYear(year).Build();
    program.MatchTmdb(movie);
    movie.UpdateRadarrStatus(RadarrMovieLookup.Held(status));
    db.Add(program);

    RuvEpisode episode = new RuvEpisodeBuilder()
        .WithProgram(program)
        .WithRuvId($"{id}01")
        .WithTitle(name)
        .WithDescription($"Movie {name}.")
        .WithFirstRun(now.AddDays(-1))
        .Build();
    if (id == 1006)
    {
        episode.UpdateExpiryDate(DateOnly.FromDateTime(now).AddDays(365));
    }

    movieEpisodes.Add(episode);
}

// States 26 episodes of which RÚV has 4, so the program page shows "4 of 26 episodes".
RuvProgram expiring = new RuvProgramBuilder()
    .WithRuvId(1008)
    .WithChannel("RÚV")
    .WithName("Konráð og Baldur")
    .WithMultipleEpisodes()
    .WithSlug("seed-1008")
    .WithDescription("Sample program with unmatched numbered episodes for visual review.")
    .Build();
expiring.MatchTvdb(new TvdbSeriesBuilder().WithId(8008).Build());
expiring.SetMonitoredStatus(true);
expiring.SetHasMissingEpisodes(true);
db.Add(expiring);
DateOnly today = DateOnly.FromDateTime(now);
DateOnly?[] expiries = [today.AddDays(61), today.AddDays(5), null, today.AddDays(30)];
for (int n = 1; n <= expiries.Length; n++)
{
    expiring.TryAddEpisode(
        $"1008{n:00}",
        new Uri("http://127.0.0.1:1/seed"),
        $"Þáttur {n} af 26",
        $"Numbered episode {n}.",
        now.AddDays(-n),
        TimeSpan.FromMinutes(13),
        expiries[n - 1]);
}

RuvProgram unmonitored = new RuvProgramBuilder()
    .WithRuvId(1009)
    .WithChannel("RÚV")
    .WithName("Kennarinn")
    .WithForeignName("Belfer")
    .WithMultipleEpisodes()
    .WithSlug("seed-1009")
    .WithDescription("Sample program matched to TVDB and not monitored, for the Add to Sonarr row action.")
    .Build();
unmonitored.MatchTvdb(new TvdbSeriesBuilder().WithId(8009).Build());
db.Add(unmonitored);

episodes[2].UpdateExpiryDate(today.AddDays(2));
episodes[4].UpdateExpiryDate(today);

db.AddRange(episodes);
db.AddRange(movieEpisodes);

db.AddRange(
    new DownloadQueueItemBuilder().WithEpisode(episodes[0]).Downloaded().Build(),
    new DownloadQueueItemBuilder().WithEpisode(episodes[2]).Failed("Seeded failure: stream unavailable").Build(),
    new DownloadQueueItemBuilder().WithEpisode(episodes[4]).Exhausted().Build(),
    new DownloadQueueItemBuilder().WithEpisode(episodes[6]).Interrupted().Build(),
    new DownloadQueueItemBuilder().WithEpisode(movieEpisodes[0]).Downloaded().Build());

await db.SaveChangesAsync();

// A long Pending queue for the Downloads page. DownloadQueueProcessor would try FFmpeg on these items, so run the app
// with Ruvarr__PauseDownloadQueue=true. Items are queued in this order; the three with expiry dates jump ahead in pick order.
// The missing movie Djúpið is already Pending: its Radarr status queued it in the save above.
RuvProgram stories = SeedProgram(1011, "Sögur úr sveitinni", 8011);
RuvProgram news = SeedProgram(1012, "Krakkafréttir", null);
RuvProgram drama = SeedProgram(1013, "Bryggjan", 8013);
List<RuvEpisode> storyEpisodes = [.. Enumerable.Range(1, 10).Select(n => SeedEpisode(stories, n, 3, $"Saga {n}", TimeSpan.FromMinutes(12.5 + (n % 3)), n == 9 ? today.AddDays(7) : null))];
RuvEpisode newsEpisode = SeedEpisode(news, 1, null, "Krakkafréttir dagsins", TimeSpan.FromMinutes(7), today.AddDays(1));
List<RuvEpisode> dramaEpisodes = [.. Enumerable.Range(1, 8).Select(n => SeedEpisode(drama, n, 1, $"{n}. kafli", TimeSpan.FromMinutes(46 + n), n == 3 ? today.AddDays(3) : null))];
await db.SaveChangesAsync();

RuvEpisode[] queue =
[
    .. storyEpisodes[..5],
    newsEpisode,
    .. storyEpisodes[5..7],
    .. dramaEpisodes,
    .. storyEpisodes[7..],
];
foreach (RuvEpisode episode in queue)
{
    db.Add(new DownloadQueueItemBuilder().WithEpisode(episode).Build());
    await db.SaveChangesAsync();
}

await Console.Out.WriteLineAsync($"Seeded {await db.Set<RuvProgram>().CountAsync()} programs and {await db.Set<RuvEpisode>().CountAsync()} episodes into {dbPath}");
await Console.Out.WriteLineAsync($"Seeded {queue.Length} Pending downloads; start the app with Ruvarr__PauseDownloadQueue=true");
await Console.Out.WriteLineAsync(
    $"Seeded movie programs: {string.Join(", ", movies.Select(m => m.Id))} (open /program/<id>)");
return 0;

RuvProgram SeedProgram(int ruvId, string name, int? tvdbSeriesId)
{
    RuvProgram program = new RuvProgramBuilder()
        .WithRuvId(ruvId)
        .WithChannel("RÚV")
        .WithName(name)
        .WithMultipleEpisodes()
        .WithSlug($"seed-{ruvId}")
        .WithDescription($"Sample program {name} for the Downloads queue.")
        .Build();
    if (tvdbSeriesId is { } seriesId)
    {
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(seriesId).Build());
    }

    db.Add(program);
    return program;
}

RuvEpisode SeedEpisode(RuvProgram program, int n, int? season, string title, TimeSpan duration, DateOnly? expiryDate)
{
    RuvEpisodeBuilder builder = new RuvEpisodeBuilder()
        .WithProgram(program)
        .WithRuvId($"{program.RuvId}{n:00}")
        .WithTitle(title)
        .WithDescription($"Episode {n} of {program.Name}.")
        .WithFirstRun(now.AddDays(-n))
        .WithDuration(duration)
        .WithExpiryDate(expiryDate);
    RuvEpisode episode = season is { } s
        ? builder.BuildMatched(tvdbId: (program.RuvId * 100) + n, season: s, episodeNumber: n)
        : builder.Build();
    db.Add(episode);
    return episode;
}

// Long enough to be cut off in the episode table at desktop and phone widths, with the line breaks a copy keeps.
static string PabloDescription(int n) => string.Join(
    '\n',
    $"Í þætti {n} leggur refurinn Pablo af stað í langa ferð yfir heiðina til að finna týnda vettlinginn sinn.",
    "Á leiðinni hittir hann forvitna kind, syfjaðan hrafn og gamla rjúpu sem kann ótal sögur um veðrið.",
    "Saman læra þau að það er betra að biðja um hjálp en að villast einn í þokunni.",
    "",
    "Sögur þáttarins:",
    "Vettlingurinn sem fauk",
    "Kindin sem vildi fljúga",
    "Þokan á heiðinni");

// RÚV states 18 episodes and lacks 13, 14, 16 and 18, so the status strip shows numbered gaps.
static string PabloTitle(int n) => $"Þáttur {(n <= 12 ? n : 2 * n - 11)} af 18";
