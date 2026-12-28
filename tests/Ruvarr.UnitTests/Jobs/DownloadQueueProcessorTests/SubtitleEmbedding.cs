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

public sealed class SubtitleEmbedding : IDisposable
{
    private static readonly Uri SubtitlesUri = new("https://ruv.is/subtitles.mp4");

    private readonly IFfmpegService _ffmpeg = Substitute.For<IFfmpegService>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly RecordingLogger<DownloadQueueProcessor> _logger = new();
    private readonly DownloadProgressNotifier _progressNotifier = new(
        Substitute.For<IDomainEventBroadcaster>(), TimeProvider.System);
    private readonly DownloadFileStore _fileStore = new(NullLogger<DownloadFileStore>.Instance);
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ruvarr-subs-{Guid.NewGuid()}");
    private readonly RuvarrSettings _settings;

    public SubtitleEmbedding()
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
        dbContext, _ffmpeg, Substitute.For<IRuvStreamInspector>(), _settingsStore, _progressNotifier, _fileStore,
        new SonarrImporter(Substitute.For<ISonarrClient>(), dbContext, new SonarrFolderCheckHealth(), NullLogger<SonarrImporter>.Instance),
        new RadarrImporter(Substitute.For<IRadarrClient>(), dbContext, new RadarrFolderCheckHealth(), NullLogger<RadarrImporter>.Instance),
        new ConfigurationBuilder().Build());

    private static async Task<DownloadQueueItem> SeedItemAsync(RuvarrDbContext dbContext, Uri? subtitlesUrl)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).Build();
        program.TryAddEpisode("ep0001", new Uri("http://test.com/stream"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30), subtitlesUrl: subtitlesUrl);
        dbContext.Set<RuvProgram>().Add(program);

        DownloadQueueItem item = DownloadQueueItem.Create(program.Episodes[0]);
        dbContext.Set<DownloadQueueItem>().Add(item);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        return item;
    }

    [Fact]
    public async Task WhenEpisodeHasSubtitles_EmbedsThemIntoDownloadedFileAfterDownload()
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
        });
        _ffmpeg.ReceivedCalls().Select(c => c.GetMethodInfo().Name)
            .ShouldBe([nameof(IFfmpegService.DownloadAsync), nameof(IFfmpegService.EmbedSubtitlesAsync)]);
    }

    [Fact]
    public async Task DownloadIsFinishing_WhileSubtitlesAreEmbedded()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        await SeedItemAsync(dbContext, SubtitlesUri);
        bool? finishingWhileEmbedding = null;
        _ffmpeg.EmbedSubtitlesAsync(Arg.Any<string>(), Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                finishingWhileEmbedding = _progressNotifier.IsFinishing;
                return Task.CompletedTask;
            });

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        finishingWhileEmbedding.ShouldBe(true);
    }

    [Fact]
    public async Task WhenEpisodeHasNoSubtitles_DoesNotEmbed()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        await SeedItemAsync(dbContext, subtitlesUrl: null);

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        await _ffmpeg.DidNotReceive().EmbedSubtitlesAsync(Arg.Any<string>(), Arg.Any<Uri>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhenEmbeddingFails_LogsWarningAndContinuesThroughImport()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedItemAsync(dbContext, SubtitlesUri);
        _ffmpeg
            .EmbedSubtitlesAsync(Arg.Any<string>(), Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new FfmpegProcessException(8, ["Server returned 404 Not Found"]));

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        AssertContinuedWithoutSubtitles(item);
    }

    [Fact]
    public async Task WhenEmbeddingTimesOut_LogsWarningAndContinuesThroughImport()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedItemAsync(dbContext, SubtitlesUri);
        _ffmpeg
            .EmbedSubtitlesAsync(Arg.Any<string>(), Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TimeoutException("Embedding subtitles took too long"));

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        AssertContinuedWithoutSubtitles(item);
    }

    [Fact]
    public async Task WhenJobIsCancelledWhileEmbedding_PropagatesAndStaysDownloading()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedItemAsync(dbContext, SubtitlesUri);
        _ffmpeg
            .EmbedSubtitlesAsync(Arg.Any<string>(), Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException("Scheduler shutting down"));

        // Act
        await Should.ThrowAsync<OperationCanceledException>(
            async () => await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken));

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Downloading);
        File.Exists(DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, item.FileName!)).ShouldBeFalse();
    }

    private void AssertContinuedWithoutSubtitles(DownloadQueueItem item)
    {
        _logger.Entries.ShouldContain(e => e.Level == LogLevel.Warning && e.Message.Contains("subtitles", StringComparison.OrdinalIgnoreCase));
        File.Exists(DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, item.FileName!)).ShouldBeTrue();
        item.Status.ShouldBe(DownloadQueueStatus.Complete);
    }
}
