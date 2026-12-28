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
using Ruvarr.Jobs;
using Ruvarr.Programs.Domain;
using Ruvarr.RadarrFolderCheck;
using Ruvarr.Settings;
using Ruvarr.SonarrFolderCheck;
using Ruvarr.Testing.Builders;
using Ruvarr.Testing.Logging;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.DownloadQueueProcessorTests;

public sealed class Trimming : IDisposable
{
    private static readonly Uri SubtitlesUri = new("https://ruv.is/subtitles.mp4");

    // Listed 1719 s and streamed 1728 s, so 9 s of surplus.
    private static readonly TimeSpan Listed = TimeSpan.FromSeconds(1719);
    private const double StreamSeconds = 1728;

    private static readonly EdgeMeasurements Measurements = new(
        StartSceneCuts: [2.0],
        StartSilences: [new Silence(1.5, 2.5)],
        StartMotion: 0.1,
        EndSceneCuts: [5.0],
        EndSilences: [new Silence(4.0, 5.1)]);

    private readonly IFfmpegService _ffmpeg = Substitute.For<IFfmpegService>();
    private readonly IRuvStreamInspector _streamInspector = Substitute.For<IRuvStreamInspector>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly RecordingLogger<DownloadQueueProcessor> _logger = new();
    private readonly DownloadProgressNotifier _progressNotifier = new(
        Substitute.For<IDomainEventBroadcaster>(), TimeProvider.System);
    private readonly DownloadFileStore _fileStore = new(NullLogger<DownloadFileStore>.Instance);
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ruvarr-trim-{Guid.NewGuid()}");
    private readonly RuvarrSettings _settings;

    public Trimming()
    {
        Directory.CreateDirectory(_tempRoot);

        _settings = new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key",
            EpisodeDownloadDirectory: "episodes")
        {
            DownloadsRoot = _tempRoot
        };

        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settingsStore.Current.Returns(_settings);

        _ffmpeg
            .DownloadAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<FfmpegProgressData>>(), Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                string targetPath = callInfo.ArgAt<string>(1);
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                await File.WriteAllTextAsync(targetPath, "downloaded", CancellationToken.None);
            });

        _streamInspector.ReadStreamDurationAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns(StreamSeconds);
        _ffmpeg.MeasureEdgesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Measurements);
        _ffmpeg
            .TrimAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(callInfo => new TrimOutcome.Trimmed(callInfo.ArgAt<double>(1), callInfo.ArgAt<double>(2) + 0.2));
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
        _logger,
        dbContext, _ffmpeg, _streamInspector, _settingsStore, _progressNotifier, _fileStore,
        new SonarrImporter(Substitute.For<ISonarrClient>(), dbContext, new SonarrFolderCheckHealth(), NullLogger<SonarrImporter>.Instance),
        new RadarrImporter(Substitute.For<IRadarrClient>(), dbContext, new RadarrFolderCheckHealth(), NullLogger<RadarrImporter>.Instance),
        new ConfigurationBuilder().Build());

    private static async Task<DownloadQueueItem> SeedItemAsync(RuvarrDbContext dbContext, Uri? subtitlesUrl)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).Build();
        program.TryAddEpisode("ep0001", new Uri("http://test.com/stream"), "Episode 1", "", DateTime.UtcNow, Listed, subtitlesUrl: subtitlesUrl);
        dbContext.Set<RuvProgram>().Add(program);

        DownloadQueueItem item = DownloadQueueItem.Create(program.Episodes[0]);
        dbContext.Set<DownloadQueueItem>().Add(item);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        return item;
    }

    [Fact]
    public async Task LeftoversFound_TrimsTheIncompleteFileAfterSubtitlesAndBeforeTheMove()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedItemAsync(dbContext, SubtitlesUri);

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        string incompletePath = DownloadFileStore.IncompletePath(_settings, item.FileName!);
        Received.InOrder(() =>
        {
            _ffmpeg.DownloadAsync(Arg.Any<Uri>(), incompletePath, Arg.Any<string>(), Arg.Any<IProgress<FfmpegProgressData>>(), Arg.Any<CancellationToken>());
            _ffmpeg.EmbedSubtitlesAsync(incompletePath, SubtitlesUri, Arg.Any<CancellationToken>());
            _ffmpeg.MeasureEdgesAsync(incompletePath, Arg.Any<CancellationToken>());
            _ffmpeg.TrimAsync(incompletePath, 2.0, 3.0, Arg.Any<CancellationToken>());
        });
        File.Exists(DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, item.FileName!)).ShouldBeTrue();
        item.Status.ShouldBe(DownloadQueueStatus.Complete);
    }

    [Fact]
    public async Task LeftoversCut_RecordsSurplusAndTheSecondsRemoved()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        await SeedItemAsync(dbContext, subtitlesUrl: null);

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        DownloadQueueItem saved = await ReloadAsync(dbContext);
        saved.Surplus.ShouldBe(9);
        saved.StartCut.ShouldBe(2.0);
        saved.EndCut.ShouldBe(3.2);
        _logger.Entries.ShouldContain(e => e.Level == LogLevel.Information && e.Message.Contains("Trimmed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PlaylistUnreadable_MeasuresNothingAndRecordsZeroCuts()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        await SeedItemAsync(dbContext, subtitlesUrl: null);
        _streamInspector.ReadStreamDurationAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns((double?)null);

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        await _ffmpeg.DidNotReceive().MeasureEdgesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        DownloadQueueItem saved = await ReloadAsync(dbContext);
        saved.Surplus.ShouldBeNull();
        saved.StartCut.ShouldBe(0);
        saved.EndCut.ShouldBe(0);
        _logger.Entries.ShouldContain(e => e.Message.Contains(nameof(TrimSkipReason.UnknownStreamLength), StringComparison.Ordinal));
    }

    [Fact]
    public async Task NoLeftoverFound_DoesNotCutAndLogsTheReason()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        await SeedItemAsync(dbContext, subtitlesUrl: null);
        _ffmpeg.MeasureEdgesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Measurements with { StartSilences = [], EndSilences = [] });

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        await _ffmpeg.DidNotReceive().TrimAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>());
        DownloadQueueItem saved = await ReloadAsync(dbContext);
        saved.Surplus.ShouldBe(9);
        saved.StartCut.ShouldBe(0);
        saved.EndCut.ShouldBe(0);
        _logger.Entries.ShouldContain(e => e.Message.Contains(nameof(TrimSkipReason.NoLeftoverFound), StringComparison.Ordinal));
    }

    [Fact]
    public async Task CutFallsBackToTheOriginal_LogsWarningRecordsZeroCutsAndCompletes()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedItemAsync(dbContext, subtitlesUrl: null);
        _ffmpeg
            .TrimAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new TrimOutcome.Untrimmed("the video is hevc, not H.264"));

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        _logger.Entries.ShouldContain(e => e.Level == LogLevel.Warning && e.Message.Contains("hevc", StringComparison.Ordinal));
        item.Status.ShouldBe(DownloadQueueStatus.Complete);
        DownloadQueueItem saved = await ReloadAsync(dbContext);
        saved.Surplus.ShouldBe(9);
        saved.StartCut.ShouldBe(0);
        saved.EndCut.ShouldBe(0);
    }

    [Fact]
    public async Task MeasuringFails_LogsWarningRecordsZeroCutsAndCompletes()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedItemAsync(dbContext, subtitlesUrl: null);
        _ffmpeg.MeasureEdgesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TimeoutException("ffmpeg took longer than 10 minutes; stopped."));

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        _logger.Entries.ShouldContain(e => e.Level == LogLevel.Warning && e.Message.Contains("Trimming failed", StringComparison.Ordinal));
        File.Exists(DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, item.FileName!)).ShouldBeTrue();
        DownloadQueueItem saved = await ReloadAsync(dbContext);
        saved.Status.ShouldBe(DownloadQueueStatus.Complete);
        saved.StartCut.ShouldBe(0);
        saved.EndCut.ShouldBe(0);
    }

    [Fact]
    public async Task JobCancelledWhileTrimming_PropagatesAndStaysDownloading()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedItemAsync(dbContext, subtitlesUrl: null);
        _ffmpeg
            .TrimAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException("Scheduler shutting down"));

        // Act
        await Should.ThrowAsync<OperationCanceledException>(
            async () => await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken));

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Downloading);
        File.Exists(DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, item.FileName!)).ShouldBeFalse();
    }

    [Fact]
    public async Task RetryReusingACompletedFile_DoesNotTrimAgainOrChangeStoredValues()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedItemAsync(dbContext, subtitlesUrl: null);
        item.MarkDownloading();
        string completedPath = DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, item.FileName!);
        Directory.CreateDirectory(Path.GetDirectoryName(completedPath)!);
        await File.WriteAllTextAsync(completedPath, "kept", TestContext.Current.CancellationToken);
        item.MarkFailed("Sonarr did not import the file");
        item.RetryNow();
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        await _ffmpeg.DidNotReceive().MeasureEdgesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _ffmpeg.DidNotReceive().TrimAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>());
        DownloadQueueItem saved = await ReloadAsync(dbContext);
        saved.StartCut.ShouldBeNull();
        saved.EndCut.ShouldBeNull();
        saved.Surplus.ShouldBeNull();
    }

    [Fact]
    public async Task LeftoversReplacementLeftUntrimmed_DeletesItsFileAndItemAndLogsAWarning()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedReplacementAsync(dbContext, importUntrimmed: false);
        _ffmpeg.MeasureEdgesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Measurements with { StartSilences = [], EndSilences = [] });

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        dbContext.ChangeTracker.Clear();
        (await dbContext.Set<DownloadQueueItem>().AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
        File.Exists(DownloadFileStore.IncompletePath(_settings, item.FileName!)).ShouldBeFalse();
        File.Exists(DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, item.FileName!)).ShouldBeFalse();
        _logger.Entries.ShouldContain(e => e.Level == LogLevel.Warning && e.Message.Contains("Not importing", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LeftoversReplacementWhoseCutFails_IsDiscardedToo()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        await SeedReplacementAsync(dbContext, importUntrimmed: false);
        _ffmpeg
            .TrimAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new TrimOutcome.Untrimmed("the video is hevc, not H.264"));

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        dbContext.ChangeTracker.Clear();
        (await dbContext.Set<DownloadQueueItem>().AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
    }

    [Fact]
    public async Task LeftoversReplacementTrimmed_IsCompleted()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedReplacementAsync(dbContext, importUntrimmed: false);

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Complete);
        File.Exists(DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, item.FileName!)).ShouldBeTrue();
    }

    [Fact]
    public async Task LeftoversReplacementWithOnlyAStartCut_RecordsTheCutAndIsCompleted()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedReplacementAsync(dbContext, importUntrimmed: false);
        _ffmpeg
            .TrimAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new TrimOutcome.Trimmed(3.3, 0.0));

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Complete);
        item.StartCut.ShouldBe(3.3);
        item.EndCut.ShouldBe(0);
        File.Exists(DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, item.FileName!)).ShouldBeTrue();
    }

    [Fact]
    public async Task DamagedFileReplacementLeftUntrimmed_IsStillCompleted()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedReplacementAsync(dbContext, importUntrimmed: true);
        _ffmpeg.MeasureEdgesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Measurements with { StartSilences = [], EndSilences = [] });

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Complete);
        File.Exists(DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, item.FileName!)).ShouldBeTrue();
    }

    [Fact]
    public async Task DamagedFileReplacementThatCannotBeCut_IsStillCompleted()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedReplacementAsync(dbContext, importUntrimmed: true);
        _ffmpeg
            .TrimAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new TrimOutcome.Untrimmed("the video is hevc, not H.264"));

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Complete);
    }

    private static async Task<DownloadQueueItem> SeedReplacementAsync(RuvarrDbContext dbContext, bool importUntrimmed)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).Build();
        program.TryAddEpisode("ep0001", new Uri("http://test.com/stream"), "Episode 1", "", DateTime.UtcNow, Listed);
        dbContext.Set<RuvProgram>().Add(program);

        DownloadQueueItem item = DownloadQueueItem.CreateLibraryReplacement(program.Episodes[0], importUntrimmed);
        dbContext.Set<DownloadQueueItem>().Add(item);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        return item;
    }

    private static async Task<DownloadQueueItem> ReloadAsync(RuvarrDbContext dbContext)
    {
        dbContext.ChangeTracker.Clear();
        return await dbContext.Set<DownloadQueueItem>().SingleAsync(TestContext.Current.CancellationToken);
    }
}
