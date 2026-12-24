using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Ruvarr.Abstractions;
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

public sealed class ImportedEpisodeRecords : IDisposable
{
    private const int SonarrSeriesId = 42;

    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly RuvarrSettings _settings;
    private readonly string _tempDownloadsRoot;

    public ImportedEpisodeRecords()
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

    private static async Task<DownloadQueueItem> SeedDownloadingEpisodeAsync(
        RuvarrDbContext dbContext, IReadOnlyList<TvdbEpisode> links)
    {
        TvdbSeries series = new TvdbSeriesBuilder().WithId(5000).Build();
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).Build();
        program.TryAddEpisode("ep0001", new Uri("http://test.com/stream"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.MatchTvdb(series);
        RuvEpisode episode = program.Episodes[0];
        episode.MatchMultiple(links, SonarrStatuses.NotTracked, MatchOrigin.Automatic);

        dbContext.Set<RuvProgram>().Add(program);
        DownloadQueueItem item = DownloadQueueItem.Create(episode);
        dbContext.Set<DownloadQueueItem>().Add(item);
        item.MarkDownloading();
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        return item;
    }

    private void ArrangeSonarr(string completedPath, IReadOnlyList<SonarrEpisode> sonarrEpisodes, RuvarrResult commandResult)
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
            .Returns(sonarrEpisodes.ToArray());
        _sonarr.ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(commandResult);
    }

    private async Task<DownloadQueueItem> RunImportAsync(
        IReadOnlyList<TvdbEpisode> links,
        IReadOnlyList<SonarrEpisode> sonarrEpisodes,
        RuvarrResult commandResult)
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadQueueItem item = await SeedDownloadingEpisodeAsync(dbContext, links);
        string fileName = item.FileName!;
        string completedPath = DownloadFileStore.CompletedPath(_settings, DownloadKind.Episode, fileName);
        ArrangeSonarr(completedPath, sonarrEpisodes, commandResult);

        SonarrImporter sut = new(_sonarr, dbContext, new SonarrFolderCheckHealth(), NullLogger<SonarrImporter>.Instance);

        await sut.ImportAsync(item, _settings, fileName, completedPath, TestContext.Current.CancellationToken);

        return item;
    }

    private static SonarrEpisode SonarrEpisodeOf(int id, int tvdbId, int season, int number) =>
        new(Id: id, SeriesId: SonarrSeriesId, TvdbId: tvdbId, SeasonNumber: season, EpisodeNumber: number, HasFile: false, Monitored: true);

    [Fact]
    public async Task WhenSonarrAcceptsTheCommand_RecordsSonarrsSeasonAndNumberForTheLink()
    {
        // Act
        DownloadQueueItem item = await RunImportAsync(
            [TvdbEpisode.Create(5001, 1, 1)],
            [SonarrEpisodeOf(201, 5001, 2, 5)],
            RuvarrResult.Success);

        // Assert
        item.ImportedEpisodes.ShouldBe([new ImportedEpisode(5001, 2, 5)]);
    }

    [Fact]
    public async Task WhenTheEpisodeHasTwoLinks_RecordsOnePerLinkInLinkOrder()
    {
        // Act
        DownloadQueueItem item = await RunImportAsync(
            [TvdbEpisode.Create(5002, 1, 2), TvdbEpisode.Create(5001, 1, 1)],
            [SonarrEpisodeOf(201, 5001, 1, 1), SonarrEpisodeOf(202, 5002, 1, 2), SonarrEpisodeOf(203, 5003, 1, 3)],
            RuvarrResult.Success);

        // Assert
        item.ImportedEpisodes.ShouldBe([new ImportedEpisode(5002, 1, 2), new ImportedEpisode(5001, 1, 1)]);
    }

    [Fact]
    public async Task WhenSonarrListsATvdbIdTwice_RecordsTheFirstEntry()
    {
        // Act
        DownloadQueueItem item = await RunImportAsync(
            [TvdbEpisode.Create(5001, 1, 1)],
            [SonarrEpisodeOf(201, 5001, 1, 1), SonarrEpisodeOf(299, 5001, 0, 9)],
            RuvarrResult.Success);

        // Assert
        item.ImportedEpisodes.ShouldBe([new ImportedEpisode(5001, 1, 1)]);
    }

    [Fact]
    public async Task WhenSonarrRejectsTheCommand_RecordsNothing()
    {
        // Act
        DownloadQueueItem item = await RunImportAsync(
            [TvdbEpisode.Create(5001, 1, 1)],
            [SonarrEpisodeOf(201, 5001, 1, 1)],
            RuvarrResult.Failure(ApiClientErrors.RequestFailed));

        // Assert
        item.ImportedEpisodes.ShouldBeEmpty();
    }
}
