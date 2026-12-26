using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Infrastructure.Ruv.Models;
using Ruvarr.Jobs;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;
using Ruvarr.TvdbSeriesLookup.Notifiers;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.RuvProgramRefreshJobTests;

public sealed class MovieCandidateRefresh
{
    private const int RuvProgramId = 37530;

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IRuvClient _ruv = Substitute.For<IRuvClient>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ProgramRefreshNotifier _syncQueue = new(TimeProvider.System);
    private readonly TvdbSeriesLookupNotifier _tvdbLookupQueue = new();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly string _databaseName = Guid.NewGuid().ToString();

    public MovieCandidateRefresh()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settingsStore.Current.Returns(new RuvarrSettings { IgnoredChannels = [] });
        _ruv.GetKidsTvAsync(Arg.Any<CancellationToken>()).Returns((RuvFeaturedTv?)null);
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .Options,
        _serviceProvider);

    private void FeedReturns(params RuvTvProgram[] programs) =>
        _ruv.GetFeaturedTv(Arg.Any<CancellationToken>())
            .Returns(new RuvFeaturedTvBuilder().WithPrograms(programs).Build());

    private async Task SeedAsync(RuvProgram program, CancellationToken cancellationToken)
    {
        using RuvarrDbContext seedContext = CreateDbContext();
        seedContext.Set<RuvProgram>().Add(program);
        await seedContext.SaveChangesAsync(cancellationToken);
    }

    private async Task RunRefreshAsync(CancellationToken cancellationToken)
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgramRefreshJob sut = new(
            NullLogger<RuvProgramRefreshJob>.Instance,
            _ruv,
            dbContext,
            _settingsStore,
            _syncQueue,
            _tvdbLookupQueue,
            new DomainEventBroadcaster());
        await sut.Execute(_context, cancellationToken);
    }

    private async Task<RuvProgram> StoredProgramAsync(CancellationToken cancellationToken)
    {
        using RuvarrDbContext assertContext = CreateDbContext();
        return await assertContext.Set<RuvProgram>().SingleAsync(x => x.RuvId == RuvProgramId, cancellationToken);
    }

    private static RuvTvProgram SingleEpisodeProgram(params string?[] categories) =>
        new RuvTvProgramBuilder()
            .WithId(RuvProgramId)
            .WithTitle("Aleinn heima")
            .WithMultipleEpisodes(false)
            .WithCategories(categories)
            .Build();

    private static RuvTvProgram SingleEpisodeProgramWithoutCategories() =>
        new RuvTvProgramBuilder()
            .WithId(RuvProgramId)
            .WithTitle("Aleinn heima")
            .WithMultipleEpisodes(false)
            .Build();

    [Theory]
    [InlineData("kvikmyndir")]
    [InlineData("heimildarefni")]
    public async Task NewCandidate_IsStoredAsMovieCandidateAndEnqueuedForEpisodeSync(string category)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        FeedReturns(SingleEpisodeProgram(category));

        // Act
        await RunRefreshAsync(cancellationToken);

        // Assert
        (await StoredProgramAsync(cancellationToken)).IsMovieCandidate.ShouldBeTrue();
        _syncQueue.Items.ShouldContain(x => x.RuvId == RuvProgramId);
    }

    [Fact]
    public async Task NewCandidate_IsNotEnqueuedForTvdbLookup()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        FeedReturns(SingleEpisodeProgram("kvikmyndir"));

        // Act
        await RunRefreshAsync(cancellationToken);

        // Assert
        _tvdbLookupQueue.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task ProgramWithoutCategories_IsNotCandidateAndNotEnqueued()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        FeedReturns(SingleEpisodeProgramWithoutCategories());

        // Act
        await RunRefreshAsync(cancellationToken);

        // Assert
        (await StoredProgramAsync(cancellationToken)).IsMovieCandidate.ShouldBeFalse();
        _syncQueue.Items.ShouldNotContain(x => x.RuvId == RuvProgramId);
    }

    [Fact]
    public async Task ProgramWithEmptyCategories_IsNotCandidateAndNotEnqueued()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        FeedReturns(SingleEpisodeProgram());

        // Act
        await RunRefreshAsync(cancellationToken);

        // Assert
        (await StoredProgramAsync(cancellationToken)).IsMovieCandidate.ShouldBeFalse();
        _syncQueue.Items.ShouldNotContain(x => x.RuvId == RuvProgramId);
    }

    [Fact]
    public async Task ExistingProgram_BecomesCandidate_WhenRuvAddsMovieCategory()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedAsync(new RuvProgramBuilder().WithRuvId(RuvProgramId).Build(), cancellationToken);
        FeedReturns(SingleEpisodeProgram("kvikmyndir"));

        // Act
        await RunRefreshAsync(cancellationToken);

        // Assert
        (await StoredProgramAsync(cancellationToken)).IsMovieCandidate.ShouldBeTrue();
        _syncQueue.Items.ShouldContain(x => x.RuvId == RuvProgramId);
    }

    [Fact]
    public async Task ExistingCandidate_LosesFlagButKeepsEpisodeAndMovie_WhenRuvDropsCategory()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RuvProgram program = new RuvProgramBuilder().WithRuvId(RuvProgramId).WithMovieCandidate().Build();
        program.MatchTmdb(new TmdbMovieBuilder().Build());
        program.TryAddEpisode("ep-1", new Uri("https://ruv.is/ep-1.m3u8"), "Aleinn heima", string.Empty, DateTime.UtcNow, TimeSpan.FromMinutes(98));
        await SeedAsync(program, cancellationToken);
        FeedReturns(SingleEpisodeProgram("menning"));

        // Act
        await RunRefreshAsync(cancellationToken);

        // Assert
        RuvProgram stored = await StoredProgramAsync(cancellationToken);
        stored.IsMovieCandidate.ShouldBeFalse();
        stored.Episodes.ShouldHaveSingleItem();
        stored.Movie.ShouldNotBeNull();
    }

    [Fact]
    public async Task ExistingCandidate_LosesFlag_WhenRuvFlipsToMultiEpisode()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedAsync(new RuvProgramBuilder().WithRuvId(RuvProgramId).WithMovieCandidate().Build(), cancellationToken);
        FeedReturns(new RuvTvProgramBuilder().WithId(RuvProgramId).WithMultipleEpisodes(true).WithCategories("kvikmyndir").Build());

        // Act
        await RunRefreshAsync(cancellationToken);

        // Assert
        RuvProgram stored = await StoredProgramAsync(cancellationToken);
        stored.IsMovieCandidate.ShouldBeFalse();
        stored.HasMultipleEpisodes.ShouldBeTrue();
    }

    [Theory]
    [InlineData(true, "kvikmyndir")]
    [InlineData(true, "kvikmyndir", "heimildarefni")]
    [InlineData(false, "heimildarefni")]
    public async Task NewProgram_StoresFilmFlagFromCategories(bool expected, params string[] categories)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        FeedReturns(SingleEpisodeProgram(categories));

        // Act
        await RunRefreshAsync(cancellationToken);

        // Assert
        (await StoredProgramAsync(cancellationToken)).IsFilm.ShouldBe(expected);
    }

    [Fact]
    public async Task ExistingProgram_BecomesFilm_WhenRuvAddsFilmCategory()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedAsync(new RuvProgramBuilder().WithRuvId(RuvProgramId).WithMovieCandidate().Build(), cancellationToken);
        FeedReturns(SingleEpisodeProgram("kvikmyndir"));

        // Act
        await RunRefreshAsync(cancellationToken);

        // Assert
        (await StoredProgramAsync(cancellationToken)).IsFilm.ShouldBeTrue();
    }

    [Fact]
    public async Task ExistingFilm_LosesFlag_WhenRuvDropsFilmCategory()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedAsync(new RuvProgramBuilder().WithRuvId(RuvProgramId).WithMovieCandidate().WithFilm().Build(), cancellationToken);
        FeedReturns(SingleEpisodeProgram("heimildarefni"));

        // Act
        await RunRefreshAsync(cancellationToken);

        // Assert
        (await StoredProgramAsync(cancellationToken)).IsFilm.ShouldBeFalse();
    }

    [Fact]
    public async Task SingleEpisodeProgramWithTmdbMatch_IsEnqueuedForEpisodeSync()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RuvProgram program = new RuvProgramBuilder().WithRuvId(RuvProgramId).Build();
        program.MatchTmdb(new TmdbMovieBuilder().Build());
        await SeedAsync(program, cancellationToken);
        FeedReturns(SingleEpisodeProgramWithoutCategories());

        // Act
        await RunRefreshAsync(cancellationToken);

        // Assert
        _syncQueue.Items.ShouldContain(x => x.RuvId == RuvProgramId);
    }

    [Fact]
    public async Task KnownCandidateAbsentFromFeed_IsEnqueuedForEpisodeSync()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedAsync(new RuvProgramBuilder().WithRuvId(RuvProgramId).WithMovieCandidate().Build(), cancellationToken);
        FeedReturns(new RuvTvProgramBuilder().WithId(1).Build());

        // Act
        await RunRefreshAsync(cancellationToken);

        // Assert
        _syncQueue.Items.ShouldContain(x => x.RuvId == RuvProgramId);
    }

    [Fact]
    public async Task KnownProgramWithTmdbMatchAbsentFromFeed_IsEnqueuedForEpisodeSync()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RuvProgram program = new RuvProgramBuilder().WithRuvId(RuvProgramId).Build();
        program.MatchTmdb(new TmdbMovieBuilder().Build());
        await SeedAsync(program, cancellationToken);
        FeedReturns(new RuvTvProgramBuilder().WithId(1).Build());

        // Act
        await RunRefreshAsync(cancellationToken);

        // Assert
        _syncQueue.Items.ShouldContain(x => x.RuvId == RuvProgramId);
    }
}
