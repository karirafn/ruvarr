using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.SonarrFolderCheck;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.SonarrImporterTests;

public sealed class ScannedFileMatch : IDisposable
{
    private const int SonarrSeriesId = 42;

    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly RuvarrSettings _settings;
    private readonly string _tempDownloadsRoot;

    public ScannedFileMatch()
    {
        _tempDownloadsRoot = Path.Combine(Path.GetTempPath(), $"ruvarr-test-{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempDownloadsRoot);

        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settings = new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key",
            EpisodeDownloadDirectory: "episodes")
        {
            DownloadsRoot = _tempDownloadsRoot
        };
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDownloadsRoot))
        {
            Directory.Delete(_tempDownloadsRoot, recursive: true);
        }
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options,
        _serviceProvider);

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

    private static ManualImportFile CreateScannedFile(string path, string qualityName, string languageName) => new(
        Path: path,
        RelativePath: Path.GetFileName(path),
        Name: Path.GetFileName(path),
        Size: 1000,
        Series: null,
        SeasonNumber: 1,
        Episodes: [],
        Quality: new QualityContainer(new Quality(1, qualityName, qualityName, 720), new Revision(1, 1, false)),
        Languages: [new Language(1, languageName)],
        QualityWeight: 1,
        CustomFormatScore: 0,
        IndexerFlags: 0,
        ReleaseType: "unknown",
        Id: 1);

    private const string FileName = "Bar.S01E01-RUV.mp4";

    private async Task<(RuvarrDbContext DbContext, DownloadQueueItem Item, string CompletedPath)> ArrangeAsync(
        params ManualImportFile[] scanned)
    {
        RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedMatchedEpisodeAsync(dbContext);
        item.MarkDownloading();
        item.MarkDownloaded();
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new[] { SonarrSeriesBuilder.Build(id: SonarrSeriesId, tvdbId: 5000) });
        _sonarr.GetManualImportsAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(scanned);
        _sonarr.GetEpisodesAsync(SonarrSeriesId, Arg.Any<CancellationToken>())
            .Returns(new[] { new SonarrEpisode(Id: 201, SeriesId: SonarrSeriesId, TvdbId: 5001, SeasonNumber: 1, EpisodeNumber: 1, HasFile: false, Monitored: true) });
        _sonarr.ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);

        return (dbContext, item, DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, FileName));
    }

    private Task ImportAsync(RuvarrDbContext dbContext, DownloadQueueItem item, string completedPath)
    {
        SonarrImporter sut = new(_sonarr, dbContext, new SonarrFolderCheckHealth(), NullLogger<SonarrImporter>.Instance);
        return sut.ImportAsync(item, _settings, FileName, completedPath, TestContext.Current.CancellationToken);
    }

    private ManualImportRequest SentRequest()
    {
        IEnumerable<ManualImportRequest> sent = _sonarr.ReceivedCalls()
            .Single(c => c.GetMethodInfo().Name == nameof(ISonarrClient.ManualImportFilesAsync))
            .GetArguments()
            .OfType<IEnumerable<ManualImportRequest>>()
            .Single();
        return sent.Single();
    }

    [Fact]
    public async Task WhenLongerNameEndingWithRecordedNameIsListedFirst_UsesExactNameQualityAndLanguages()
    {
        string dir = Path.Combine(_tempDownloadsRoot, "episodes");
        (RuvarrDbContext dbContext, DownloadQueueItem item, string completedPath) = await ArrangeAsync(
            CreateScannedFile(Path.Combine(dir, "Foo." + FileName), "WEBDL-1080p", "French"),
            CreateScannedFile(Path.Combine(dir, FileName), "HDTV-720p", "Icelandic"));
        using RuvarrDbContext _ = dbContext;

        await ImportAsync(dbContext, item, completedPath);

        ManualImportRequest request = SentRequest();
        request.Quality.Quality.Name.ShouldBe("HDTV-720p");
        request.Languages.Select(l => l.Name).ShouldBe(["Icelandic"]);
    }

    [Fact]
    public async Task WhenOnlyLongerNameEndingWithRecordedNameIsListed_ItemFailsAsMissingFromScan()
    {
        string dir = Path.Combine(_tempDownloadsRoot, "episodes");
        (RuvarrDbContext dbContext, DownloadQueueItem item, string completedPath) = await ArrangeAsync(
            CreateScannedFile(Path.Combine(dir, "Foo." + FileName), "WEBDL-1080p", "French"));
        using RuvarrDbContext _ = dbContext;

        await ImportAsync(dbContext, item, completedPath);

        item.Status.ShouldBe(DownloadQueueStatus.Failed);
        item.FailureReason.ShouldBe("Sonarr scan did not include the file");
        item.FailureKind.ShouldBe(DownloadFailureKind.Unclassified);
        await _sonarr.DidNotReceive().ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhenScannedNameDiffersOnlyInCase_StillMatches()
    {
        string dir = Path.Combine(_tempDownloadsRoot, "episodes");
        (RuvarrDbContext dbContext, DownloadQueueItem item, string completedPath) = await ArrangeAsync(
            CreateScannedFile(Path.Combine(dir, FileName.ToUpperInvariant()), "HDTV-720p", "Icelandic"));
        using RuvarrDbContext _ = dbContext;

        await ImportAsync(dbContext, item, completedPath);

        ManualImportRequest request = SentRequest();
        request.Languages.Select(l => l.Name).ShouldBe(["Icelandic"]);
    }
}
