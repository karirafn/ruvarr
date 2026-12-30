using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.Tvdb;
using Ruvarr.Infrastructure.Tvdb.Models;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;
using Ruvarr.Testing.Logging;
using Ruvarr.TvdbEpisodeLookup.Jobs;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.TvdbEpisodeNumberCheckJobTests;

public sealed class Execute
{
    private readonly ITvdbClient _tvdb = Substitute.For<ITvdbClient>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();

    public Execute()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _context.CancellationToken.Returns(CancellationToken.None);
        _settingsStore.Current.Returns(new RuvarrSettings(TvdbApiKey: "test-key"));
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options,
        _serviceProvider);

    private TvdbEpisodeNumberCheckJob CreateJob(RuvarrDbContext dbContext) =>
        CreateJob(dbContext, NullLogger<TvdbEpisodeNumberCheckJob>.Instance);

    private TvdbEpisodeNumberCheckJob CreateJob(RuvarrDbContext dbContext, ILogger<TvdbEpisodeNumberCheckJob> logger) => new(
        logger,
        dbContext,
        _tvdb,
        _settingsStore);

    private static async Task<RuvProgram> AddProgramAsync(
        RuvarrDbContext dbContext, int ruvId, int seriesId, int tvdbId, int season, int number, MatchOrigin origin, string title = "Ep", string programName = "Series")
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(ruvId).WithName(programName).WithMultipleEpisodes().Build();
        program.MatchTvdb(TvdbSeries.Create(id: seriesId, name: "Series", slug: "series"));
        dbContext.Set<RuvProgram>().Add(program);

        RuvEpisode episode = RuvEpisode.Create(program, $"ep{ruvId}", new Uri("http://test.com"), title, "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        episode.Match(tvdbId: tvdbId, season: season, episode: number, sonarrStatuses: SonarrStatuses.NotTracked, origin: origin, hasIslTranslation: false);
        episode.ClearDomainEvents();
        dbContext.Set<RuvEpisode>().Add(episode);
        program.ClearDomainEvents();
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        program.CompleteMatchRecheck();
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return program;
    }

    private static SeriesData SeriesWith(int seriesId, params Episode[] episodes) =>
        new TvdbSeriesDataBuilder().WithId(seriesId).WithEpisodes(episodes).Build();

    private static Episode TvdbEpisode(int id, int season, int number, bool hasIsl = false) => new(
        Id: id, SeriesId: 42, Name: $"Episode {number}", Overview: "", Aired: "2025-01-01", Runtime: 30,
        NameTranslations: hasIsl ? ["isl"] : [], OverviewTranslations: [], Image: new Uri("http://example.com/img.jpg"),
        ImageType: 1, IsMovie: 0, Number: number, AbsoluteNumber: number, SeasonNumber: season,
        LastUpdated: "2025-01-01", FinaleType: null, Year: "2025", AirsAfterSeason: 0,
        AirsBeforeSeason: 0, AirsBeforeEpisode: 0);

    [Fact]
    public async Task DoesNothingWhenTvdbNotConfigured()
    {
        _settingsStore.Current.Returns(new RuvarrSettings(TvdbApiKey: ""));
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddProgramAsync(dbContext, 1, 42, 100, 1, 1, MatchOrigin.Automatic);

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        _ = _tvdb.DidNotReceive().GetSeriesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdatesStoredNumbersOfEveryProgramOfTheSeriesWithOneRead()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddProgramAsync(dbContext, 1, 42, 100, 1, 1, MatchOrigin.Automatic);
        await AddProgramAsync(dbContext, 2, 42, 101, 1, 2, MatchOrigin.Manual);
        _tvdb.GetSeriesAsync(42, Arg.Any<CancellationToken>())
            .Returns(SeriesWith(42, TvdbEpisode(100, 2, 5), TvdbEpisode(101, 2, 6)));

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        List<TvdbEpisode> links = await dbContext.Set<TvdbEpisode>().OrderBy(x => x.TvdbId).ToListAsync(TestContext.Current.CancellationToken);
        links.Select(x => (x.SeasonNumber, x.EpisodeNumber)).ShouldBe([(2, 5), (2, 6)]);
        await _tvdb.Received(1).GetSeriesAsync(42, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ChangesNothingAndContinuesWhenOneSeriesReturnsNoData()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddProgramAsync(dbContext, 1, 41, 100, 1, 1, MatchOrigin.Automatic);
        await AddProgramAsync(dbContext, 2, 42, 200, 1, 1, MatchOrigin.Automatic);
        _tvdb.GetSeriesAsync(41, Arg.Any<CancellationToken>()).Returns((SeriesData?)null);
        _tvdb.GetSeriesAsync(42, Arg.Any<CancellationToken>()).Returns(SeriesWith(42, TvdbEpisode(200, 3, 3)));

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        TvdbEpisode untouched = await dbContext.Set<TvdbEpisode>().SingleAsync(x => x.TvdbId == 100, TestContext.Current.CancellationToken);
        TvdbEpisode updated = await dbContext.Set<TvdbEpisode>().SingleAsync(x => x.TvdbId == 200, TestContext.Current.CancellationToken);
        (untouched.SeasonNumber, untouched.EpisodeNumber).ShouldBe((1, 1));
        (updated.SeasonNumber, updated.EpisodeNumber).ShouldBe((3, 3));
    }

    [Fact]
    public async Task ContinuesWhenOneSeriesThrows()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddProgramAsync(dbContext, 1, 41, 100, 1, 1, MatchOrigin.Automatic);
        await AddProgramAsync(dbContext, 2, 42, 200, 1, 1, MatchOrigin.Automatic);
        _tvdb.GetSeriesAsync(41, Arg.Any<CancellationToken>()).Returns<SeriesData?>(_ => throw new HttpRequestException("boom"));
        _tvdb.GetSeriesAsync(42, Arg.Any<CancellationToken>()).Returns(SeriesWith(42, TvdbEpisode(200, 3, 3)));

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        TvdbEpisode updated = await dbContext.Set<TvdbEpisode>().SingleAsync(x => x.TvdbId == 200, TestContext.Current.CancellationToken);
        updated.SeasonNumber.ShouldBe(3);
    }

    [Fact]
    public async Task ChangesNothingWhenEpisodeListIsEmpty()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgram program = await AddProgramAsync(dbContext, 1, 42, 100, 1, 1, MatchOrigin.Automatic);
        _tvdb.GetSeriesAsync(42, Arg.Any<CancellationToken>()).Returns(SeriesWith(42));

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        program.MatchRecheckRequested.ShouldBeFalse();
    }

    [Fact]
    public async Task RequestsRefreshWhenAutomaticLinkIsAbsent()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgram program = await AddProgramAsync(dbContext, 1, 42, 100, 1, 1, MatchOrigin.Automatic);
        _tvdb.GetSeriesAsync(42, Arg.Any<CancellationToken>()).Returns(SeriesWith(42, TvdbEpisode(999, 1, 9)));

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        RuvProgram reloaded = await dbContext.Set<RuvProgram>().SingleAsync(x => x.RuvId == program.RuvId, TestContext.Current.CancellationToken);
        reloaded.MatchRecheckRequested.ShouldBeTrue();
    }

    [Fact]
    public async Task DoesNotRequestRefreshWhenOnlyManualLinksAreAbsent()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgram program = await AddProgramAsync(dbContext, 1, 42, 100, 1, 1, MatchOrigin.Manual);
        _tvdb.GetSeriesAsync(42, Arg.Any<CancellationToken>()).Returns(SeriesWith(42, TvdbEpisode(999, 1, 9)));

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        RuvProgram reloaded = await dbContext.Set<RuvProgram>().SingleAsync(x => x.RuvId == program.RuvId, TestContext.Current.CancellationToken);
        reloaded.MatchRecheckRequested.ShouldBeFalse();
    }

    private const string StatedTitle = "Þáttur 3 af 10";

    private static async Task<RuvEpisode> ReloadEpisodeAsync(RuvarrDbContext dbContext) =>
        await dbContext.Set<RuvEpisode>().Include(x => x.TvdbEpisodes).SingleAsync(TestContext.Current.CancellationToken);

    private void ReturnsShortSeason(bool hasIsl) =>
        _tvdb.GetSeriesAsync(42, Arg.Any<CancellationToken>()).Returns(SeriesWith(42, TvdbEpisode(100, 1, 3, hasIsl)));

    [Fact]
    public async Task UnmatchesTooShortSeasonLinkWithoutIslTranslationAndSkipsTranslationRequest()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddProgramAsync(dbContext, 1, 42, 100, 1, 3, MatchOrigin.Automatic, StatedTitle);
        ReturnsShortSeason(hasIsl: false);

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        (await ReloadEpisodeAsync(dbContext)).TvdbEpisodes.ShouldBeEmpty();
        await _tvdb.DidNotReceive().GetEpisodeTranslationAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SchedulesLookupForUnmatchedEpisode()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddProgramAsync(dbContext, 1, 42, 100, 1, 3, MatchOrigin.Automatic, StatedTitle);
        ReturnsShortSeason(hasIsl: false);

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        (await ReloadEpisodeAsync(dbContext)).NextLookup.ShouldNotBeNull();
    }

    [Fact]
    public async Task RequestsNoRefreshWhenUnmatchingTooShortSeasonLink()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgram program = await AddProgramAsync(dbContext, 1, 42, 100, 1, 3, MatchOrigin.Automatic, StatedTitle);
        ReturnsShortSeason(hasIsl: false);

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        RuvProgram reloaded = await dbContext.Set<RuvProgram>().SingleAsync(x => x.RuvId == program.RuvId, TestContext.Current.CancellationToken);
        reloaded.MatchRecheckRequested.ShouldBeFalse();
    }

    [Fact]
    public async Task UnmatchesWhenIslTitleDiffersFromRuvTitleWithOneTranslationRequest()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddProgramAsync(dbContext, 1, 42, 100, 1, 3, MatchOrigin.Automatic, StatedTitle);
        ReturnsShortSeason(hasIsl: true);
        _tvdb.GetEpisodeTranslationAsync(100, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new EpisodeTranslation("Annar titill", "", "isl", true));

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        (await ReloadEpisodeAsync(dbContext)).TvdbEpisodes.ShouldBeEmpty();
        await _tvdb.Received(1).GetEpisodeTranslationAsync(100, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task KeepsLinkWhenIslTitleMatchesRuvTitle()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddProgramAsync(dbContext, 1, 42, 100, 1, 3, MatchOrigin.Automatic, StatedTitle);
        ReturnsShortSeason(hasIsl: true);
        _tvdb.GetEpisodeTranslationAsync(100, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new EpisodeTranslation(StatedTitle, "", "isl", true));

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        (await ReloadEpisodeAsync(dbContext)).TvdbEpisodes.Count.ShouldBe(1);
    }

    [Fact]
    public async Task KeepsLinkWhenTranslationRequestReturnsNull()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddProgramAsync(dbContext, 1, 42, 100, 1, 3, MatchOrigin.Automatic, StatedTitle);
        ReturnsShortSeason(hasIsl: true);
        _tvdb.GetEpisodeTranslationAsync(100, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((EpisodeTranslation?)null);

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        (await ReloadEpisodeAsync(dbContext)).TvdbEpisodes.Count.ShouldBe(1);
    }

    [Fact]
    public async Task KeepsLinkWhenTranslationNameIsNull()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddProgramAsync(dbContext, 1, 42, 100, 1, 3, MatchOrigin.Automatic, StatedTitle);
        ReturnsShortSeason(hasIsl: true);
        _tvdb.GetEpisodeTranslationAsync(100, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new EpisodeTranslation(null!, "", "isl", true));

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        (await ReloadEpisodeAsync(dbContext)).TvdbEpisodes.Count.ShouldBe(1);
    }

    [Fact]
    public async Task KeepsLinkWithoutTranslationRequestWhenSeasonIsLongEnough()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddProgramAsync(dbContext, 1, 42, 100, 1, 3, MatchOrigin.Automatic, "Þáttur 3 af 3");
        _tvdb.GetSeriesAsync(42, Arg.Any<CancellationToken>()).Returns(SeriesWith(
            42, TvdbEpisode(100, 1, 3, hasIsl: true), TvdbEpisode(101, 1, 1), TvdbEpisode(102, 1, 2)));

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        (await ReloadEpisodeAsync(dbContext)).TvdbEpisodes.Count.ShouldBe(1);
        await _tvdb.DidNotReceive().GetEpisodeTranslationAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task KeepsManualLinkInTooShortSeason()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddProgramAsync(dbContext, 1, 42, 100, 1, 3, MatchOrigin.Manual, StatedTitle);
        ReturnsShortSeason(hasIsl: false);

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        (await ReloadEpisodeAsync(dbContext)).TvdbEpisodes.Count.ShouldBe(1);
    }

    [Fact]
    public async Task KeepsLinkOfProgramWithDeclaredSeason()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddProgramAsync(dbContext, 1, 42, 100, 1, 3, MatchOrigin.Automatic, StatedTitle, "Series II");
        ReturnsShortSeason(hasIsl: false);

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        (await ReloadEpisodeAsync(dbContext)).TvdbEpisodes.Count.ShouldBe(1);
    }

    [Fact]
    public async Task LogsWarningWithEpisodePreviousLabelAndNewestDownloadStatusWhenUnmatching()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgram program = await AddProgramAsync(dbContext, 1, 42, 100, 1, 3, MatchOrigin.Automatic, StatedTitle);
        DownloadQueueItem download = DownloadQueueItem.Create(program.Episodes.Single());
        download.MarkDownloaded();
        dbContext.Set<DownloadQueueItem>().Add(download);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        ReturnsShortSeason(hasIsl: false);
        RecordingLogger<TvdbEpisodeNumberCheckJob> logger = new();

        await CreateJob(dbContext, logger).Execute(_context, TestContext.Current.CancellationToken);

        logger.Entries.ShouldContain((LogLevel.Warning,
            "TVDB episode number check unmatched RÚV episode Series - Þáttur 3 af 10 from S01E03; download status: Complete"));
    }

    [Fact]
    public async Task LogsNoneAsDownloadStatusWhenUnmatchedEpisodeHasNoDownload()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        await AddProgramAsync(dbContext, 1, 42, 100, 1, 3, MatchOrigin.Automatic, StatedTitle);
        ReturnsShortSeason(hasIsl: false);
        RecordingLogger<TvdbEpisodeNumberCheckJob> logger = new();

        await CreateJob(dbContext, logger).Execute(_context, TestContext.Current.CancellationToken);

        logger.Entries.ShouldContain(e =>
            e.Level == LogLevel.Warning && e.Message.Contains("download status: None"));
    }

    [Fact]
    public async Task KeepsLinkInTooShortSeasonWhenItsEpisodeAiredOnTheFirstRunDate()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgram program = await AddProgramAsync(dbContext, 1, 42, 100, 1, 3, MatchOrigin.Automatic, StatedTitle);
        string firstRunDate = program.Episodes[0].FirstRun.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        _tvdb.GetSeriesAsync(42, Arg.Any<CancellationToken>())
            .Returns(SeriesWith(42, TvdbEpisode(100, 1, 3) with { Aired = firstRunDate }));

        await CreateJob(dbContext).Execute(_context, TestContext.Current.CancellationToken);

        (await ReloadEpisodeAsync(dbContext)).TvdbEpisodes.Count.ShouldBe(1);
    }
}
