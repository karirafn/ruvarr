using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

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

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.DownloadQueueProcessorTests;

// The item stays Downloading until the importer returns, so a process that stops mid-import
// leaves an item the startup sweep (IncompleteDownloadCleanupService) recovers.
public sealed class ImportOrder : IDisposable
{
    private const int TvdbSeriesId = 5000;
    private const int TvdbEpisodeId = 5001;
    private const int SonarrSeriesId = 42;
    private const int SonarrEpisodeId = 201;
    private const int TmdbId = 771;
    private const int RadarrMovieId = 12;
    private const string MovieFileName = "Home.Alone.1990.WEB-DL-RUV.mp4";

    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly IRadarrClient _radarr = Substitute.For<IRadarrClient>();
    private readonly IFfmpegService _ffmpeg = Substitute.For<IFfmpegService>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly DownloadProgressNotifier _progressNotifier = new(
        Substitute.For<IDomainEventBroadcaster>(), TimeProvider.System);
    private readonly DownloadFileStore _fileStore = new(NullLogger<DownloadFileStore>.Instance);
    private readonly CompletedEventRecorder _completedEvents = new();
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ruvarr-io-{Guid.NewGuid()}");
    private readonly RuvarrSettings _settings;
    private readonly ServiceProvider _serviceProvider;

    public ImportOrder()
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
        services.AddSingleton<IDomainEventHandler<DownloadCompletedEvent>>(_completedEvents);
        _serviceProvider = services.BuildServiceProvider();

        _ffmpeg
            .DownloadAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<FfmpegProgressData>>(), Arg.Any<CancellationToken>())
            .Returns(callInfo => File.WriteAllTextAsync(callInfo.ArgAt<string>(1), "downloaded", CancellationToken.None));
    }

    public void Dispose()
    {
        _serviceProvider.Dispose();
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private sealed class CompletedEventRecorder : IDomainEventHandler<DownloadCompletedEvent>
    {
        public int Count { get; private set; }

        public Task Handle(DownloadCompletedEvent @event, CancellationToken cancellationToken)
        {
            Count++;
            return Task.CompletedTask;
        }
    }

    private async Task RunProcessorAsync()
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        DownloadQueueProcessor sut = new(
            NullLogger<DownloadQueueProcessor>.Instance,
            dbContext, _ffmpeg, Substitute.For<IRuvStreamInspector>(), _settingsStore, _progressNotifier, _fileStore,
            new SonarrImporter(_sonarr, dbContext, new SonarrFolderCheckHealth(), NullLogger<SonarrImporter>.Instance),
            new RadarrImporter(_radarr, dbContext, new RadarrFolderCheckHealth(), NullLogger<RadarrImporter>.Instance),
            new ConfigurationBuilder().Build());

        await sut.Execute(_context, TestContext.Current.CancellationToken);
    }

    private async Task RunStartupSweepAsync()
    {
        IncompleteDownloadCleanupService sweep = new(
            _serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            _fileStore,
            _settingsStore,
            NullLogger<IncompleteDownloadCleanupService>.Instance);

        await sweep.StartAsync(TestContext.Current.CancellationToken);
    }

    private async Task RunRetryJobAsync()
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        DownloadRetryJob job = new(NullLogger<DownloadRetryJob>.Instance, dbContext, _settingsStore);
        await job.Execute(_context, TestContext.Current.CancellationToken);
    }

    private async Task BackdateStoredItemAsync(Action<EntityEntry<DownloadQueueItem>> backdate)
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        DownloadQueueItem item = await dbContext.Set<DownloadQueueItem>().SingleAsync(TestContext.Current.CancellationToken);
        backdate(dbContext.Entry(item));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<DownloadQueueItem> ReadStoredItemAsync()
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        return await dbContext.Set<DownloadQueueItem>().AsNoTracking().SingleAsync(CancellationToken.None);
    }

    private async Task SeedAsync(RuvProgram program)
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        dbContext.Set<RuvProgram>().Add(program);
        dbContext.Set<DownloadQueueItem>().Add(DownloadQueueItem.Create(program.Episodes[0]));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<string> SeedMatchedEpisodeAsync()
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).Build();
        program.TryAddEpisode("ep0001", new Uri("http://test.com/stream"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(TvdbSeriesId).Build());
        RuvEpisode episode = program.Episodes[0];
        episode.Match(tvdbId: TvdbEpisodeId, season: 1, episode: 1, sonarrStatuses: SonarrStatuses.Missing(TvdbEpisodeId), origin: MatchOrigin.Automatic);
        await SeedAsync(program);
        return DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, episode.ToFilename(StreamFormat.Unknown));
    }

    // An earlier attempt recorded the file name, then a shutdown returned the item to Pending.
    private async Task RecordStoredFileNameAsync()
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        DownloadQueueItem item = await dbContext.Set<DownloadQueueItem>()
            .Include(x => x.Episode).ThenInclude(x => x.Program)
            .Include(x => x.Episode).ThenInclude(x => x.TvdbEpisodes)
            .SingleAsync(TestContext.Current.CancellationToken);
        item.MarkDownloading();
        item.MarkInterrupted();
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task SeedUnmatchedEpisodeAsync()
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(2).Build();
        program.TryAddEpisode("ep0002", new Uri("http://test.com/stream"), "Episode 2", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        await SeedAsync(program);
    }

    private async Task<string> SeedMovieAsync()
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(3).WithMovieCandidate().Build();
        program.TryAddEpisode("mov0001", new Uri("http://test.com"), "Aleinn heima", "", DateTime.UtcNow, TimeSpan.FromMinutes(98));
        program.MatchTmdb(new TmdbMovieBuilder().WithId(TmdbId).WithName("Home Alone").WithYear(1990).Build());
        await SeedAsync(program);
        return Path.Join(_settings.ResolvedMovieDownloadDirectory, MovieFileName);
    }

    private void ArrangeSonarrScan(string completedPath)
    {
        ManualImportFile file = new(
            Path: completedPath,
            RelativePath: Path.GetFileName(completedPath),
            Name: Path.GetFileName(completedPath),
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
            .Returns(new[] { SonarrSeriesBuilder.Build(SonarrSeriesId, TvdbSeriesId) });
        _sonarr.GetManualImportsAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(new[] { file });
        _sonarr.GetEpisodesAsync(SonarrSeriesId, Arg.Any<CancellationToken>())
            .Returns(new[] { new SonarrEpisode(Id: SonarrEpisodeId, SeriesId: SonarrSeriesId, TvdbId: TvdbEpisodeId, SeasonNumber: 1, EpisodeNumber: 1, HasFile: false, Monitored: true) });
    }

    private void ArrangeSonarrAcceptsImport(string completedPath)
    {
        ArrangeSonarrScan(completedPath);
        _sonarr.ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);
    }

    private void ArrangeRadarrScan(string completedPath)
    {
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new[] { new RadarrMovie(RadarrMovieId, TmdbId, HasFile: false, Monitored: true, IsAvailable: true) });
        using JsonDocument quality = JsonDocument.Parse("""{"quality":{"id":4,"name":"HDTV-720p"},"revision":{"version":1}}""");
        using JsonDocument languages = JsonDocument.Parse("""[{"id":1,"name":"English"}]""");
        _radarr.GetManualImportsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new[] { new RadarrManualImportFile(completedPath, quality.RootElement.Clone(), languages.RootElement.Clone()) });
    }

    private void ArrangeRadarrAcceptsImport(string completedPath)
    {
        ArrangeRadarrScan(completedPath);
        _radarr.ManualImportFilesAsync(Arg.Any<IEnumerable<RadarrManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);
    }

    [Fact]
    public async Task WhileSonarrImportRuns_StoredItemIsDownloading()
    {
        // Arrange
        string completedPath = await SeedMatchedEpisodeAsync();
        ArrangeSonarrScan(completedPath);
        DownloadQueueStatus? statusDuringImport = null;
        _sonarr.ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                statusDuringImport = (await ReadStoredItemAsync()).Status;
                return RuvarrResult.Success;
            });

        // Act
        await RunProcessorAsync();

        // Assert
        statusDuringImport.ShouldBe(DownloadQueueStatus.Downloading);
    }

    [Fact]
    public async Task WhileRadarrImportRuns_StoredItemIsDownloading()
    {
        // Arrange
        string completedPath = await SeedMovieAsync();
        ArrangeRadarrScan(completedPath);
        DownloadQueueStatus? statusDuringImport = null;
        _radarr.ManualImportFilesAsync(Arg.Any<IEnumerable<RadarrManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                statusDuringImport = (await ReadStoredItemAsync()).Status;
                return RuvarrResult.Success;
            });

        // Act
        await RunProcessorAsync();

        // Assert
        statusDuringImport.ShouldBe(DownloadQueueStatus.Downloading);
    }

    [Fact]
    public async Task WhenSonarrImportIsRequested_ItemIsSavedComplete_WithDownloadedSet()
    {
        // Arrange
        string completedPath = await SeedMatchedEpisodeAsync();
        ArrangeSonarrAcceptsImport(completedPath);

        // Act
        await RunProcessorAsync();

        // Assert
        DownloadQueueItem stored = await ReadStoredItemAsync();
        stored.Status.ShouldBe(DownloadQueueStatus.Complete);
        stored.Downloaded.ShouldNotBeNull();
        stored.AwaitingImportSince.ShouldNotBeNull();
        _completedEvents.Count.ShouldBe(1);
    }

    [Fact]
    public async Task WhenRadarrImportIsRequested_ItemIsSavedComplete_WithDownloadedSet()
    {
        // Arrange
        string completedPath = await SeedMovieAsync();
        ArrangeRadarrAcceptsImport(completedPath);

        // Act
        await RunProcessorAsync();

        // Assert
        DownloadQueueItem stored = await ReadStoredItemAsync();
        stored.Status.ShouldBe(DownloadQueueStatus.Complete);
        stored.Downloaded.ShouldNotBeNull();
        stored.AwaitingImportSince.ShouldNotBeNull();
        _completedEvents.Count.ShouldBe(1);
    }

    [Fact]
    public async Task WhenEpisodeHasNoTvdbMatch_ImportIsSkipped_AndItemIsSavedComplete()
    {
        // Arrange
        await SeedUnmatchedEpisodeAsync();

        // Act
        await RunProcessorAsync();

        // Assert
        DownloadQueueItem stored = await ReadStoredItemAsync();
        stored.Status.ShouldBe(DownloadQueueStatus.Complete);
        stored.Downloaded.ShouldNotBeNull();
        stored.AwaitingImportSince.ShouldBeNull();
        _sonarr.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenRadarrDoesNotHoldTheMovie_ImportIsSkipped_AndItemIsSavedComplete()
    {
        // Arrange
        await SeedMovieAsync();
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(Array.Empty<RadarrMovie>());

        // Act
        await RunProcessorAsync();

        // Assert
        DownloadQueueItem stored = await ReadStoredItemAsync();
        stored.Status.ShouldBe(DownloadQueueStatus.Complete);
        stored.Downloaded.ShouldNotBeNull();
        stored.AwaitingImportSince.ShouldBeNull();
        await _radarr.DidNotReceive().ManualImportFilesAsync(Arg.Any<IEnumerable<RadarrManualImportRequest>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhenSonarrImportFails_ItemStaysFailed_WithoutDownloaded_AndNoCompletedEvent()
    {
        // Arrange
        string completedPath = await SeedMatchedEpisodeAsync();
        ArrangeSonarrScan(completedPath);
        _sonarr.ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("Sonarr unreachable"));

        // Act
        await RunProcessorAsync();

        // Assert
        DownloadQueueItem stored = await ReadStoredItemAsync();
        stored.Status.ShouldBe(DownloadQueueStatus.Failed);
        stored.Downloaded.ShouldBeNull();
        _completedEvents.Count.ShouldBe(0);
    }

    [Fact]
    public async Task WhenRadarrImportFails_ItemStaysFailed_WithoutDownloaded_AndNoCompletedEvent()
    {
        // Arrange
        string completedPath = await SeedMovieAsync();
        ArrangeRadarrScan(completedPath);
        _radarr.ManualImportFilesAsync(Arg.Any<IEnumerable<RadarrManualImportRequest>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("Radarr unreachable"));

        // Act
        await RunProcessorAsync();

        // Assert
        DownloadQueueItem stored = await ReadStoredItemAsync();
        stored.Status.ShouldBe(DownloadQueueStatus.Failed);
        stored.Downloaded.ShouldBeNull();
        _completedEvents.Count.ShouldBe(0);
    }

    [Fact]
    public async Task WhenSonarrImportIsCancelled_CancellationPropagates_AndStoredItemIsDownloading()
    {
        // Arrange
        string completedPath = await SeedMatchedEpisodeAsync();
        ArrangeSonarrScan(completedPath);
        _sonarr.ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException("Scheduler shutting down"));

        // Act
        await Should.ThrowAsync<OperationCanceledException>(RunProcessorAsync);

        // Assert
        (await ReadStoredItemAsync()).Status.ShouldBe(DownloadQueueStatus.Downloading);
    }

    [Fact]
    public async Task WhenRadarrImportIsCancelled_CancellationPropagates_AndStoredItemIsDownloading()
    {
        // Arrange
        string completedPath = await SeedMovieAsync();
        ArrangeRadarrScan(completedPath);
        _radarr.ManualImportFilesAsync(Arg.Any<IEnumerable<RadarrManualImportRequest>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException("Scheduler shutting down"));

        // Act
        await Should.ThrowAsync<OperationCanceledException>(RunProcessorAsync);

        // Assert
        (await ReadStoredItemAsync()).Status.ShouldBe(DownloadQueueStatus.Downloading);
    }

    [Fact]
    public async Task EpisodeInterruptedDuringImport_IsImportedFromTheCompletedFile_AfterTheStartupSweep()
    {
        // Arrange: the first run is interrupted while Sonarr imports.
        string completedPath = await SeedMatchedEpisodeAsync();
        ArrangeSonarrScan(completedPath);
        _sonarr.ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException("Scheduler shutting down"));
        await Should.ThrowAsync<OperationCanceledException>(RunProcessorAsync);
        (await ReadStoredItemAsync()).Status.ShouldBe(DownloadQueueStatus.Downloading);

        await RunStartupSweepAsync();
        (await ReadStoredItemAsync()).Status.ShouldBe(DownloadQueueStatus.Pending);

        _ffmpeg.ClearReceivedCalls();
        _sonarr.ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);

        // Act
        await RunProcessorAsync();

        // Assert
        await _ffmpeg.DidNotReceive().DownloadAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<FfmpegProgressData>>(), Arg.Any<CancellationToken>());
        await _sonarr.Received().ManualImportFilesAsync(
            Arg.Is<IEnumerable<ManualImportRequest>>(r => r.Single().Path == completedPath),
            Arg.Any<CancellationToken>());
        (await ReadStoredItemAsync()).Status.ShouldBe(DownloadQueueStatus.Complete);
    }

    [Fact]
    public async Task MovieInterruptedDuringImport_IsImportedFromTheCompletedFile_AfterTheStartupSweep()
    {
        // Arrange: the first run is interrupted while Radarr imports.
        string completedPath = await SeedMovieAsync();
        ArrangeRadarrScan(completedPath);
        _radarr.ManualImportFilesAsync(Arg.Any<IEnumerable<RadarrManualImportRequest>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException("Scheduler shutting down"));
        await Should.ThrowAsync<OperationCanceledException>(RunProcessorAsync);
        (await ReadStoredItemAsync()).Status.ShouldBe(DownloadQueueStatus.Downloading);

        await RunStartupSweepAsync();
        (await ReadStoredItemAsync()).Status.ShouldBe(DownloadQueueStatus.Pending);

        _ffmpeg.ClearReceivedCalls();
        _radarr.ManualImportFilesAsync(Arg.Any<IEnumerable<RadarrManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);

        // Act
        await RunProcessorAsync();

        // Assert
        await _ffmpeg.DidNotReceive().DownloadAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<FfmpegProgressData>>(), Arg.Any<CancellationToken>());
        await _radarr.Received().ManualImportFilesAsync(
            Arg.Is<IEnumerable<RadarrManualImportRequest>>(r => r.Single().Path == completedPath),
            Arg.Any<CancellationToken>());
        (await ReadStoredItemAsync()).Status.ShouldBe(DownloadQueueStatus.Complete);
    }

    [Fact]
    public async Task DownloadProgressIsCompleted_BeforeTheImportStarts()
    {
        // Arrange
        string completedPath = await SeedMatchedEpisodeAsync();
        ArrangeSonarrScan(completedPath);
        bool? downloadingDuringImport = null;
        int? completedCountDuringImport = null;
        _sonarr.ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                downloadingDuringImport = _progressNotifier.IsDownloading;
                completedCountDuringImport = _progressNotifier.CompletedLast7Days;
                return RuvarrResult.Success;
            });

        // Act
        await RunProcessorAsync();

        // Assert
        downloadingDuringImport.ShouldBe(false);
        completedCountDuringImport.ShouldBe(1);
    }

    [Fact]
    public async Task DownloadProgressIsCompleted_BeforeTheImportOfAReusedFileStarts()
    {
        // Arrange
        string completedPath = await SeedMatchedEpisodeAsync();
        Directory.CreateDirectory(Path.GetDirectoryName(completedPath)!);
        await File.WriteAllTextAsync(completedPath, "whole", TestContext.Current.CancellationToken);
        await RecordStoredFileNameAsync();
        ArrangeSonarrScan(completedPath);
        int? completedCountDuringImport = null;
        _sonarr.ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                completedCountDuringImport = _progressNotifier.CompletedLast7Days;
                return RuvarrResult.Success;
            });

        // Act
        await RunProcessorAsync();

        // Assert
        completedCountDuringImport.ShouldBe(1);
    }

    [Fact]
    public async Task DownloadIsFinishing_WhileTheImportRuns()
    {
        // Arrange
        string completedPath = await SeedMatchedEpisodeAsync();
        ArrangeSonarrScan(completedPath);
        bool? finishingDuringImport = null;
        _sonarr.ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                finishingDuringImport = _progressNotifier.IsFinishing;
                return RuvarrResult.Success;
            });

        // Act
        await RunProcessorAsync();

        // Assert
        finishingDuringImport.ShouldBe(true);
    }

    [Fact]
    public async Task DownloadIsFinishing_WhileTheImportOfAReusedFileRuns()
    {
        // Arrange
        string completedPath = await SeedMatchedEpisodeAsync();
        Directory.CreateDirectory(Path.GetDirectoryName(completedPath)!);
        await File.WriteAllTextAsync(completedPath, "whole", TestContext.Current.CancellationToken);
        await RecordStoredFileNameAsync();
        ArrangeSonarrScan(completedPath);
        bool? finishingDuringImport = null;
        _sonarr.ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                finishingDuringImport = _progressNotifier.IsFinishing;
                return RuvarrResult.Success;
            });

        // Act
        await RunProcessorAsync();

        // Assert
        finishingDuringImport.ShouldBe(true);
    }

    [Fact]
    public async Task EpisodeSonarrDidNotImport_IsImportedFromTheLeftoverFile_WhenItsRetryIsDue()
    {
        // Arrange: Sonarr accepts the command but leaves the file in the completed directory.
        string completedPath = await SeedMatchedEpisodeAsync();
        ArrangeSonarrAcceptsImport(completedPath);
        await RunProcessorAsync();

        await BackdateStoredItemAsync(e => e.Property(x => x.AwaitingImportSince).CurrentValue = DateTime.UtcNow.AddMinutes(-31));
        await RunRetryJobAsync();
        (await ReadStoredItemAsync()).FailureReason.ShouldBe("Sonarr did not import the file");

        await BackdateStoredItemAsync(e => e.Property(x => x.NextRetryAt).CurrentValue = DateTime.UtcNow.AddMinutes(-1));
        await RunRetryJobAsync();
        (await ReadStoredItemAsync()).Status.ShouldBe(DownloadQueueStatus.Pending);

        _ffmpeg.ClearReceivedCalls();
        _sonarr.ClearReceivedCalls();

        // Act
        await RunProcessorAsync();

        // Assert
        await _ffmpeg.DidNotReceive().DownloadAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<FfmpegProgressData>>(), Arg.Any<CancellationToken>());
        await _sonarr.Received(1).ManualImportFilesAsync(
            Arg.Is<IEnumerable<ManualImportRequest>>(r => r.Single().Path == completedPath),
            Arg.Any<CancellationToken>());
        (await ReadStoredItemAsync()).Status.ShouldBe(DownloadQueueStatus.Complete);
    }
}
