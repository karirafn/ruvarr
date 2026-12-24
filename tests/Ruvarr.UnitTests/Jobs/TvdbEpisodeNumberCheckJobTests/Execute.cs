using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Infrastructure.Tvdb;
using Ruvarr.Infrastructure.Tvdb.Models;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;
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

    private TvdbEpisodeNumberCheckJob CreateJob(RuvarrDbContext dbContext) => new(
        NullLogger<TvdbEpisodeNumberCheckJob>.Instance,
        dbContext,
        _tvdb,
        _settingsStore);

    private static async Task<RuvProgram> AddProgramAsync(
        RuvarrDbContext dbContext, int ruvId, int seriesId, int tvdbId, int season, int number, MatchOrigin origin)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(ruvId).WithMultipleEpisodes().Build();
        program.MatchTvdb(TvdbSeries.Create(id: seriesId, name: "Series", slug: "series"));
        dbContext.Set<RuvProgram>().Add(program);

        RuvEpisode episode = RuvEpisode.Create(program, $"ep{ruvId}", new Uri("http://test.com"), "Ep", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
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

    private static Episode TvdbEpisode(int id, int season, int number) => new(
        Id: id, SeriesId: 42, Name: $"Episode {number}", Overview: "", Aired: "2025-01-01", Runtime: 30,
        NameTranslations: [], OverviewTranslations: [], Image: new Uri("http://example.com/img.jpg"),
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
}
