using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.MisplacedFiles;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.MisplacedFiles.MisplacedFileRepairJobTests;

public sealed class Execute
{
    private const int TvdbSeriesId = 5000;
    private const int SonarrSeriesId = 42;

    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly string _databaseName = Guid.NewGuid().ToString();

    public Execute()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _context.CancellationToken.Returns(CancellationToken.None);
        _settingsStore.Current.Returns(new RuvarrSettings(SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key"));
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new[] { SonarrSeriesBuilder.Build(id: SonarrSeriesId, tvdbId: TvdbSeriesId) });
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .Options,
        _serviceProvider);

    private async Task RunJobAsync()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        MisplacedFileRepairJob sut = new(NullLogger<MisplacedFileRepairJob>.Instance, dbContext, _sonarr, _settingsStore);
        await sut.Execute(_context, TestContext.Current.CancellationToken);
    }

    private async Task<List<DownloadQueueItem>> ReadItemsAsync()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        return await dbContext.Set<DownloadQueueItem>()
            .AsNoTracking()
            .Include(x => x.Episode)
                .ThenInclude(x => x.TvdbEpisodes)
            .OrderBy(x => x.Created)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    private static RuvProgram Program(int ruvId = 1, int tvdbSeriesId = TvdbSeriesId, string name = "name", TvdbSeries? series = null)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(ruvId).WithName(name).WithMultipleEpisodes().Build();
        program.MatchTvdb(series ?? new TvdbSeriesBuilder().WithId(tvdbSeriesId).Build());
        return program;
    }

    private static RuvEpisode Episode(RuvProgram program, int tvdbId)
    {
        program.TryAddEpisode($"ep{program.RuvId}-{tvdbId}", new Uri("http://test.com"), $"Episode {tvdbId}", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        RuvEpisode episode = program.Episodes[^1];
        episode.Match(tvdbId: tvdbId, season: 1, episode: 1, sonarrStatuses: SonarrStatuses.NotTracked, origin: MatchOrigin.Automatic);
        episode.ClearDomainEvents();
        program.ClearDomainEvents();
        return episode;
    }

    private static DownloadQueueItem Imported(RuvEpisode episode, int tvdbId, int number)
    {
        DownloadQueueItem item = DownloadQueueItem.Create(episode);
        item.MarkDownloading();
        item.MarkImportRequested([new ImportedEpisode(tvdbId, 1, number)]);
        item.MarkDownloaded();
        item.ClearAwaitingImport();
        item.ClearDomainEvents();
        return item;
    }

    private async Task SeedAsync(RuvProgram program, params DownloadQueueItem[] items)
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        dbContext.Set<RuvProgram>().Add(program);
        dbContext.Set<DownloadQueueItem>().AddRange(items);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static SonarrEpisode InSonarr(int tvdbId, int number, string? releaseGroup = null) => new(
        Id: 200 + tvdbId, SeriesId: SonarrSeriesId, TvdbId: tvdbId, SeasonNumber: 1, EpisodeNumber: number,
        HasFile: releaseGroup is not null, Monitored: true,
        EpisodeFileId: releaseGroup is null ? 0 : 1000 + tvdbId,
        EpisodeFile: releaseGroup is null ? null : new SonarrEpisodeFile(1000 + tvdbId, releaseGroup));

    private void GivenSonarrEpisodes(params SonarrEpisode[] episodes) =>
        _sonarr.GetEpisodesAsync(SonarrSeriesId, Arg.Any<CancellationToken>()).Returns(episodes);

    // Episode 101 was imported at 1; Sonarr now lists it at 2 (no file) and 102 at 1 over 101's RUV file.
    private async Task<RuvEpisode> GivenAMisplacedFileAsync()
    {
        RuvProgram program = Program();
        RuvEpisode mover = Episode(program, 101);
        Episode(program, 102);
        await SeedAsync(program, Imported(mover, 101, 1));
        GivenSonarrEpisodes(InSonarr(101, 2), InSonarr(102, 1, "RUV"));
        return mover;
    }

    [Fact]
    public async Task WhenAFileIsMisplaced_QueuesARepairOfTheMover_AndRecordsItOnTheMisplacedItem()
    {
        // Arrange
        await GivenAMisplacedFileAsync();

        // Act
        await RunJobAsync();

        // Assert
        List<DownloadQueueItem> items = await ReadItemsAsync();
        items.Count.ShouldBe(2);
        DownloadQueueItem misplaced = items[0];
        DownloadQueueItem repair = items[1];
        items.ShouldSatisfyAllConditions(
            () => misplaced.MoverRedownloadQueuedAt.ShouldNotBeNull(),
            () => misplaced.TakerRedownloadQueuedAt.ShouldBeNull(),
            () => repair.IsRepair.ShouldBeTrue(),
            () => repair.Status.ShouldBe(DownloadQueueStatus.Pending),
            () => repair.Episode.TvdbEpisodes.Single().TvdbId.ShouldBe(101));
    }

    [Fact]
    public async Task WhenTheMoverHasAnUnfinishedItem_AddsNone_AndRecordsNothing()
    {
        // Arrange
        RuvProgram program = Program();
        RuvEpisode mover = Episode(program, 101);
        Episode(program, 102);
        await SeedAsync(program, Imported(mover, 101, 1), DownloadQueueItem.Create(mover));
        GivenSonarrEpisodes(InSonarr(101, 2), InSonarr(102, 1, "RUV"));

        // Act
        await RunJobAsync();

        // Assert
        List<DownloadQueueItem> items = await ReadItemsAsync();
        items.ShouldSatisfyAllConditions(
            () => items.Count.ShouldBe(2),
            () => items.ShouldAllBe(x => !x.IsRepair),
            () => items.ShouldAllBe(x => x.MoverRedownloadQueuedAt == null));
    }

    // Episode 101's misplaced file came from the English-subtitled version; its plain version was never downloaded.
    private async Task GivenAMisplacedEnglishFileAsync(Func<RuvEpisode, RuvEpisode, DownloadQueueItem[]>? otherItems = null)
    {
        TvdbSeries series = new TvdbSeriesBuilder().WithId(TvdbSeriesId).Build();
        RuvProgram englishProgram = Program(ruvId: 1, name: "name (with English subtitles)", series: series);
        RuvEpisode english = Episode(englishProgram, 101);
        Episode(englishProgram, 102);
        RuvProgram plainProgram = Program(ruvId: 2, series: series);
        RuvEpisode plain = Episode(plainProgram, 101);

        using RuvarrDbContext dbContext = CreateDbContext();
        dbContext.Set<RuvProgram>().AddRange(englishProgram, plainProgram);
        dbContext.Set<DownloadQueueItem>().Add(Imported(english, 101, 1));
        dbContext.Set<DownloadQueueItem>().AddRange(otherItems?.Invoke(english, plain) ?? []);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        GivenSonarrEpisodes(InSonarr(101, 2), InSonarr(102, 1, "RUV"));
    }

    [Fact]
    public async Task WhenThePlainProgramHasNoCompletedDownload_QueuesARepairOfThePlainVersion()
    {
        // Arrange
        await GivenAMisplacedEnglishFileAsync();

        // Act
        await RunJobAsync();

        // Assert
        (await ReadItemsAsync()).Single(x => x.IsRepair).Episode.RuvId.ShouldBe("ep2-101");
    }

    [Fact]
    public async Task WhenThePlainVersionIsExhausted_QueuesARepairOfTheEnglishOne()
    {
        // Arrange
        await GivenAMisplacedEnglishFileAsync((_, plain) => [new DownloadQueueItemBuilder().WithEpisode(plain).Exhausted().Build()]);

        // Act
        await RunJobAsync();

        // Assert
        (await ReadItemsAsync()).Single(x => x.IsRepair).Episode.RuvId.ShouldBe("ep1-101");
    }

    [Fact]
    public async Task WhileADownloadOfTheEnglishVersionIsUnderway_QueuesNothing_AndRecordsNothing()
    {
        // Arrange
        await GivenAMisplacedEnglishFileAsync((english, _) => [DownloadQueueItem.Create(english)]);

        // Act
        await RunJobAsync();

        // Assert
        List<DownloadQueueItem> items = await ReadItemsAsync();
        items.ShouldAllBe(x => !x.IsRepair && x.MoverRedownloadQueuedAt == null);
    }

    [Fact]
    public async Task WhenRunAgain_DoesNotQueueTheMoverTwice()
    {
        // Arrange
        await GivenAMisplacedFileAsync();
        await RunJobAsync();
        using (RuvarrDbContext dbContext = CreateDbContext())
        {
            DownloadQueueItem repair = await dbContext.Set<DownloadQueueItem>()
                .SingleAsync(x => x.IsRepair, TestContext.Current.CancellationToken);
            dbContext.Set<DownloadQueueItem>().Remove(repair);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Act
        await RunJobAsync();

        // Assert
        (await ReadItemsAsync()).ShouldHaveSingleItem().IsRepair.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenSonarrIsNotConfigured_ReadsNothing()
    {
        // Arrange
        _settingsStore.Current.Returns(new RuvarrSettings());
        await GivenAMisplacedFileAsync();

        // Act
        await RunJobAsync();

        // Assert
        await _sonarr.DidNotReceive().GetSeriesAsync(Arg.Any<CancellationToken>());
        (await ReadItemsAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task ReadsSonarrOnlyForSeriesWithCompletedRuvarrDownloads()
    {
        // Arrange
        RuvProgram downloaded = Program(ruvId: 1);
        RuvEpisode episode = Episode(downloaded, 101);
        await SeedAsync(downloaded, Imported(episode, 101, 1));
        RuvProgram neverDownloaded = Program(ruvId: 2, tvdbSeriesId: 6000);
        RuvEpisode pending = Episode(neverDownloaded, 201);
        await SeedAsync(neverDownloaded, DownloadQueueItem.Create(pending));
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>()).Returns(new[]
        {
            SonarrSeriesBuilder.Build(id: SonarrSeriesId, tvdbId: TvdbSeriesId),
            SonarrSeriesBuilder.Build(id: 43, tvdbId: 6000),
        });
        GivenSonarrEpisodes(InSonarr(101, 1, "RUV"));

        // Act
        await RunJobAsync();

        // Assert
        await _sonarr.Received(1).GetEpisodesAsync(SonarrSeriesId, Arg.Any<CancellationToken>());
        await _sonarr.DidNotReceive().GetEpisodesAsync(43, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhenNoSeriesHasCompletedRuvarrDownloads_DoesNotReadSonarr()
    {
        // Arrange
        RuvProgram program = Program();
        RuvEpisode episode = Episode(program, 101);
        await SeedAsync(program, DownloadQueueItem.Create(episode));

        // Act
        await RunJobAsync();

        // Assert
        await _sonarr.DidNotReceive().GetSeriesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhenTheSonarrEpisodeReadFails_QueuesNothing()
    {
        // Arrange
        await GivenAMisplacedFileAsync();
        _sonarr.GetEpisodesAsync(SonarrSeriesId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<SonarrEpisode>>(ApiClientErrors.RequestFailed));

        // Act
        await RunJobAsync();

        // Assert
        (await ReadItemsAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task WhenTheSonarrSeriesReadFails_QueuesNothing()
    {
        // Arrange
        await GivenAMisplacedFileAsync();
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Series>>(ApiClientErrors.RequestFailed));

        // Act
        await RunJobAsync();

        // Assert
        (await ReadItemsAsync()).Count.ShouldBe(1);
        await _sonarr.DidNotReceive().GetEpisodesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }
}
