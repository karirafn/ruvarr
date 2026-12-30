using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Notifiers;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Jobs;
using Ruvarr.Programs.Domain;
using Ruvarr.RadarrFolderCheck;
using Ruvarr.Settings;
using Ruvarr.SonarrFolderCheck;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.DownloadQueueProcessorTests;

public sealed class MovieItems : IDisposable
{
    private const int TmdbId = 771;
    private const int RadarrMovieId = 12;

    private const string MovieFileName = "Home.Alone.1990.1080p.WEB-DL.H.264-RUV.mp4";
    private readonly IFfmpegService _ffmpeg = Substitute.For<IFfmpegService>();
    private readonly IRuvStreamInspector _streamInspector = Substitute.For<IRuvStreamInspector>();
    private readonly IRadarrClient _radarr = Substitute.For<IRadarrClient>();
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ruvarr-mi-{Guid.NewGuid()}");
    private RuvarrSettings _settings;

    public MovieItems()
    {
        Directory.CreateDirectory(_tempRoot);
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settings = new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key",
            RadarrBaseAddress: "http://radarr:7878", RadarrApiKey: "radarr-key")
        {
            DownloadsRoot = _tempRoot
        };
        _settingsStore.Current.Returns(_ => _settings);
        _streamInspector.ReadStreamFormatAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .Returns(StreamFormat.FromVariant((1920, 1080), "avc1.640028,mp4a.40.2"));
        _ffmpeg
            .DownloadAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<FfmpegProgressData>>(), Arg.Any<CancellationToken>())
            .Returns(callInfo => File.WriteAllTextAsync(callInfo.ArgAt<string>(1), "movie data", callInfo.ArgAt<CancellationToken>(4)));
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
        dbContext, _ffmpeg, _streamInspector, _settingsStore,
        new DownloadProgressNotifier(Substitute.For<IDomainEventBroadcaster>(), TimeProvider.System),
        new DownloadFileStore(NullLogger<DownloadFileStore>.Instance),
        new SonarrImporter(_sonarr, dbContext, new SonarrFolderCheckHealth(), NullLogger<SonarrImporter>.Instance),
        new RadarrImporter(_radarr, dbContext, new RadarrFolderCheckHealth(), NullLogger<RadarrImporter>.Instance),
        new ConfigurationBuilder().Build());

    private void WithoutSonarr() => _settings = _settings with { SonarrBaseAddress = "", SonarrApiKey = "" };

    private void WithoutRadarr() => _settings = _settings with { RadarrBaseAddress = "", RadarrApiKey = "" };

    private static async Task<DownloadQueueItem> SeedMovieItemAsync(RuvarrDbContext dbContext)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).WithMovieCandidate().Build();
        program.TryAddEpisode("mov0001", new Uri("http://test.com"), "Aleinn heima", "", DateTime.UtcNow, TimeSpan.FromMinutes(98));
        program.MatchTmdb(new TmdbMovieBuilder().WithId(TmdbId).WithName("Home Alone").WithYear(1990).Build());
        dbContext.Set<RuvProgram>().Add(program);
        DownloadQueueItem item = DownloadQueueItem.Create(program.Episodes[0]);
        dbContext.Set<DownloadQueueItem>().Add(item);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return item;
    }

    private static async Task<DownloadQueueItem> SeedEpisodeItemAsync(RuvarrDbContext dbContext)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(2).Build();
        program.TryAddEpisode("ep0001", new Uri("http://test.com"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        dbContext.Set<RuvProgram>().Add(program);
        DownloadQueueItem item = DownloadQueueItem.Create(program.Episodes[0]);
        dbContext.Set<DownloadQueueItem>().Add(item);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return item;
    }

    private void ArrangeRadarrHoldsTheMovieAndScansFile(string fileName)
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
    public async Task MovieDownload_RunsTheTrimStepWithTheSameRule()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedMovieItemAsync(dbContext);
        ArrangeRadarrHoldsTheMovieAndScansFile(MovieFileName);
        _streamInspector.ReadStreamDurationAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns(5888.0);

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        // 98 minutes is a whole number of minutes, so the rule cuts nothing and measures nothing.
        item.Surplus.ShouldBe(8);
        item.StartCut.ShouldBe(0);
        item.EndCut.ShouldBe(0);
        await _ffmpeg.DidNotReceive().MeasureEdgesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PendingItemOfAMovieMatchedProgram_StaysPendingAndUntouched_WhenRadarrIsNotConfigured()
    {
        // Arrange
        WithoutRadarr();
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedMovieItemAsync(dbContext);

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Pending);
        _ffmpeg.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task PendingEpisodeItem_StaysPendingAndUntouched_WhenOnlyRadarrIsConfigured()
    {
        // Arrange
        WithoutSonarr();
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedEpisodeItemAsync(dbContext);

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Pending);
        _ffmpeg.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task OlderEpisodeItemOfAnUnconfiguredKind_DoesNotBlockTheMovieItem()
    {
        // Arrange
        WithoutSonarr();
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem episodeItem = await SeedEpisodeItemAsync(dbContext);
        DownloadQueueItem movieItem = await SeedMovieItemAsync(dbContext);
        ArrangeRadarrHoldsTheMovieAndScansFile(MovieFileName);

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        episodeItem.Status.ShouldBe(DownloadQueueStatus.Pending);
        movieItem.Status.ShouldBe(DownloadQueueStatus.Complete);
    }

    [Fact]
    public async Task MovieItem_IsNamedByTheMovie_AndMovedToTheMovieDirectory()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedMovieItemAsync(dbContext);
        ArrangeRadarrHoldsTheMovieAndScansFile(MovieFileName);

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        item.FileName.ShouldBe(MovieFileName);
        File.Exists(Path.Join(_settings.ResolvedMovieDownloadDirectory, MovieFileName)).ShouldBeTrue();
        File.Exists(Path.Join(_settings.ResolvedEpisodeDownloadDirectory, MovieFileName)).ShouldBeFalse();
    }

    [Fact]
    public async Task MovieItem_KeepsRecordedFileName_WhileItsFileIsInTheCompletedDirectory()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedMovieItemAsync(dbContext);
        item.MarkDownloading();
        string recorded = item.FileName!;
        item.MarkFailed("import failed");
        item.RetryNow();
        item.Episode.Program.MatchTmdb(new TmdbMovieBuilder().WithId(TmdbId).WithName("Home Alone Again").WithYear(1992).Build());
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        item.Episode.ToFilename(StreamFormat.Unknown).ShouldNotBe(recorded);

        Directory.CreateDirectory(_settings.ResolvedMovieDownloadDirectory);
        await File.WriteAllTextAsync(
            Path.Join(_settings.ResolvedMovieDownloadDirectory, recorded),
            "existing-movie-data",
            TestContext.Current.CancellationToken);
        ArrangeRadarrHoldsTheMovieAndScansFile(recorded);

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        item.FileName.ShouldBe(recorded);
        item.Status.ShouldBe(DownloadQueueStatus.Complete);
        await _streamInspector.DidNotReceive().ReadStreamFormatAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>());
        await _ffmpeg.DidNotReceive().DownloadAsync(
            Arg.Any<Uri>(),
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<IProgress<FfmpegProgressData>>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MovieItem_IsImportedIntoRadarrByMovieId_AndNotIntoSonarr()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedMovieItemAsync(dbContext);
        ArrangeRadarrHoldsTheMovieAndScansFile(MovieFileName);

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Complete);
        string expectedPath = Path.Join(_settings.ResolvedMovieDownloadDirectory, MovieFileName);
        await _radarr.Received(1).GetManualImportsAsync(_settings.ResolvedMovieDownloadDirectory, Arg.Any<CancellationToken>());
        await _radarr.Received(1).ManualImportFilesAsync(
            Arg.Is<IEnumerable<RadarrManualImportRequest>>(r => r.Single().MovieId == RadarrMovieId && r.Single().Path == expectedPath),
            Arg.Any<CancellationToken>());
        _sonarr.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task ExistingCompletedMovieFile_IsReused_AndImported()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedMovieItemAsync(dbContext);
        item.MarkDownloading(format: StreamFormat.FromVariant((1920, 1080), "avc1.640028,mp4a.40.2"));
        item.MarkInterrupted();
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        Directory.CreateDirectory(_settings.ResolvedMovieDownloadDirectory);
        await File.WriteAllTextAsync(Path.Join(_settings.ResolvedMovieDownloadDirectory, MovieFileName), "whole", TestContext.Current.CancellationToken);
        ArrangeRadarrHoldsTheMovieAndScansFile(MovieFileName);

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        _ffmpeg.ReceivedCalls().ShouldBeEmpty();
        item.Status.ShouldBe(DownloadQueueStatus.Complete);
        await _radarr.Received(1).ManualImportFilesAsync(Arg.Any<IEnumerable<RadarrManualImportRequest>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlainMovie_IsDownloadedAgain_WhenTheFileOfItsNameCameFromTheEnglishSubtitledVersion()
    {
        // Arrange
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem plain = await SeedMovieItemAsync(dbContext);
        RuvProgram englishProgram = new RuvProgramBuilder().WithRuvId(2).WithName("Aleinn heima (with English subtitles)").WithMovieCandidate().Build();
        englishProgram.TryAddEpisode("mov0002", new Uri("http://test.com/en"), "Aleinn heima", "", DateTime.UtcNow, TimeSpan.FromMinutes(98));
        englishProgram.MatchTmdb(plain.Episode.Program.Movie!);
        DownloadQueueItem english = DownloadQueueItem.Create(englishProgram.Episodes[0]);
        english.MarkDownloading(format: StreamFormat.FromVariant((1920, 1080), "avc1.640028,mp4a.40.2"));
        english.MarkDownloaded();
        dbContext.Set<DownloadQueueItem>().Add(english);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        string path = Path.Join(_settings.ResolvedMovieDownloadDirectory, MovieFileName);
        Directory.CreateDirectory(_settings.ResolvedMovieDownloadDirectory);
        await File.WriteAllTextAsync(path, "english movie", TestContext.Current.CancellationToken);
        ArrangeRadarrHoldsTheMovieAndScansFile(MovieFileName);

        // Act
        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        plain.Status.ShouldBe(DownloadQueueStatus.Complete);
        (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).ShouldBe("movie data");
        english.FileName.ShouldBeNull();
    }
}
