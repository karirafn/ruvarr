using System.Net;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using NSubstitute;

using Quartz;

using Ruvarr.Contracts;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Jobs;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.Downloads;

public sealed class EnglishSubtitledVersionTests : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
{
    private const string English = "EN";
    private const string Plain = "PLAIN";
    private const string OtherPlain = "PLAIN2";
    private const int TvdbId = 5001;
    private const int OtherTvdbId = 5002;

    private static readonly DateTime FirstRun = new(2026, 1, 1, 20, 0, 0, DateTimeKind.Utc);

    private readonly SonarrStubHandler _sonarr = new();
    private readonly IFfmpegService _ffmpeg = Substitute.For<IFfmpegService>();
    private readonly IRuvStreamInspector _streamInspector = Substitute.For<IRuvStreamInspector>();
    private readonly WebApplicationFactory<Program> _host;
    private readonly TvdbSeries _series = new TvdbSeriesBuilder().WithId(5000).WithName("Show").Build();
    private readonly TmdbMovie _movie = new TmdbMovieBuilder().WithId(771).Build();

    public EnglishSubtitledVersionTests(IntegrationTestFactory factory)
    {
        _host = factory.WithSonarrHandler(_sonarr, services =>
        {
            services.RemoveAll<IFfmpegService>();
            services.AddSingleton(_ffmpeg);
            services.RemoveAll<IRuvStreamInspector>();
            services.AddSingleton(_streamInspector);
        });

        // The file's content is the stream's address, so a test can tell which version a file holds.
        _ffmpeg.DownloadAsync(
                Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<FfmpegProgressData>?>(), Arg.Any<CancellationToken>())
            .Returns(callInfo => File.WriteAllTextAsync(callInfo.ArgAt<string>(1), callInfo.ArgAt<Uri>(0).ToString(), callInfo.ArgAt<CancellationToken>(4)));
        _streamInspector.ReadStreamFormatAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns(StreamFormat.Unknown);
        _streamInspector.ReadStreamDurationAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns((double?)null);
        _sonarr.Respond(HttpMethod.Get, "/api/v3/series", HttpStatusCode.OK, JsonSerializer.Serialize(Array.Empty<object>()));
        _sonarr.Respond(HttpMethod.Get, "/api/v3/manualimport", HttpStatusCode.OK, JsonSerializer.Serialize(Array.Empty<object>()));
    }

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    private RuvarrSettings Settings => _host.Services.GetRequiredService<ISettingsStore>().Current;

    public async ValueTask InitializeAsync()
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        await dbContext.Database.EnsureDeletedAsync(CancellationToken);
        await dbContext.Database.MigrateAsync(CancellationToken);
        ISettingsStore store = _host.Services.GetRequiredService<ISettingsStore>();
        await store.SaveAsync(
            store.Current with
            {
                SonarrBaseAddress = "http://sonarr.test",
                SonarrApiKey = "key",
                RadarrBaseAddress = "http://radarr.test",
                RadarrApiKey = "key",
            },
            CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        string downloadsRoot = Settings.DownloadsRoot;
        await _host.DisposeAsync();
        _sonarr.Dispose();

        if (Directory.Exists(downloadsRoot))
        {
            Directory.Delete(downloadsRoot, recursive: true);
        }
    }

    private static Uri StreamOf(string ruvId) => new($"https://example.com/{ruvId}.m3u8");

    private static RuvProgram Program(string ruvId, DateTime firstRun)
    {
        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(ruvId switch { English => 1, Plain => 2, _ => 3 })
            .WithName(ruvId == English ? "Þáttur (with English subtitles)" : "Þáttur")
            .WithMultipleEpisodes()
            .Build();
        program.TryAddEpisode(ruvId, StreamOf(ruvId), "Titill", "", firstRun, TimeSpan.FromMinutes(30));
        return program;
    }

    private RuvEpisode SeriesEpisode(string ruvId, int[]? tvdbIds = null, DateTime? firstRun = null)
    {
        RuvProgram program = Program(ruvId, firstRun ?? FirstRun);
        program.MatchTvdb(_series);
        program.Episodes[0].MatchMultiple(
            [.. (tvdbIds ?? [TvdbId]).Select((id, i) => TvdbEpisode.Create(id, 1, i + 1))], SonarrStatuses.NotTracked, MatchOrigin.Automatic);
        return program.Episodes[0];
    }

    private RuvEpisode MovieEpisode(string ruvId, DateTime? firstRun = null)
    {
        RuvProgram program = Program(ruvId, firstRun ?? FirstRun);
        program.MatchTmdb(_movie);
        return program.Episodes[0];
    }

    private static DownloadQueueItem Item(RuvEpisode episode, string state)
    {
        DownloadQueueItemBuilder builder = new DownloadQueueItemBuilder().WithEpisode(episode);
        switch (state)
        {
            case "Pending": return builder.Build();
            case "PendingAfterAttempt": return builder.Interrupted().Build();
            case "PendingRepair": return builder.AsRepair().Build();
            case "Failed": return builder.Failed("reason").Build();
            case "Exhausted": return builder.Exhausted().Build();
            case "Complete": return builder.Downloaded().Build();
            case "Retried":
                DownloadQueueItem retried = builder.Exhausted().Build();
                retried.RetryNow();
                return retried;
            case "Downloading":
                DownloadQueueItem downloading = builder.Build();
                downloading.MarkDownloading();
                return downloading;
            case "AwaitingImport":
                DownloadQueueItem awaiting = builder.Build();
                awaiting.MarkDownloading();
                awaiting.MarkImportRequested();
                awaiting.MarkDownloaded();
                return awaiting;
            default: throw new ArgumentOutOfRangeException(nameof(state), state, null);
        }
    }

    private async Task SeedAsync(params object[] entities)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        foreach (object entity in entities)
        {
            dbContext.Add(entity is RuvEpisode episode ? episode.Program : entity);
        }

        await dbContext.SaveChangesAsync(CancellationToken);
    }

    private static async Task<RuvEpisode> LoadAsync(RuvarrDbContext dbContext, string ruvId) =>
        await dbContext.Set<RuvEpisode>()
            .Include(x => x.Program)
            .Include(x => x.TvdbEpisodes)
            .SingleAsync(x => x.RuvId == ruvId, CancellationToken);

    private static void TurnMissing(RuvEpisode episode) =>
        episode.UpdateSonarrStatus(episode.TvdbEpisodes.ToDictionary(x => x.TvdbId, _ => SonarrEpisodeStatus.Missing));

    private async Task TurnMissingAsync(params string[] ruvIds)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        foreach (string ruvId in ruvIds)
        {
            TurnMissing(await LoadAsync(dbContext, ruvId));
        }

        await dbContext.SaveChangesAsync(CancellationToken);
    }

    private async Task RunProcessorAsync()
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        DownloadQueueProcessor processor = ActivatorUtilities.CreateInstance<DownloadQueueProcessor>(scope.ServiceProvider);
        await processor.Execute(Substitute.For<IJobExecutionContext>(), CancellationToken);
    }

    // Each stored item as "episode:status", such as "PLAIN:Pending".
    private async Task<List<string>> StoredAsync()
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        return [.. (await dbContext.Set<DownloadQueueItem>().Include(x => x.Episode).ToListAsync(CancellationToken))
            .Select(x => $"{x.Episode.RuvId}:{x.Status}")];
    }

    private async Task<DownloadQueueItem> StoredItemAsync(string ruvId)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        return await dbContext.Set<DownloadQueueItem>().SingleAsync(x => x.Episode.RuvId == ruvId, CancellationToken);
    }

    private async Task<string> WriteCompletedFileAsync(RuvEpisode episode, string content)
    {
        string path = DownloadFileStore.CompletedPath(Settings, DownloadKind.Episode, episode.ToFilename(StreamFormat.Unknown));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content, CancellationToken);
        return path;
    }

    private IEnumerable<Uri> Downloaded() => _ffmpeg.ReceivedCalls()
        .Where(c => c.GetMethodInfo().Name == nameof(IFfmpegService.DownloadAsync))
        .Select(c => (Uri)c.GetArguments()[0]!);

    [Theory]
    [InlineData(English, Plain)]
    [InlineData(Plain, English)]
    public async Task BothTurnMissingOneAfterTheOther_QueuesOnlyThePlainOne(string first, string second)
    {
        // Arrange
        await SeedAsync(SeriesEpisode(English), SeriesEpisode(Plain));

        // Act
        await TurnMissingAsync(first);
        await TurnMissingAsync(second);

        // Assert
        (await StoredAsync()).ShouldBe([$"{Plain}:Pending"]);
    }

    [Theory]
    [InlineData(English, Plain)]
    [InlineData(Plain, English)]
    public async Task BothTurnMissingInOneSave_QueuesOnlyThePlainOne(string first, string second)
    {
        // Arrange
        await SeedAsync(SeriesEpisode(English), SeriesEpisode(Plain));

        // Act
        await TurnMissingAsync(first, second);

        // Assert
        (await StoredAsync()).ShouldBe([$"{Plain}:Pending"]);
    }

    [Fact]
    public async Task EnglishTurnsMissing_WithoutAPlainVersion_QueuesTheEnglishOne()
    {
        // Arrange
        await SeedAsync(SeriesEpisode(English));

        // Act
        await TurnMissingAsync(English);

        // Assert
        (await StoredAsync()).ShouldBe([$"{English}:Pending"]);
    }

    [Fact]
    public async Task EnglishTurnsMissing_WhenThePlainOneCoversOnlySomeOfItsTvdbEpisodes_QueuesTheEnglishOne()
    {
        // Arrange
        await SeedAsync(SeriesEpisode(English, [TvdbId, OtherTvdbId]), SeriesEpisode(Plain, [TvdbId]));

        // Act
        await TurnMissingAsync(English);

        // Assert
        (await StoredAsync()).ShouldBe([$"{English}:Pending"]);
    }

    [Fact]
    public async Task EnglishTurnsMissing_WhenThePlainOneIsExhausted_QueuesTheEnglishOne()
    {
        // Arrange
        RuvEpisode plain = SeriesEpisode(Plain);
        await SeedAsync(SeriesEpisode(English), plain, Item(plain, "Exhausted"));

        // Act
        await TurnMissingAsync(English);

        // Assert
        (await StoredAsync()).ShouldBe([$"{Plain}:Exhausted", $"{English}:Pending"], ignoreOrder: true);
    }

    [Fact]
    public async Task EnglishTurnsMissing_WithSeveralPlainVersions_QueuesTheEarliestFirstRun()
    {
        // Arrange
        await SeedAsync(
            SeriesEpisode(English), SeriesEpisode(Plain, firstRun: FirstRun.AddDays(2)), SeriesEpisode(OtherPlain, firstRun: FirstRun.AddDays(1)));

        // Act
        await TurnMissingAsync(English);

        // Assert
        (await StoredAsync()).ShouldBe([$"{OtherPlain}:Pending"]);
    }

    [Fact]
    public async Task EnglishTurnsMissing_WhileThePlainOneAwaitsImport_QueuesNothing()
    {
        // Arrange
        RuvEpisode plain = SeriesEpisode(Plain);
        await SeedAsync(SeriesEpisode(English), plain, Item(plain, "AwaitingImport"));

        // Act
        await TurnMissingAsync(English);

        // Assert
        (await StoredAsync()).ShouldBe([$"{Plain}:Complete"]);
    }

    [Theory]
    [InlineData("Pending")]
    [InlineData("PendingAfterAttempt")]
    [InlineData("PendingRepair")]
    [InlineData("Failed")]
    [InlineData("Exhausted")]
    public async Task PlainTurnsMissing_ReplacesAWaitingEnglishDownload_AndDeletesItsFile(string state)
    {
        // Arrange
        RuvEpisode english = SeriesEpisode(English);
        DownloadQueueItem item = Item(english, state);
        await SeedAsync(english, SeriesEpisode(Plain), item);
        string path = await WriteCompletedFileAsync(english, "english");

        // Act
        await TurnMissingAsync(Plain);

        // Assert
        (await StoredAsync()).ShouldBe([$"{Plain}:Pending"]);
        File.Exists(path).ShouldBe(item.FileName is null);
    }

    [Theory]
    [InlineData("Downloading", "Downloading")]
    [InlineData("AwaitingImport", "Complete")]
    public async Task PlainTurnsMissing_WhileTheEnglishOneIsUnderway_QueuesNothing(string state, string stored)
    {
        // Arrange
        RuvEpisode english = SeriesEpisode(English);
        await SeedAsync(english, SeriesEpisode(Plain), Item(english, state));

        // Act
        await TurnMissingAsync(Plain);

        // Assert
        (await StoredAsync()).ShouldBe([$"{English}:{stored}"]);
    }

    [Fact]
    public async Task PlainTurnsMissing_WhenItIsExhausted_KeepsTheEnglishDownload()
    {
        // Arrange
        RuvEpisode english = SeriesEpisode(English);
        RuvEpisode plain = SeriesEpisode(Plain);
        await SeedAsync(english, plain, Item(english, "Pending"), Item(plain, "Exhausted"));

        // Act
        await TurnMissingAsync(Plain);

        // Assert
        (await StoredAsync()).ShouldBe([$"{English}:Pending", $"{Plain}:Exhausted"], ignoreOrder: true);
    }

    [Fact]
    public async Task PlainTurnsMissing_WhenTheTrackedEnglishItemHasStartedDownloading_QueuesNothing()
    {
        // Arrange
        RuvEpisode english = SeriesEpisode(English);
        await SeedAsync(english, SeriesEpisode(Plain), Item(english, "Pending"));
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        DownloadQueueItem tracked = await dbContext.Set<DownloadQueueItem>().SingleAsync(CancellationToken);
        tracked.Status.ShouldBe(DownloadQueueStatus.Pending);
        await using (AsyncServiceScope otherScope = _host.Services.CreateAsyncScope())
        {
            RuvarrDbContext other = otherScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
            await LoadAsync(other, English);
            (await other.Set<DownloadQueueItem>().SingleAsync(CancellationToken)).MarkDownloading();
            await other.SaveChangesAsync(CancellationToken);
        }

        // Act
        TurnMissing(await LoadAsync(dbContext, Plain));
        await dbContext.SaveChangesAsync(CancellationToken);

        // Assert
        (await StoredAsync()).ShouldBe([$"{English}:Downloading"]);
    }

    [Fact]
    public async Task EnglishTurnsMissing_WhenTheTrackedExhaustedPlainItemWasDismissed_QueuesThePlainOne()
    {
        // Arrange
        RuvEpisode plain = SeriesEpisode(Plain);
        await SeedAsync(SeriesEpisode(English), plain, Item(plain, "Exhausted"));
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        await dbContext.Set<DownloadQueueItem>().Include(x => x.Episode).SingleAsync(CancellationToken);
        await using (AsyncServiceScope otherScope = _host.Services.CreateAsyncScope())
        {
            RuvarrDbContext other = otherScope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
            other.Remove(await other.Set<DownloadQueueItem>().SingleAsync(CancellationToken));
            await other.SaveChangesAsync(CancellationToken);
        }

        // Act
        TurnMissing(await LoadAsync(dbContext, English));
        await dbContext.SaveChangesAsync(CancellationToken);

        // Assert
        (await StoredAsync()).ShouldBe([$"{Plain}:Pending"]);
    }

    [Theory]
    [InlineData("Pending")]
    [InlineData("Retried")]
    public async Task Processor_SwapsAPickedEnglishDownloadForThePlainVersion(string state)
    {
        // Arrange
        RuvEpisode english = SeriesEpisode(English);
        await SeedAsync(english, SeriesEpisode(Plain), Item(english, state));

        // Act
        await RunProcessorAsync();

        // Assert
        (await StoredAsync()).ShouldBe([$"{Plain}:Pending"]);
        Downloaded().ShouldBeEmpty();
    }

    [Fact]
    public async Task Processor_SwapsADownloadTheUserStarted()
    {
        // Arrange
        await SeedAsync(SeriesEpisode(English), SeriesEpisode(Plain));
        await using (AsyncServiceScope scope = _host.Services.CreateAsyncScope())
        {
            RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
            (await LoadAsync(dbContext, English)).RequestDownload();
            await dbContext.SaveChangesAsync(CancellationToken);
        }

        (await StoredAsync()).ShouldBe([$"{English}:Pending"]);

        // Act
        await RunProcessorAsync();

        // Assert
        (await StoredAsync()).ShouldBe([$"{Plain}:Pending"]);
    }

    [Theory]
    [InlineData("Pending", "Pending")]
    [InlineData("Failed", "Failed")]
    [InlineData("AwaitingImport", "Complete")]
    public async Task Processor_OnlyDismissesTheEnglishDownload_WhileThePlainOneIsUnderway(string plainState, string stored)
    {
        // Arrange
        RuvEpisode english = SeriesEpisode(English);
        RuvEpisode plain = SeriesEpisode(Plain);
        DownloadQueueItem englishItem = Item(english, "Pending");
        await Task.Delay(TimeSpan.FromMilliseconds(5), CancellationToken);
        await SeedAsync(english, plain, englishItem, Item(plain, plainState));

        // Act
        await RunProcessorAsync();

        // Assert
        (await StoredAsync()).ShouldBe([$"{Plain}:{stored}"]);
        Downloaded().ShouldBeEmpty();
    }

    [Fact]
    public async Task Processor_DownloadsAnEnglishRepair()
    {
        // Arrange
        RuvEpisode english = SeriesEpisode(English);
        await SeedAsync(english, SeriesEpisode(Plain), Item(english, "PendingRepair"));

        // Act
        await RunProcessorAsync();

        // Assert
        Downloaded().ShouldBe([StreamOf(English)]);
    }

    [Fact]
    public async Task Processor_DownloadsTheEnglishVersion_WhenThePlainOneIsExhausted()
    {
        // Arrange
        RuvEpisode english = SeriesEpisode(English);
        RuvEpisode plain = SeriesEpisode(Plain);
        await SeedAsync(english, plain, Item(english, "Pending"), Item(plain, "Exhausted"));

        // Act
        await RunProcessorAsync();

        // Assert
        Downloaded().ShouldBe([StreamOf(English)]);
    }

    [Fact]
    public async Task Processor_SwapsAnEnglishMovieForTheNewestPlainBroadcast()
    {
        // Arrange
        RuvEpisode english = MovieEpisode(English, FirstRun.AddDays(3));
        await SeedAsync(
            english, MovieEpisode(Plain, FirstRun.AddDays(2)), MovieEpisode(OtherPlain, FirstRun.AddDays(1)), Item(english, "Pending"));

        // Act
        await RunProcessorAsync();

        // Assert
        (await StoredAsync()).ShouldBe([$"{Plain}:Pending"]);
    }

    [Fact]
    public async Task Processor_OnlyDismissesTheEnglishMovie_WhileAnotherPlainBroadcastIsUnderway()
    {
        // Arrange
        RuvEpisode english = MovieEpisode(English);
        RuvEpisode older = MovieEpisode(OtherPlain, FirstRun.AddDays(-1));
        await SeedAsync(english, MovieEpisode(Plain), older, Item(english, "Pending"), Item(older, "Failed"));

        // Act
        await RunProcessorAsync();

        // Assert
        (await StoredAsync()).ShouldBe([$"{OtherPlain}:Failed"]);
    }

    [Fact]
    public async Task SwappingAnEnglishDownload_KeepsTheFileThePlainOneRecorded()
    {
        // Arrange
        RuvEpisode english = SeriesEpisode(English);
        RuvEpisode plain = SeriesEpisode(Plain);
        await SeedAsync(english, plain, Item(english, "PendingAfterAttempt"), Item(plain, "AwaitingImport"));
        string path = await WriteCompletedFileAsync(plain, "plain");

        // Act
        await RunProcessorAsync();

        // Assert
        (await StoredAsync()).ShouldBe([$"{Plain}:Complete"]);
        File.Exists(path).ShouldBeTrue();
    }

    [Theory]
    [InlineData("Pending")]
    [InlineData("PendingAfterAttempt")]
    public async Task PlainDownload_ReplacesAFileTheEnglishVersionRecorded(string plainState)
    {
        // Arrange
        RuvEpisode english = SeriesEpisode(English);
        RuvEpisode plain = SeriesEpisode(Plain);
        await SeedAsync(english, plain, Item(english, "Complete"), Item(plain, plainState));
        string path = await WriteCompletedFileAsync(english, "english");

        // Act
        await RunProcessorAsync();

        // Assert
        (await File.ReadAllTextAsync(path, CancellationToken)).ShouldBe(StreamOf(Plain).ToString());
        (await StoredItemAsync(English)).FileName.ShouldBeNull();
        (await StoredItemAsync(Plain)).FileName.ShouldBe(Path.GetFileName(path));
    }

    [Fact]
    public async Task PlainDownload_ReplacesAFileNoDownloadRecorded()
    {
        // Arrange
        RuvEpisode plain = SeriesEpisode(Plain);
        await SeedAsync(plain, Item(plain, "Pending"));
        string path = await WriteCompletedFileAsync(plain, "of a removed episode");

        // Act
        await RunProcessorAsync();

        // Assert
        (await File.ReadAllTextAsync(path, CancellationToken)).ShouldBe(StreamOf(Plain).ToString());
    }

    [Fact]
    public async Task PlainDownload_FailsWithoutAFileName_WhenTheEnglishFileCannotBeDeleted()
    {
        // Arrange
        RuvEpisode english = SeriesEpisode(English);
        RuvEpisode plain = SeriesEpisode(Plain);
        await SeedAsync(english, plain, Item(english, "Complete"), Item(plain, "PendingAfterAttempt"));
        string path = await WriteCompletedFileAsync(english, "english");
        string directory = Path.GetDirectoryName(path)!;
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Deleting is blocked through Unix directory permissions");
            return;
        }

        UnixFileMode mode = File.GetUnixFileMode(directory);
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        // Act
        try
        {
            await RunProcessorAsync();
        }
        finally
        {
            File.SetUnixFileMode(directory, mode);
        }

        // Assert
        DownloadQueueItem stored = await StoredItemAsync(Plain);
        stored.ShouldSatisfyAllConditions(
            () => stored.Status.ShouldBe(DownloadQueueStatus.Failed),
            () => stored.FailureReason.ShouldBe(DownloadFailureReason.ExistingFileNotDeleted),
            () => stored.FileName.ShouldBeNull());
        Downloaded().ShouldBeEmpty();
    }

    [Fact]
    public async Task EnglishDownload_ReusesACompletedFileOfItsName()
    {
        // Arrange
        RuvEpisode english = SeriesEpisode(English);
        await SeedAsync(english, Item(english, "Pending"));
        await WriteCompletedFileAsync(english, "whole");

        // Act
        await RunProcessorAsync();

        // Assert
        Downloaded().ShouldBeEmpty();
    }
}
