using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Notifiers;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Infrastructure.Radarr;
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

/// <summary>
/// Tests for the file-reuse branch: when a retry finds the completed file already on disk,
/// the processor skips ffmpeg download + trim + move and proceeds straight to Sonarr import.
/// Covers the three edge cases from the acceptance criteria.
/// </summary>
public sealed class FileReuse : IDisposable
{
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly IFfmpegService _ffmpeg = Substitute.For<IFfmpegService>();
    private readonly IRuvStreamInspector _streamInspector = Substitute.For<IRuvStreamInspector>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly DownloadProgressNotifier _progressNotifier = new(
        Substitute.For<IDomainEventBroadcaster>(), TimeProvider.System);
    private readonly DownloadFileStore _fileStore;
    private readonly string _tempRoot;
    private readonly RuvarrSettings _settings;

    public FileReuse()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ruvarr-fr-{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempRoot);

        _settings = new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr",
            SonarrApiKey: "key",
            EpisodeDownloadDirectory: "episodes")
        {
            DownloadsRoot = _tempRoot
        };

        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settingsStore.Current.Returns(_settings);
        _streamInspector.ReadStreamFormatAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .Returns(StreamFormat.Unknown);

        _fileStore = new DownloadFileStore(NullLogger<DownloadFileStore>.Instance);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options,
        _serviceProvider);

    private DownloadQueueProcessor CreateJob(RuvarrDbContext dbContext) => new(
        NullLogger<DownloadQueueProcessor>.Instance,
        dbContext, _ffmpeg, _streamInspector, _settingsStore, _progressNotifier, _fileStore,
        new SonarrImporter(_sonarr, dbContext, new SonarrFolderCheckHealth(), NullLogger<SonarrImporter>.Instance),
        new RadarrImporter(Substitute.For<IRadarrClient>(), dbContext, new RadarrFolderCheckHealth(), NullLogger<RadarrImporter>.Instance),
        new ConfigurationBuilder().Build());

    private static async Task<DownloadQueueItem> SeedPendingItemAsync(RuvarrDbContext dbContext)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).Build();
        program.TryAddEpisode("ep0001", new Uri("http://test.com/stream"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        DownloadQueueItem item = DownloadQueueItem.Create(program.Episodes[0]);
        dbContext.Set<DownloadQueueItem>().Add(item);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        return item;
    }

    // An earlier attempt recorded the name, then a shutdown returned the item to Pending.
    private static async Task<string> RecordFileNameAsync(DownloadQueueItem item, RuvarrDbContext dbContext)
    {
        item.MarkDownloading();
        item.MarkInterrupted();
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return item.FileName!;
    }

    // Edge case 2: failed AFTER successful download+move but during import.
    // Completed file is present → reuse: skip ffmpeg, proceed to Sonarr import path.
    [Fact]
    public async Task WhenCompletedFileAlreadyExists_SkipsFfmpegDownload_AndProceedsToSonarrImport()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedPendingItemAsync(dbContext);

        string expectedFileName = await RecordFileNameAsync(item, dbContext);
        string completedDir = _settings.ResolvedEpisodeDownloadDirectory;
        Directory.CreateDirectory(completedDir);
        string completedPath = DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, expectedFileName);
        await File.WriteAllTextAsync(completedPath, "existing-episode-data", TestContext.Current.CancellationToken);

        // Sonarr returns no series or scan results — Sonarr import will early-exit gracefully
        // (no TVDB episodes matched, so import is skipped by the existing early-return guard)
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Ruvarr.Infrastructure.Sonarr.Models.Series>>([]));
        _sonarr.GetManualImportsAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<Ruvarr.Infrastructure.Sonarr.Models.ManualImportFile>());


        DownloadQueueProcessor sut = CreateJob(dbContext);

        // Act
        await sut.Execute(_context, TestContext.Current.CancellationToken);

        // Assert: ffmpeg download was NOT called
        await _ffmpeg.DidNotReceive().DownloadAsync(
            Arg.Any<Uri>(),
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<IProgress<FfmpegProgressData>>(),
            Arg.Any<CancellationToken>());

        item.Status.ShouldBe(DownloadQueueStatus.Complete);
    }

    // Edge case 1: failed BEFORE download finished → completed file absent → fresh download.
    [Fact]
    public async Task WhenCompletedFileAbsent_PerformsFreshDownload()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        await SeedPendingItemAsync(dbContext);

        // No completed file exists — completed directory is empty / doesn't exist.
        bool ffmpegCalled = false;
        _ffmpeg
            .DownloadAsync(
                Arg.Any<Uri>(),
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<IProgress<FfmpegProgressData>>(),
                Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                ffmpegCalled = true;
                string targetPath = callInfo.ArgAt<string>(1);
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                await File.WriteAllTextAsync(targetPath, "downloaded-content", CancellationToken.None);
            });

        DownloadQueueProcessor sut = CreateJob(dbContext);

        // Act
        await sut.Execute(_context, TestContext.Current.CancellationToken);

        // Assert: a fresh download was attempted
        ffmpegCalled.ShouldBeTrue();
    }

    // Edge case 3: failed and file manually deleted → completed file absent → fresh download.
    [Fact]
    public async Task WhenCompletedFileWasManuallyDeleted_PerformsFreshDownload()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedPendingItemAsync(dbContext);

        // Create the completed directory but do NOT write the file — simulates manual deletion.
        string completedDir = _settings.ResolvedEpisodeDownloadDirectory;
        Directory.CreateDirectory(completedDir);

        bool ffmpegCalled = false;
        _ffmpeg
            .DownloadAsync(
                Arg.Any<Uri>(),
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<IProgress<FfmpegProgressData>>(),
                Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                ffmpegCalled = true;
                string targetPath = callInfo.ArgAt<string>(1);
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                await File.WriteAllTextAsync(targetPath, "downloaded-content", CancellationToken.None);
            });

        DownloadQueueProcessor sut = CreateJob(dbContext);

        // Act
        await sut.Execute(_context, TestContext.Current.CancellationToken);

        // Assert: a fresh download was performed (file was absent even though dir existed)
        ffmpegCalled.ShouldBeTrue();
        item.Status.ShouldBe(DownloadQueueStatus.Complete);
    }

    // Primary scenario: failed during Sonarr import, completed file already on disk.
    // Retry reuses the file and re-attempts the import — ffmpeg must NOT run.
    [Fact]
    public async Task WhenCompletedFileExists_AndEpisodeIsTvdbMatched_ReusesFile_AndInvokesManualImport()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedMatchedEpisodeAsync(dbContext);

        // Pre-create the completed file so the reuse branch is taken.
        string fileName = await RecordFileNameAsync(item, dbContext);
        string completedDir = _settings.ResolvedEpisodeDownloadDirectory;
        Directory.CreateDirectory(completedDir);
        string completedPath = DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, fileName);
        await File.WriteAllTextAsync(completedPath, "existing-episode-data", TestContext.Current.CancellationToken);

        // Sonarr scan returns the file at the completed path (file already matches by name).
        ManualImportFile scanFile = CreateManualImportFile(seriesId: 42, episodeIds: [], fileName: fileName);
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(Array.Empty<Series>());
        _sonarr.GetManualImportsAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(new[] { scanFile });
        _sonarr.GetEpisodesAsync(42, Arg.Any<CancellationToken>())
            .Returns(new[]
            {
                new SonarrEpisode(Id: 201, SeriesId: 42, TvdbId: 5001, SeasonNumber: 1, EpisodeNumber: 1, HasFile: false, Monitored: true),
            });
        _sonarr.ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);

        DownloadQueueProcessor sut = CreateJob(dbContext);

        // Act
        await sut.Execute(_context, TestContext.Current.CancellationToken);

        // Assert: ffmpeg was NOT called — file was reused from disk
        await _ffmpeg.DidNotReceive().DownloadAsync(
            Arg.Any<Uri>(),
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<IProgress<FfmpegProgressData>>(),
            Arg.Any<CancellationToken>());

        // Assert: Sonarr manual import was called with the completed file path
        await _sonarr.Received(1).ManualImportFilesAsync(
            Arg.Is<IEnumerable<ManualImportRequest>>(reqs =>
                reqs.First().Path == completedPath),
            Arg.Any<CancellationToken>());

        item.Status.ShouldBe(DownloadQueueStatus.Complete);
    }

    private async Task AssertNoDownloadAsync()
    {
        await _ffmpeg.DidNotReceive().DownloadAsync(
            Arg.Any<Uri>(),
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<IProgress<FfmpegProgressData>>(),
            Arg.Any<CancellationToken>());
        await _streamInspector.DidNotReceive().ReadStreamDurationAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>());
        await _streamInspector.DidNotReceive().ReadStreamFormatAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>());
    }

    private void ArrangeFfmpegWritesTheFile() =>
        _ffmpeg
            .DownloadAsync(
                Arg.Any<Uri>(),
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<IProgress<FfmpegProgressData>>(),
                Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                string targetPath = callInfo.ArgAt<string>(1);
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                await File.WriteAllTextAsync(targetPath, "downloaded-content", CancellationToken.None);
            });

    [Fact]
    public async Task WhileDownloading_TheTotalSizeComesFromTheStreamDuration()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedPendingItemAsync(dbContext);
        _streamInspector.ReadStreamDurationAsync(item.Episode.Uri, Arg.Any<CancellationToken>()).Returns(100.0);
        long? totalSize = null;
        _ffmpeg
            .DownloadAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<FfmpegProgressData>>(), Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                string targetPath = callInfo.ArgAt<string>(1);
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                await File.WriteAllTextAsync(targetPath, "downloaded-content", CancellationToken.None);
                callInfo.ArgAt<IProgress<FfmpegProgressData>>(3).Report(new FfmpegProgressData(50_000_000, TimeSpan.FromSeconds(25)));

                // Progress<T> delivers on another thread, so the download stays open until the report has landed.
                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
                while (_progressNotifier.BytesDownloaded == 0)
                {
                    await Task.Delay(10, timeout.Token);
                }

                totalSize = _progressNotifier.TotalSize;
            });

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        totalSize.ShouldBe(200_000_000L);
    }

    [Fact]
    public async Task WhenANewNameIsBuilt_TagsItWithTheStreamFormat_AndDownloadsToIt()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedPendingItemAsync(dbContext);
        _streamInspector.ReadStreamFormatAsync(item.Episode.Uri, Arg.Any<CancellationToken>())
            .Returns(StreamFormat.FromVariant((1920, 1080), "avc1.640028,mp4a.40.2"));
        ArrangeFfmpegWritesTheFile();

        DownloadQueueProcessor sut = CreateJob(dbContext);

        // Act
        await sut.Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        item.FileName.ShouldNotBeNull().ShouldEndWith(".Episode.1.1080p.WEB-DL.H.264-RUV.mp4");
        await _ffmpeg.Received(1).DownloadAsync(
            Arg.Any<Uri>(),
            Arg.Is<string>(path => Path.GetFileName(path) == item.FileName),
            Arg.Any<string>(),
            Arg.Any<IProgress<FfmpegProgressData>>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhenTheFormatIsUnknown_NamesTheFileWithTheSourceOnly_AndDownloads()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedPendingItemAsync(dbContext);
        _streamInspector.ReadStreamFormatAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .Returns(StreamFormat.Unknown);
        ArrangeFfmpegWritesTheFile();

        DownloadQueueProcessor sut = CreateJob(dbContext);

        // Act
        await sut.Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        item.FileName.ShouldNotBeNull().ShouldEndWith(".Episode.1.WEB-DL-RUV.mp4");
        item.Status.ShouldBe(DownloadQueueStatus.Complete);
    }

    [Fact]
    public async Task WhenCancelledWhileReadingTheFormat_PropagatesAndLeavesTheStoredItemPending()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        await SeedPendingItemAsync(dbContext);
        _streamInspector.ReadStreamFormatAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException("Scheduler shutting down"));

        DownloadQueueProcessor sut = CreateJob(dbContext);

        // Act
        Func<Task> act = async () => await sut.Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        await Should.ThrowAsync<OperationCanceledException>(act);
        dbContext.ChangeTracker.Clear();
        DownloadQueueItem stored = await dbContext.Set<DownloadQueueItem>()
            .AsNoTracking()
            .SingleAsync(TestContext.Current.CancellationToken);
        stored.Status.ShouldBe(DownloadQueueStatus.Pending);
        await AssertFfmpegNotCalledAsync();
    }

    private async Task AssertFfmpegNotCalledAsync() =>
        await _ffmpeg.DidNotReceive().DownloadAsync(
            Arg.Any<Uri>(),
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<IProgress<FfmpegProgressData>>(),
            Arg.Any<CancellationToken>());

    [Fact]
    public async Task WhenAnUntaggedRecordedFileIsInTheCompletedDirectory_KeepsItsName_AndDoesNotReadTheFormat()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedPendingItemAsync(dbContext);
        // A row written before names carried quality tags: only an earlier version could record such a name.
        const string untagged = "Test.Program.Episode.1-RUV.mp4";
        dbContext.Entry(item).Property(x => x.FileName).CurrentValue = untagged;
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        Directory.CreateDirectory(_settings.ResolvedEpisodeDownloadDirectory);
        await File.WriteAllTextAsync(
            DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, untagged),
            "existing-episode-data",
            TestContext.Current.CancellationToken);
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<Series>());

        DownloadQueueProcessor sut = CreateJob(dbContext);

        // Act
        await sut.Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        item.FileName.ShouldBe(untagged);
        item.Status.ShouldBe(DownloadQueueStatus.Complete);
        await AssertNoDownloadAsync();
    }

    [Fact]
    public async Task WhenEpisodeWasRematched_KeepsRecordedFileName_AndReusesItsFile()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedPendingItemAsync(dbContext);
        item.MarkDownloading();
        string recorded = item.FileName!;
        item.MarkFailed("import failed");
        item.RetryNow();
        item.Episode.Program.MatchTvdb(new TvdbSeriesBuilder().WithId(5000).WithName("Another Show").Build());
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        item.Episode.ToFilename(StreamFormat.Unknown).ShouldNotBe(recorded);

        Directory.CreateDirectory(_settings.ResolvedEpisodeDownloadDirectory);
        await File.WriteAllTextAsync(
            DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, recorded),
            "existing-episode-data",
            TestContext.Current.CancellationToken);
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<Series>());

        DownloadQueueProcessor sut = CreateJob(dbContext);

        // Act
        await sut.Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        item.FileName.ShouldBe(recorded);
        item.Status.ShouldBe(DownloadQueueStatus.Complete);
        await AssertNoDownloadAsync();
    }

    [Fact]
    public async Task WhenRecordedFileIsGone_RebuildsFileName_AndDownloads()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedPendingItemAsync(dbContext);
        item.MarkDownloading();
        string recorded = item.FileName!;
        item.MarkFailed("import failed");
        item.RetryNow();
        item.Episode.Program.MatchTvdb(new TvdbSeriesBuilder().WithId(5000).WithName("Another Show").Build());
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        _ffmpeg
            .DownloadAsync(
                Arg.Any<Uri>(),
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<IProgress<FfmpegProgressData>>(),
                Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                string targetPath = callInfo.ArgAt<string>(1);
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                await File.WriteAllTextAsync(targetPath, "downloaded-content", CancellationToken.None);
            });

        DownloadQueueProcessor sut = CreateJob(dbContext);

        // Act
        await sut.Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        item.FileName.ShouldBe(item.Episode.ToFilename(StreamFormat.Unknown));
        item.FileName.ShouldNotBe(recorded);
        await _ffmpeg.Received(1).DownloadAsync(
            Arg.Any<Uri>(),
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<IProgress<FfmpegProgressData>>(),
            Arg.Any<CancellationToken>());
    }

    private static async Task<DownloadQueueItem> SeedMatchedEpisodeAsync(RuvarrDbContext dbContext)
    {
        TvdbSeries series = new TvdbSeriesBuilder().WithId(5000).Build();
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).Build();
        program.TryAddEpisode("ep0001", new Uri("http://test.com/stream"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.MatchTvdb(series);
        RuvEpisode episode = program.Episodes[0];
        episode.Match(tvdbId: 5001, season: 1, episode: 1, sonarrStatuses: SonarrStatuses.Missing(5001), origin: MatchOrigin.Automatic);
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        DownloadQueueItem item = DownloadQueueItem.Create(episode);
        dbContext.Set<DownloadQueueItem>().Add(item);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        return item;
    }

    private ManualImportFile CreateManualImportFile(int seriesId, IReadOnlyList<int> episodeIds, string fileName)
    {
        Series series = new(
            Title: "Test Series",
            SortTitle: "test series",
            Status: "continuing",
            Ended: false,
            Overview: "",
            Airtime: new TimeOnly(20, 0),
            Originallanguage: new Originallanguage(1, "English"),
            Year: 2024,
            Path: "/tv/test",
            QualityProfileId: 1,
            SeasonFolder: true,
            Monitored: true,
            MonitorNewItems: "all",
            UseScheneNumbering: false,
            Runtime: 30,
            TvdbId: 5000,
            TvRageId: 0,
            TvMazeId: 0,
            TmdbId: 0,
            SeriesType: "standard",
            CleanTitle: "testseries",
            ImdbId: "",
            TitleSlug: "test-series",
            Certification: "",
            FirstAired: DateTime.UtcNow,
            LastAired: DateTime.UtcNow,
            Added: DateTime.UtcNow,
            Images: [],
            Seasons: [],
            Genres: [],
            Ratings: new Ratings(0, 0),
            LanguageProfileId: 1,
            Id: seriesId);

        IReadOnlyList<ManualImportEpisode> episodes = episodeIds
            .Select(id => new ManualImportEpisode(
                SeriesId: seriesId,
                TvdbId: 5001,
                EpisodeFileId: 0,
                SeasonNumber: 1,
                EpisodeNumber: 1,
                Title: "Episode 1",
                Airdate: DateOnly.FromDateTime(DateTime.UtcNow),
                AirDateUtc: DateTime.UtcNow,
                LastSearchTime: DateTime.UtcNow,
                Runtime: 30,
                HasFile: false,
                Monitored: true,
                UnverifiedSceneNumbering: false,
                Id: id))
            .ToList();

        return new ManualImportFile(
            Path: Path.Join(_settings.ResolvedEpisodeDownloadDirectory, fileName),
            RelativePath: fileName,
            Name: fileName,
            Size: 1000,
            Series: series,
            SeasonNumber: 1,
            Episodes: episodes,
            Quality: new QualityContainer(new Quality(1, "HDTV-720p", "HDTV-720p", 720), new Revision(1, 1, false)),
            Languages: [new Language(1, "English")],
            QualityWeight: 1,
            CustomFormatScore: 0,
            IndexerFlags: 0,
            ReleaseType: "unknown",
            Id: 1);
    }
}