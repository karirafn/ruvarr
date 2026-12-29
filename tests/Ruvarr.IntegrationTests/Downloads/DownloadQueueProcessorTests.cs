using System.Net;
using System.Text.Json;
using System.Web;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using NSubstitute;

using Quartz;

using Ruvarr.Contracts;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Queries.GetDownloadQueue;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Jobs;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.IntegrationTests.Downloads;

public sealed class DownloadQueueProcessorTests : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
{
    private const string SonarrBaseAddress = "http://sonarr.test";
    private const string SonarrApiKey = "test-key";
    private const int TvdbSeriesId = 5000;
    private const int TvdbEpisodeId = 5001;
    private const int SonarrSeriesId = 42;
    private const int SonarrEpisodeId = 201;

    private readonly SonarrStubHandler _sonarr = new();
    private readonly IFfmpegService _ffmpeg = Substitute.For<IFfmpegService>();
    private readonly IRuvStreamInspector _streamInspector = Substitute.For<IRuvStreamInspector>();
    private readonly WebApplicationFactory<Program> _host;

    public DownloadQueueProcessorTests(IntegrationTestFactory factory)
    {
        _host = factory.WithSonarrHandler(_sonarr, services =>
        {
            services.RemoveAll<IFfmpegService>();
            services.AddSingleton(_ffmpeg);
            services.RemoveAll<IRuvStreamInspector>();
            services.AddSingleton(_streamInspector);
        });

        _ffmpeg.DownloadAsync(
                Arg.Any<Uri>(),
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<IProgress<FfmpegProgressData>?>(),
                Arg.Any<CancellationToken>())
            .Returns(callInfo => File.WriteAllBytesAsync(callInfo.ArgAt<string>(1), [0x00, 0x01, 0x02, 0x03]));
        _streamInspector.EstimateStreamSizeAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .Returns((StreamSizeEstimate?)null);
    }

    public async ValueTask InitializeAsync()
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        await dbContext.Database.EnsureDeletedAsync();
        await dbContext.Database.MigrateAsync();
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

    private RuvarrSettings Settings => _host.Services.GetRequiredService<ISettingsStore>().Current;

    [Fact]
    public async Task MovesDownloadedFileToCompletedEpisodeDirectory()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ConfigureSonarrAsync(SonarrBaseAddress, SonarrApiKey, cancellationToken);
        string fileName = await SeedPendingItemAsync(cancellationToken);
        string completedPath = DownloadFileStore.CompletedPath(Settings, DownloadKind.Episode, fileName);
        ArrangeSonarr(scannedPath: completedPath);

        // Act
        await RunProcessorAsync(cancellationToken);

        // Assert
        File.Exists(completedPath).ShouldBeTrue();
    }

    [Fact]
    public async Task SendsSeriesLookupScanEpisodeLookupAndImportCommandToSonarrInOrder()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ConfigureSonarrAsync(SonarrBaseAddress, SonarrApiKey, cancellationToken);
        string fileName = await SeedPendingItemAsync(cancellationToken);
        ArrangeSonarr(scannedPath: DownloadFileStore.CompletedPath(Settings, DownloadKind.Episode, fileName));

        // Act
        await RunProcessorAsync(cancellationToken);

        // Assert
        IReadOnlyList<RecordedRequest> requests = _sonarr.Requests;
        requests.Select(r => $"{r.Method} {r.Uri.AbsolutePath}").ShouldBe(
        [
            "GET /api/v3/series",
            "GET /api/v3/manualimport",
            "GET /api/v3/episode",
            "POST /api/v3/command",
        ]);
        requests.ShouldAllBe(r => r.Uri.Host == "sonarr.test" && r.ApiKey == SonarrApiKey);

        System.Collections.Specialized.NameValueCollection scanQuery = HttpUtility.ParseQueryString(requests[1].Uri.Query);
        scanQuery["folder"].ShouldBe(Settings.ResolvedEpisodeDownloadDirectory);
        scanQuery["seriesId"].ShouldBeNull();

        HttpUtility.ParseQueryString(requests[2].Uri.Query)["seriesId"].ShouldBe($"{SonarrSeriesId}");
    }

    [Fact]
    public async Task SendsImportCommandCarryingSeriesEpisodesAndReleaseGroup()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ConfigureSonarrAsync(SonarrBaseAddress, SonarrApiKey, cancellationToken);
        string fileName = await SeedPendingItemAsync(cancellationToken);
        string completedPath = DownloadFileStore.CompletedPath(Settings, DownloadKind.Episode, fileName);
        ArrangeSonarr(scannedPath: completedPath);

        // Act
        await RunProcessorAsync(cancellationToken);

        // Assert
        RecordedRequest command = _sonarr.Requests.Single(r => r.Method == HttpMethod.Post);
        using JsonDocument body = JsonDocument.Parse(command.Body!);
        body.RootElement.GetProperty("name").GetString().ShouldBe("ManualImport");
        JsonElement file = body.RootElement.GetProperty("files").EnumerateArray().ShouldHaveSingleItem();
        file.ShouldSatisfyAllConditions(
            () => file.GetProperty("path").GetString().ShouldBe(completedPath),
            () => file.GetProperty("seriesId").GetInt32().ShouldBe(SonarrSeriesId),
            () => file.GetProperty("episodeIds").EnumerateArray().Select(e => e.GetInt32()).ShouldBe([SonarrEpisodeId]),
            () => file.GetProperty("releaseGroup").GetString().ShouldBe("RUV"));
    }

    [Fact]
    public async Task ImportsTheEpisodeMatchedDuringTheDownload_AndRecordsItsTvdbId()
    {
        // Arrange
        const int otherTvdbEpisodeId = 5002;
        const int otherSonarrEpisodeId = 202;
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ConfigureSonarrAsync(SonarrBaseAddress, SonarrApiKey, cancellationToken);
        string fileName = await SeedPendingItemAsync(cancellationToken);
        ArrangeSonarr(scannedPath: DownloadFileStore.CompletedPath(Settings, DownloadKind.Episode, fileName));
        _sonarr.Respond(HttpMethod.Get, "/api/v3/episode", HttpStatusCode.OK, JsonSerializer.Serialize(new[]
        {
            new { id = SonarrEpisodeId, seriesId = SonarrSeriesId, tvdbId = TvdbEpisodeId, seasonNumber = 1, episodeNumber = 1, hasFile = false, monitored = true },
            new { id = otherSonarrEpisodeId, seriesId = SonarrSeriesId, tvdbId = otherTvdbEpisodeId, seasonNumber = 1, episodeNumber = 2, hasFile = false, monitored = true },
        }));
        _ffmpeg.DownloadAsync(
                Arg.Any<Uri>(),
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<IProgress<FfmpegProgressData>?>(),
                Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                await using (AsyncServiceScope scope = _host.Services.CreateAsyncScope())
                {
                    RuvarrDbContext other = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
                    RuvEpisode episode = await other.Set<RuvEpisode>()
                        .Include(x => x.TvdbEpisodes)
                        .SingleAsync(CancellationToken.None);
                    episode.Match(otherTvdbEpisodeId, 1, 2, SonarrStatuses.Missing(otherTvdbEpisodeId), MatchOrigin.Manual);
                    await other.SaveChangesAsync(CancellationToken.None);
                }

                await File.WriteAllBytesAsync(callInfo.ArgAt<string>(1), [0x00, 0x01, 0x02, 0x03]);
            });

        // Act
        await RunProcessorAsync(cancellationToken);

        // Assert
        RecordedRequest command = _sonarr.Requests.Single(r => r.Method == HttpMethod.Post);
        using JsonDocument body = JsonDocument.Parse(command.Body!);
        body.RootElement.GetProperty("files").EnumerateArray().ShouldHaveSingleItem()
            .GetProperty("episodeIds").EnumerateArray().Select(e => e.GetInt32()).ShouldBe([otherSonarrEpisodeId]);
        DownloadQueueItem item = await ReloadItemAsync(cancellationToken);
        item.Status.ShouldBe(DownloadQueueStatus.Complete);
        item.ImportedEpisodes.ShouldHaveSingleItem().TvdbId.ShouldBe(otherTvdbEpisodeId);
    }

    [Fact]
    public async Task PersistsItemAsComplete_WhenSonarrAcceptsImport()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ConfigureSonarrAsync(SonarrBaseAddress, SonarrApiKey, cancellationToken);
        string fileName = await SeedPendingItemAsync(cancellationToken);
        ArrangeSonarr(scannedPath: DownloadFileStore.CompletedPath(Settings, DownloadKind.Episode, fileName));

        // Act
        await RunProcessorAsync(cancellationToken);

        // Assert
        DownloadQueueItem item = await ReloadItemAsync(cancellationToken);
        item.Status.ShouldBe(DownloadQueueStatus.Complete);
    }

    [Fact]
    public async Task PersistsItemAsFailed_WhenSonarrRejectsImportCommand()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ConfigureSonarrAsync(SonarrBaseAddress, SonarrApiKey, cancellationToken);
        string fileName = await SeedPendingItemAsync(cancellationToken);
        string completedPath = DownloadFileStore.CompletedPath(Settings, DownloadKind.Episode, fileName);
        ArrangeSonarr(scannedPath: completedPath, commandStatus: HttpStatusCode.InternalServerError);

        // Act
        await RunProcessorAsync(cancellationToken);

        // Assert
        DownloadQueueItem item = await ReloadItemAsync(cancellationToken);
        item.ShouldSatisfyAllConditions(
            () => item.Status.ShouldBe(DownloadQueueStatus.Failed),
            () => item.FailureReason.ShouldBe("Sonarr manual import command failed"),
            () => item.FailureKind.ShouldBe(DownloadFailureKind.Unclassified),
            () => item.RetryCount.ShouldBe(1),
            () => File.Exists(completedPath).ShouldBeTrue());
    }

    [Fact]
    public async Task PersistsItemAsFailedForUnseenFolder_WhenSonarrScanLacksTheFile()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ConfigureSonarrAsync(SonarrBaseAddress, SonarrApiKey, cancellationToken);
        await SeedPendingItemAsync(cancellationToken);
        ArrangeSonarr(scannedPath: Path.Join(Settings.ResolvedEpisodeDownloadDirectory, "Another.Show.S01E01-RUV.mp4"));

        // Act
        await RunProcessorAsync(cancellationToken);

        // Assert
        DownloadQueueItem item = await ReloadItemAsync(cancellationToken);
        item.ShouldSatisfyAllConditions(
            () => item.Status.ShouldBe(DownloadQueueStatus.Failed),
            () => item.FailureKind.ShouldBe(DownloadFailureKind.SonarrCannotSeeDownloadFolder),
            () => item.FailureReason.ShouldBe(
                $"Sonarr can't see the download folder {Settings.ResolvedEpisodeDownloadDirectory}; retries when the folder check passes"),
            () => item.RetryCount.ShouldBe(1));
    }

    [Fact]
    public async Task LeavesItemPendingWithoutCallingSonarr_WhenSonarrIsNotConfigured()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ConfigureSonarrAsync(baseAddress: "", apiKey: "", cancellationToken);
        await SeedPendingItemAsync(cancellationToken);

        // Act
        await RunProcessorAsync(cancellationToken);

        // Assert
        DownloadQueueItem item = await ReloadItemAsync(cancellationToken);
        item.Status.ShouldBe(DownloadQueueStatus.Pending);
        _sonarr.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task PicksTheItemExpiringSoonest_AheadOfOlderItems()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ConfigureSonarrAsync(SonarrBaseAddress, SonarrApiKey, cancellationToken);
        DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
        await SeedPendingItemsAsync(
            [("ep0001", null), ("ep0002", today.AddDays(10)), ("ep0003", today.AddDays(2))],
            cancellationToken);

        // Act
        await RunProcessorAsync(cancellationToken);

        // Assert
        Uri picked = DownloadedUri();
        picked.ShouldBe(EpisodeUri("ep0003"));
    }

    [Fact]
    public async Task PicksTheOldestItem_WhenItemsExpireOnTheSameDate()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ConfigureSonarrAsync(SonarrBaseAddress, SonarrApiKey, cancellationToken);
        DateOnly expiry = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(5);
        await SeedPendingItemsAsync([("ep0001", expiry), ("ep0002", expiry)], cancellationToken);

        // Act
        await RunProcessorAsync(cancellationToken);

        // Assert
        Uri picked = DownloadedUri();
        picked.ShouldBe(EpisodeUri("ep0001"));
    }

    [Fact]
    public async Task PicksTheOldestItem_WhenNoItemHasAnExpiryDate()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ConfigureSonarrAsync(SonarrBaseAddress, SonarrApiKey, cancellationToken);
        await SeedPendingItemsAsync([("ep0001", null), ("ep0002", null)], cancellationToken);

        // Act
        await RunProcessorAsync(cancellationToken);

        // Assert
        Uri picked = DownloadedUri();
        picked.ShouldBe(EpisodeUri("ep0001"));
    }

    [Fact]
    public async Task PicksTheFirstItemTheDownloadsPageLists()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await ConfigureSonarrAsync(SonarrBaseAddress, SonarrApiKey, cancellationToken);
        DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
        await SeedPendingItemsAsync(
            [("ep0001", null), ("ep0002", today.AddDays(10)), ("ep0003", today.AddDays(2))],
            cancellationToken);

        // Act
        IReadOnlyList<DownloadQueueItemSummary> page = await ListDownloadsPageAsync(cancellationToken);
        await RunProcessorAsync(cancellationToken);

        // Assert
        page.Select(x => x.EpisodeRuvId).ShouldBe(["ep0003", "ep0002", "ep0001"]);
        DownloadedUri().ShouldBe(EpisodeUri(page[0].EpisodeRuvId));
    }

    private async Task<IReadOnlyList<DownloadQueueItemSummary>> ListDownloadsPageAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        return await ActivatorUtilities.CreateInstance<GetDownloadQueueHandler>(scope.ServiceProvider)
            .Handle(new GetDownloadQueueQuery(), cancellationToken);
    }

    private static Uri EpisodeUri(string ruvId) => new($"https://example.com/{ruvId}.m3u8");

    private Uri DownloadedUri() => _ffmpeg.ReceivedCalls()
        .Where(c => c.GetMethodInfo().Name == nameof(IFfmpegService.DownloadAsync))
        .ShouldHaveSingleItem()
        .GetArguments()[0]
        .ShouldBeOfType<Uri>();

    // Seeds one pending item per episode, in the given order, so each item is created after the previous one.
    private async Task SeedPendingItemsAsync(
        IReadOnlyList<(string RuvId, DateOnly? FileExpires)> episodes,
        CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

        RuvProgram program = RuvProgram.Create(1, "RÚV1", "Test Program", null, multipleEpisodes: true);
        foreach ((string ruvId, DateOnly? fileExpires) in episodes)
        {
            program.TryAddEpisode(ruvId, EpisodeUri(ruvId), $"Episode {ruvId}", "", DateTime.UtcNow, TimeSpan.FromMinutes(30), fileExpires);
        }

        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        foreach (RuvEpisode episode in program.Episodes)
        {
            dbContext.Set<DownloadQueueItem>().Add(DownloadQueueItem.Create(episode));
            await dbContext.SaveChangesAsync(cancellationToken);
            await Task.Delay(TimeSpan.FromMilliseconds(5), cancellationToken);
        }
    }

    private async Task ConfigureSonarrAsync(string baseAddress, string apiKey, CancellationToken cancellationToken)
    {
        ISettingsStore store = _host.Services.GetRequiredService<ISettingsStore>();
        await store.SaveAsync(store.Current with { SonarrBaseAddress = baseAddress, SonarrApiKey = apiKey }, cancellationToken);
    }

    private async Task<string> SeedPendingItemAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

        RuvProgram program = RuvProgram.Create(1, "RÚV1", "Test Program", null, multipleEpisodes: true);
        program.TryAddEpisode("ep0001", new Uri("https://example.com/ep.m3u8"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.MatchTvdb(TvdbSeries.Create(TvdbSeriesId, "Test Series"));
        RuvEpisode episode = program.Episodes[0];
        episode.Match(tvdbId: TvdbEpisodeId, season: 1, episode: 1, sonarrStatuses: SonarrStatuses.Missing(TvdbEpisodeId), origin: MatchOrigin.Automatic);
        dbContext.Set<RuvProgram>().Add(program);

        // Matching the episode as missing in Sonarr queues it: EpisodeMissingEventHandler adds the pending item.
        await dbContext.SaveChangesAsync(cancellationToken);

        return episode.ToFilename(StreamFormat.Unknown);
    }

    private void ArrangeSonarr(string scannedPath, HttpStatusCode commandStatus = HttpStatusCode.Created)
    {
        _sonarr.Respond(HttpMethod.Get, "/api/v3/series", HttpStatusCode.OK, JsonSerializer.Serialize(new[]
        {
            new { id = SonarrSeriesId, tvdbId = TvdbSeriesId, title = "Test Series" },
        }));
        _sonarr.Respond(HttpMethod.Get, "/api/v3/manualimport", HttpStatusCode.OK, JsonSerializer.Serialize(new[]
        {
            new
            {
                id = 1,
                path = scannedPath,
                relativePath = Path.GetFileName(scannedPath),
                name = Path.GetFileNameWithoutExtension(scannedPath),
                size = 4,
                seasonNumber = 1,
                episodes = Array.Empty<object>(),
                quality = new
                {
                    quality = new { id = 4, name = "HDTV-720p", source = "television", resolution = 720 },
                    revision = new { version = 1, real = 0, isRepack = false },
                },
                languages = new[] { new { id = 1, name = "English" } },
                releaseType = "singleEpisode",
            },
        }));
        _sonarr.Respond(HttpMethod.Get, "/api/v3/episode", HttpStatusCode.OK, JsonSerializer.Serialize(new[]
        {
            new { id = SonarrEpisodeId, seriesId = SonarrSeriesId, tvdbId = TvdbEpisodeId, seasonNumber = 1, episodeNumber = 1, hasFile = false, monitored = true },
        }));
        _sonarr.Respond(HttpMethod.Post, "/api/v3/command", commandStatus, JsonSerializer.Serialize(new { id = 1, name = "ManualImport" }));
    }

    private async Task RunProcessorAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        DownloadQueueProcessor processor = ActivatorUtilities.CreateInstance<DownloadQueueProcessor>(scope.ServiceProvider);
        await processor.Execute(Substitute.For<IJobExecutionContext>(), cancellationToken);
    }

    private async Task<DownloadQueueItem> ReloadItemAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        return await dbContext.Set<DownloadQueueItem>().SingleAsync(cancellationToken);
    }
}
