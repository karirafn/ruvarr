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

public sealed class AcceptedImport : IDisposable
{
    private const int SonarrSeriesId = 42;

    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly RuvarrSettings _settings;
    private readonly string _tempDownloadsRoot;

    public AcceptedImport()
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

    private static async Task<DownloadQueueItem> SeedDownloadingEpisodeAsync(RuvarrDbContext dbContext, bool matched)
    {
        TvdbSeries series = new TvdbSeriesBuilder().WithId(5000).Build();
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).Build();
        program.TryAddEpisode("ep0001", new Uri("http://test.com/stream"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.MatchTvdb(series);
        RuvEpisode episode = program.Episodes[0];
        if (matched)
        {
            episode.Match(tvdbId: 5001, season: 1, episode: 1, sonarrStatuses: SonarrStatuses.Missing(5001), origin: MatchOrigin.Automatic);
        }

        dbContext.Set<RuvProgram>().Add(program);
        DownloadQueueItem item = DownloadQueueItem.Create(episode);
        dbContext.Set<DownloadQueueItem>().Add(item);
        item.MarkDownloading();
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        return item;
    }

    private void ArrangeSonarrScanFinds(string completedPath, RuvarrResult commandResult)
    {
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new[] { SonarrSeriesBuilder.Build(id: SonarrSeriesId, tvdbId: 5000) });
        _sonarr.GetManualImportsAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(new[]
            {
                new ManualImportFile(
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
                    Id: 1),
            });
        _sonarr.GetEpisodesAsync(SonarrSeriesId, Arg.Any<CancellationToken>())
            .Returns(new[] { new SonarrEpisode(Id: 201, SeriesId: SonarrSeriesId, TvdbId: 5001, SeasonNumber: 1, EpisodeNumber: 1, HasFile: false, Monitored: true) });
        _sonarr.ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(commandResult);
    }

    private async Task<DownloadQueueItem> RunImportAsync(bool matched, RuvarrResult? commandResult = null)
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedDownloadingEpisodeAsync(dbContext, matched);
        string fileName = item.FileName!;
        string completedPath = DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, fileName);
        if (commandResult is not null)
        {
            ArrangeSonarrScanFinds(completedPath, commandResult);
        }

        SonarrImporter sut = new(_sonarr, dbContext, new SonarrFolderCheckHealth(), NullLogger<SonarrImporter>.Instance);

        await sut.ImportAsync(item, _settings, fileName, completedPath, TestContext.Current.CancellationToken);

        return item;
    }

    [Fact]
    public async Task WhenSonarrAcceptsTheCommand_RecordsTheImportAsAwaited()
    {
        // Arrange
        DateTime before = DateTime.UtcNow;

        // Act
        DownloadQueueItem item = await RunImportAsync(matched: true, RuvarrResult.Success);

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Downloading);
        item.AwaitingImportSince.ShouldNotBeNull();
        item.AwaitingImportSince.Value.ShouldBeInRange(before, DateTime.UtcNow);
    }

    [Fact]
    public async Task WhenSonarrRejectsTheCommand_DoesNotRecordTheImportAsAwaited()
    {
        // Act
        DownloadQueueItem item = await RunImportAsync(matched: true, RuvarrResult.Failure(ApiClientErrors.RequestFailed));

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Failed);
        item.AwaitingImportSince.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTheEpisodeHasNoTvdbMatch_DoesNotRecordTheImportAsAwaited()
    {
        // Act
        DownloadQueueItem item = await RunImportAsync(matched: false);

        // Assert
        item.Status.ShouldBe(DownloadQueueStatus.Downloading);
        item.AwaitingImportSince.ShouldBeNull();
        await _sonarr.DidNotReceive().ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>());
    }
}
