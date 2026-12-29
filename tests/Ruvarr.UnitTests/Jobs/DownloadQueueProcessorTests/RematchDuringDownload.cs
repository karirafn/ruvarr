using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
using Ruvarr.Downloads.Notifiers;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.Jobs;
using Ruvarr.Programs.Domain;
using Ruvarr.RadarrFolderCheck;
using Ruvarr.Settings;
using Ruvarr.SonarrFolderCheck;
using Ruvarr.Testing.Builders;
using Ruvarr.Testing.Logging;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.DownloadQueueProcessorTests;

// The match is changed through a second context while the download runs, as a user re-matching on another page would.
public sealed class RematchDuringDownload : IDisposable
{
    private const int TvdbSeriesId = 5000;
    private const int TvdbEpisodeId = 5001;
    private const int OtherTvdbEpisodeId = 5002;
    private const int SonarrSeriesId = 42;
    private const int SonarrEpisodeId = 201;
    private const int OtherSonarrEpisodeId = 202;
    private const int NewTvdbSeriesId = 6000;
    private const int NewSeriesTvdbEpisodeId = 6001;
    private const int NewSonarrSeriesId = 43;
    private const int NewSeriesSonarrEpisodeId = 301;
    private const int TmdbId = 771;
    private const int RadarrMovieId = 12;

    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly IRadarrClient _radarr = Substitute.For<IRadarrClient>();
    private readonly IFfmpegService _ffmpeg = Substitute.For<IFfmpegService>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly RecordingLogger<DownloadQueueProcessor> _logger = new();
    private readonly DownloadProgressNotifier _progressNotifier = new(
        Substitute.For<IDomainEventBroadcaster>(), TimeProvider.System);
    private readonly DownloadFileStore _fileStore = new(NullLogger<DownloadFileStore>.Instance);
    private readonly DiscardedEventRecorder _discardedEvents = new();
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ruvarr-rm-{Guid.NewGuid()}");
    private readonly RuvarrSettings _settings;
    private readonly ServiceProvider _serviceProvider;
    private Func<RuvarrDbContext, Task> _rematch = _ => Task.CompletedTask;

    public RematchDuringDownload()
    {
        Directory.CreateDirectory(_tempRoot);

        _settings = new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key",
            RadarrBaseAddress: "http://radarr:7878", RadarrApiKey: "radarr-key")
        {
            DownloadsRoot = _tempRoot
        };
        _settingsStore.Current.Returns(_settings);

        string databaseName = Guid.NewGuid().ToString();
        ServiceCollection services = new();
        services.AddDbContext<RuvarrDbContext>(options => options.UseInMemoryDatabase(databaseName));
        services.AddSingleton<IDomainEventHandler<DownloadDiscardedEvent>>(_discardedEvents);
        _serviceProvider = services.BuildServiceProvider();

        _ffmpeg
            .DownloadAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<FfmpegProgressData>>(), Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                await using (AsyncServiceScope scope = _serviceProvider.CreateAsyncScope())
                {
                    RuvarrDbContext other = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
                    await _rematch(other);
                    await other.SaveChangesAsync(CancellationToken.None);
                }

                await File.WriteAllTextAsync(callInfo.ArgAt<string>(1), "downloaded", CancellationToken.None);
            });
    }

    public void Dispose()
    {
        _serviceProvider.Dispose();
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private sealed class DiscardedEventRecorder : IDomainEventHandler<DownloadDiscardedEvent>
    {
        public int Count { get; private set; }

        public Task Handle(DownloadDiscardedEvent @event, CancellationToken cancellationToken)
        {
            Count++;
            return Task.CompletedTask;
        }
    }

    private async Task<DownloadQueueItem> RunProcessorAsync()
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        DownloadQueueProcessor sut = new(
            _logger,
            dbContext, _ffmpeg, Substitute.For<IRuvStreamInspector>(), _settingsStore, _progressNotifier, _fileStore,
            new SonarrImporter(_sonarr, dbContext, new SonarrFolderCheckHealth(), NullLogger<SonarrImporter>.Instance),
            new RadarrImporter(_radarr, dbContext, new RadarrFolderCheckHealth(), NullLogger<RadarrImporter>.Instance),
            new ConfigurationBuilder().Build());

        await sut.Execute(_context, TestContext.Current.CancellationToken);

        return dbContext.ChangeTracker.Entries<DownloadQueueItem>().Select(e => e.Entity).SingleOrDefault()!;
    }

    private async Task<DownloadQueueItem?> ReadStoredItemAsync()
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        return await dbContext.Set<DownloadQueueItem>().AsNoTracking().SingleOrDefaultAsync(CancellationToken.None);
    }

    private void RematchDuringTheDownload(Action<RuvProgram> change) => _rematch = async dbContext =>
    {
        RuvProgram program = await dbContext.Set<RuvProgram>()
            .Include(x => x.Episodes)
                .ThenInclude(x => x.TvdbEpisodes)
            .SingleAsync(CancellationToken.None);
        change(program);
    };

    private async Task<string> SeedAsync(RuvProgram program)
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        dbContext.Set<RuvProgram>().Add(program);
        dbContext.Set<DownloadQueueItem>().Add(DownloadQueueItem.Create(program.Episodes[0]));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return program.Episodes[0].ToFilename(StreamFormat.Unknown);
    }

    private Task<string> SeedMatchedEpisodeAsync()
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).Build();
        program.TryAddEpisode("ep0001", new Uri("http://test.com/stream"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(TvdbSeriesId).Build());
        program.Episodes[0].Match(TvdbEpisodeId, 1, 1, SonarrStatuses.Missing(TvdbEpisodeId), MatchOrigin.Automatic);
        return SeedAsync(program);
    }

    private Task<string> SeedUnmatchedEpisodeAsync()
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).Build();
        program.TryAddEpisode("ep0001", new Uri("http://test.com/stream"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        return SeedAsync(program);
    }

    private Task<string> SeedMovieAsync()
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).WithMovieCandidate().Build();
        program.TryAddEpisode("mov0001", new Uri("http://test.com"), "Aleinn heima", "", DateTime.UtcNow, TimeSpan.FromMinutes(98));
        program.MatchTmdb(new TmdbMovieBuilder().WithId(TmdbId).WithName("Home Alone").WithYear(1990).Build());
        return SeedAsync(program);
    }

    private static void MatchTo(RuvEpisode episode, int tvdbId, SonarrEpisodeStatus status = SonarrEpisodeStatus.Missing) =>
        episode.Match(tvdbId, 1, 2, SonarrStatuses.Of(tvdbId, status), MatchOrigin.Manual);

    private void ArrangeSonarrAcceptsImport(string fileName)
    {
        ManualImportFile file = new(
            Path: Path.Join(_settings.ResolvedEpisodeDownloadDirectory, fileName),
            RelativePath: fileName,
            Name: fileName,
            Size: 1000,
            Series: null,
            SeasonNumber: 1,
            Episodes: [],
            Quality: new QualityContainer(new Quality(1, "HDTV-720p", "HDTV-720p", 720), new Revision(1, 1, false)),
            Languages: [new Language(1, "English")],
            QualityWeight: 1,
            CustomFormatScore: 0,
            IndexerFlags: 0,
            ReleaseType: "unknown",
            Id: 1);

        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new[] { SonarrSeriesBuilder.Build(SonarrSeriesId, TvdbSeriesId), SonarrSeriesBuilder.Build(NewSonarrSeriesId, NewTvdbSeriesId) });
        _sonarr.GetManualImportsAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(new[] { file });
        _sonarr.GetEpisodesAsync(SonarrSeriesId, Arg.Any<CancellationToken>())
            .Returns(new[]
            {
                new SonarrEpisode(Id: SonarrEpisodeId, SeriesId: SonarrSeriesId, TvdbId: TvdbEpisodeId, SeasonNumber: 1, EpisodeNumber: 1, HasFile: false, Monitored: true),
                new SonarrEpisode(Id: OtherSonarrEpisodeId, SeriesId: SonarrSeriesId, TvdbId: OtherTvdbEpisodeId, SeasonNumber: 1, EpisodeNumber: 2, HasFile: false, Monitored: true),
            });
        _sonarr.GetEpisodesAsync(NewSonarrSeriesId, Arg.Any<CancellationToken>())
            .Returns(new[]
            {
                new SonarrEpisode(Id: NewSeriesSonarrEpisodeId, SeriesId: NewSonarrSeriesId, TvdbId: NewSeriesTvdbEpisodeId, SeasonNumber: 1, EpisodeNumber: 2, HasFile: false, Monitored: true),
            });
        _sonarr.ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);
    }

    private void ArrangeRadarrAcceptsImport(string fileName)
    {
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new[] { new RadarrMovie(RadarrMovieId, TmdbId, HasFile: false, Monitored: true, IsAvailable: true) });
        using JsonDocument quality = JsonDocument.Parse("""{"quality":{"id":4,"name":"HDTV-720p"},"revision":{"version":1}}""");
        using JsonDocument languages = JsonDocument.Parse("""[{"id":1,"name":"English"}]""");
        _radarr.GetManualImportsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new[] { new RadarrManualImportFile(Path.Join(_settings.ResolvedMovieDownloadDirectory, fileName), quality.RootElement.Clone(), languages.RootElement.Clone()) });
        _radarr.ManualImportFilesAsync(Arg.Any<IEnumerable<RadarrManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);
    }

    [Fact]
    public async Task EpisodeMatchedToAnotherTvdbEpisode_IsImportedAsTheNewEpisode()
    {
        // Arrange
        string fileName = await SeedMatchedEpisodeAsync();
        ArrangeSonarrAcceptsImport(fileName);
        RematchDuringTheDownload(program => MatchTo(program.Episodes[0], OtherTvdbEpisodeId));

        // Act
        await RunProcessorAsync();

        // Assert
        await _sonarr.Received(1).ManualImportFilesAsync(
            Arg.Is<IEnumerable<ManualImportRequest>>(r => r.Single().SeriesId == SonarrSeriesId && r.Single().EpisodeIds.SequenceEqual(new[] { OtherSonarrEpisodeId })),
            Arg.Any<CancellationToken>());
        DownloadQueueItem stored = (await ReadStoredItemAsync())!;
        stored.Status.ShouldBe(DownloadQueueStatus.Complete);
        stored.ImportedEpisodes.ShouldHaveSingleItem().TvdbId.ShouldBe(OtherTvdbEpisodeId);
    }

    [Fact]
    public async Task ProgramMatchedToAnotherSeries_IsImportedIntoTheNewSeries()
    {
        // Arrange
        string fileName = await SeedMatchedEpisodeAsync();
        ArrangeSonarrAcceptsImport(fileName);
        RematchDuringTheDownload(program =>
        {
            program.MatchTvdb(new TvdbSeriesBuilder().WithId(NewTvdbSeriesId).Build());
            MatchTo(program.Episodes[0], NewSeriesTvdbEpisodeId);
        });

        // Act
        await RunProcessorAsync();

        // Assert
        await _sonarr.Received(1).ManualImportFilesAsync(
            Arg.Is<IEnumerable<ManualImportRequest>>(r => r.Single().SeriesId == NewSonarrSeriesId && r.Single().EpisodeIds.SequenceEqual(new[] { NewSeriesSonarrEpisodeId })),
            Arg.Any<CancellationToken>());
        (await ReadStoredItemAsync())!.ImportedEpisodes.ShouldHaveSingleItem().TvdbId.ShouldBe(NewSeriesTvdbEpisodeId);
    }

    [Fact]
    public async Task ProgramMatchedToAMovie_IsMovedToTheMovieDirectory_AndImportedIntoRadarr()
    {
        // Arrange
        string fileName = await SeedMatchedEpisodeAsync();
        ArrangeSonarrAcceptsImport(fileName);
        ArrangeRadarrAcceptsImport(fileName);
        RematchDuringTheDownload(program =>
            program.MatchTmdb(new TmdbMovieBuilder().WithId(TmdbId).WithName("Home Alone").WithYear(1990).Build()));

        // Act
        await RunProcessorAsync();

        // Assert
        File.Exists(Path.Join(_settings.ResolvedMovieDownloadDirectory, fileName)).ShouldBeTrue();
        File.Exists(Path.Join(_settings.ResolvedEpisodeDownloadDirectory, fileName)).ShouldBeFalse();
        await _radarr.Received(1).ManualImportFilesAsync(
            Arg.Is<IEnumerable<RadarrManualImportRequest>>(r => r.Single().MovieId == RadarrMovieId),
            Arg.Any<CancellationToken>());
        await _sonarr.DidNotReceive().ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>());
        (await ReadStoredItemAsync())!.Status.ShouldBe(DownloadQueueStatus.Complete);
    }

    [Fact]
    public async Task MovieProgramMatchedToASeries_IsMovedToTheEpisodeDirectory_AndImportedIntoSonarr()
    {
        // Arrange
        string fileName = await SeedMovieAsync();
        ArrangeSonarrAcceptsImport(fileName);
        ArrangeRadarrAcceptsImport(fileName);
        RematchDuringTheDownload(program =>
        {
            program.MatchTvdb(new TvdbSeriesBuilder().WithId(TvdbSeriesId).Build());
            MatchTo(program.Episodes[0], TvdbEpisodeId);
        });

        // Act
        await RunProcessorAsync();

        // Assert
        File.Exists(Path.Join(_settings.ResolvedEpisodeDownloadDirectory, fileName)).ShouldBeTrue();
        File.Exists(Path.Join(_settings.ResolvedMovieDownloadDirectory, fileName)).ShouldBeFalse();
        await _sonarr.Received(1).ManualImportFilesAsync(
            Arg.Is<IEnumerable<ManualImportRequest>>(r => r.Single().SeriesId == SonarrSeriesId && r.Single().EpisodeIds.SequenceEqual(new[] { SonarrEpisodeId })),
            Arg.Any<CancellationToken>());
        await _radarr.DidNotReceive().ManualImportFilesAsync(Arg.Any<IEnumerable<RadarrManualImportRequest>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NewTargetAlreadyInSonarr_IsDiscardedWithoutAnImport()
    {
        // Arrange
        string fileName = await SeedMatchedEpisodeAsync();
        ArrangeSonarrAcceptsImport(fileName);
        RematchDuringTheDownload(program => MatchTo(program.Episodes[0], OtherTvdbEpisodeId, SonarrEpisodeStatus.Downloaded));

        // Act
        await RunProcessorAsync();

        // Assert
        await _sonarr.DidNotReceive().ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>());
        File.Exists(DownloadFileStore.IncompletePath(_settings, fileName)).ShouldBeFalse();
        File.Exists(Path.Join(_settings.ResolvedEpisodeDownloadDirectory, fileName)).ShouldBeFalse();
        (await ReadStoredItemAsync()).ShouldBeNull();
        _discardedEvents.Count.ShouldBe(1);
        _progressNotifier.IsDownloading.ShouldBeFalse();
        _logger.Entries.ShouldContain(e => e.Level == LogLevel.Warning && e.Message.Contains("already", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MatchRemoved_MovesTheFileToTheEpisodeDirectory_AndFailsTheItem()
    {
        // Arrange
        string fileName = await SeedMatchedEpisodeAsync();
        ArrangeSonarrAcceptsImport(fileName);
        RematchDuringTheDownload(program => program.Episodes[0].Unmatch());

        // Act
        await RunProcessorAsync();

        // Assert
        File.Exists(Path.Join(_settings.ResolvedEpisodeDownloadDirectory, fileName)).ShouldBeTrue();
        _sonarr.ReceivedCalls().ShouldBeEmpty();
        DownloadQueueItem stored = (await ReadStoredItemAsync())!;
        stored.Status.ShouldBe(DownloadQueueStatus.Failed);
        stored.FailureReason.ShouldBe("The episode's match was removed during the download");
    }

    [Fact]
    public async Task ProgramDeleted_DeletesTheIncompleteFileAndRaisesDiscarded_WithoutThrowing()
    {
        // Arrange
        string fileName = await SeedMatchedEpisodeAsync();
        ArrangeSonarrAcceptsImport(fileName);
        _rematch = async dbContext =>
        {
            RuvProgram program = await dbContext.Set<RuvProgram>()
                .Include(x => x.Episodes)
                    .ThenInclude(x => x.DownloadQueueItems)
                .SingleAsync(CancellationToken.None);
            dbContext.Remove(program);
        };

        // Act
        await RunProcessorAsync();

        // Assert
        File.Exists(DownloadFileStore.IncompletePath(_settings, fileName)).ShouldBeFalse();
        File.Exists(Path.Join(_settings.ResolvedEpisodeDownloadDirectory, fileName)).ShouldBeFalse();
        _sonarr.ReceivedCalls().ShouldBeEmpty();
        _progressNotifier.IsDownloading.ShouldBeFalse();
        _discardedEvents.Count.ShouldBe(1);
    }

    [Fact]
    public async Task ProgramMatchedAgainToTheSameSeries_KeepsTheTrackedItemAndImportsAsBefore()
    {
        // Arrange
        string fileName = await SeedMatchedEpisodeAsync();
        ArrangeSonarrAcceptsImport(fileName);
        RematchDuringTheDownload(program => program.MatchTvdb(new TvdbSeriesBuilder().WithId(TvdbSeriesId).Build()));

        // Act
        DownloadQueueItem tracked = await RunProcessorAsync();

        // Assert
        tracked.Status.ShouldBe(DownloadQueueStatus.Complete);
        tracked.FileName.ShouldBe(fileName);
        await _sonarr.Received(1).ManualImportFilesAsync(
            Arg.Is<IEnumerable<ManualImportRequest>>(r => r.Single().EpisodeIds.SequenceEqual(new[] { SonarrEpisodeId })),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EpisodeNeverMatched_AndStillUnmatched_CompletesWithoutAnImport()
    {
        // Arrange
        await SeedUnmatchedEpisodeAsync();

        // Act
        await RunProcessorAsync();

        // Assert
        _sonarr.ReceivedCalls().ShouldBeEmpty();
        (await ReadStoredItemAsync())!.Status.ShouldBe(DownloadQueueStatus.Complete);
    }
}
