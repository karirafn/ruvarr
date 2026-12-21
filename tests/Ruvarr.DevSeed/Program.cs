using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Ruvarr;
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
    TmdbApiKey: "seed-tmdb-key");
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
    db.Add(program);

    for (int n = 1; n <= count; n++)
    {
        RuvEpisodeBuilder builder = new RuvEpisodeBuilder()
            .WithProgram(program)
            .WithRuvId($"{id}{n:00}")
            .WithTitle($"{name} – þáttur {n}")
            .WithDescription($"Episode {n} of {name}.")
            .WithFirstRun(now.AddDays(-7 * (count - n)));
        episodes.Add(n % 2 == 1 ? builder.BuildMatched(tvdbId: id, season: 1, episodeNumber: n) : builder.Build());
    }
}

db.AddRange(episodes);

db.AddRange(
    new DownloadQueueItemBuilder().WithEpisode(episodes[0]).Downloaded().Build(),
    new DownloadQueueItemBuilder().WithEpisode(episodes[2]).Failed("Seeded failure: stream unavailable").Build(),
    new DownloadQueueItemBuilder().WithEpisode(episodes[4]).Exhausted().Build(),
    new DownloadQueueItemBuilder().WithEpisode(episodes[6]).Interrupted().Build());

await db.SaveChangesAsync();
await Console.Out.WriteLineAsync($"Seeded {programs.Length} programs and {episodes.Count} episodes into {dbPath}");
return 0;
