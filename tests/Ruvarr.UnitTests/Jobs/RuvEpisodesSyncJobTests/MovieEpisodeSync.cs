using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Infrastructure.Ruv.Models;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.Jobs;
using Ruvarr.ProgramRefreshQueue;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Events;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.RuvEpisodesSyncJobTests;

public sealed class MovieEpisodeSync
{
    private const int RuvProgramId = 37530;
    private const string RuvEpisodeId = "37530-1";
    private const string ProgramName = "Aleinn heima";
    private const int DurationSeconds = 5880;
    private static readonly Uri EpisodeUri = new("https://ruv.is/aleinn-heima-1.m3u8");
    private static readonly DateTime FirstRun = new(2023, 12, 24, 21, 0, 0, DateTimeKind.Utc);

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IRuvClient _ruv = Substitute.For<IRuvClient>();
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly ProgramRefreshNotifier _syncQueue = new(TimeProvider.System);
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly RecordingHandler<EpisodeMissingEvent> _missingHandler = new();
    private readonly RecordingHandler<EpisodeAddedToMatchedProgramEvent> _addedToMatchedHandler = new();
    private readonly string _databaseName = Guid.NewGuid().ToString();

    public MovieEpisodeSync()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _serviceProvider.GetService(typeof(IEnumerable<IDomainEventHandler<EpisodeMissingEvent>>))
            .Returns(new IDomainEventHandler<EpisodeMissingEvent>[] { _missingHandler });
        _serviceProvider.GetService(typeof(IEnumerable<IDomainEventHandler<EpisodeAddedToMatchedProgramEvent>>))
            .Returns(new IDomainEventHandler<EpisodeAddedToMatchedProgramEvent>[] { _addedToMatchedHandler });
        _settingsStore.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key"));
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Series>>([SonarrSeriesBuilder.Build(42, 9001)]));

        RuvTvProgram apiResponse = new RuvTvProgramBuilder()
            .WithId(RuvProgramId)
            .WithMultipleEpisodes(false)
            .WithCategories("kvikmyndir")
            .WithEpisodes([new RuvTvEpisodeBuilder()
                .WithId(RuvEpisodeId)
                .WithTitle(null)
                .WithFile(EpisodeUri)
                .WithDuration(DurationSeconds)
                .WithFirstRun(FirstRun)
                .Build()])
            .Build();
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns((Result<RuvTvProgram>)apiResponse);
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .Options,
        _serviceProvider);

    private async Task SeedAsync(RuvProgram program, CancellationToken cancellationToken)
    {
        using RuvarrDbContext seedContext = CreateDbContext();
        seedContext.Set<RuvProgram>().Add(program);
        await seedContext.SaveChangesAsync(cancellationToken);
    }

    private async Task RunSyncAsync(CancellationToken cancellationToken)
    {
        _syncQueue.Enqueue(RuvProgramId, ProgramName);
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvEpisodesSyncJob sut = new(
            NullLogger<RuvEpisodesSyncJob>.Instance, _ruv, dbContext, _sonarr, _syncQueue, new DomainEventBroadcaster(), _settingsStore, Substitute.For<IRadarrClient>(), new ProgramRefreshFailures());
        await sut.Execute(_context, cancellationToken);
    }

    private async Task<List<RuvEpisode>> StoredEpisodesAsync(CancellationToken cancellationToken)
    {
        using RuvarrDbContext assertContext = CreateDbContext();
        return await assertContext.Set<RuvEpisode>().ToListAsync(cancellationToken);
    }

    [Fact]
    public async Task MovieCandidate_SyncsItsSingleEpisode()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedAsync(new RuvProgramBuilder().WithRuvId(RuvProgramId).WithName(ProgramName).WithMovieCandidate().Build(), cancellationToken);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        RuvEpisode episode = (await StoredEpisodesAsync(cancellationToken)).ShouldHaveSingleItem();
        episode.ShouldSatisfyAllConditions(
            () => episode.RuvId.ShouldBe(RuvEpisodeId),
            () => episode.Uri.ShouldBe(EpisodeUri),
            () => episode.Title.ShouldBe(ProgramName),
            () => episode.Duration.ShouldBe(TimeSpan.FromSeconds(DurationSeconds)),
            () => episode.FirstRun.ShouldBe(FirstRun));
    }

    [Fact]
    public async Task SingleEpisodeProgramWithTmdbMatch_SyncsItsEpisode()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RuvProgram program = new RuvProgramBuilder().WithRuvId(RuvProgramId).WithName(ProgramName).Build();
        program.MatchTmdb(new TmdbMovieBuilder().Build());
        await SeedAsync(program, cancellationToken);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        RuvEpisode episode = (await StoredEpisodesAsync(cancellationToken)).ShouldHaveSingleItem();
        episode.ShouldSatisfyAllConditions(
            () => episode.RuvId.ShouldBe(RuvEpisodeId),
            () => episode.Uri.ShouldBe(EpisodeUri),
            () => episode.Title.ShouldBe(ProgramName),
            () => episode.Duration.ShouldBe(TimeSpan.FromSeconds(DurationSeconds)),
            () => episode.FirstRun.ShouldBe(FirstRun));
    }

    [Fact]
    public async Task SingleEpisodeProgramNotCandidateAndUnmatched_SyncsNothing()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedAsync(new RuvProgramBuilder().WithRuvId(RuvProgramId).WithName(ProgramName).Build(), cancellationToken);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        (await StoredEpisodesAsync(cancellationToken)).ShouldBeEmpty();
        await _ruv.DidNotReceive().GetProgramAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MovieCandidate_ReadsNoSonarrEpisodeStatusAndRaisesNoTvdbOrMissingEvents()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedAsync(new RuvProgramBuilder().WithRuvId(RuvProgramId).WithName(ProgramName).WithMovieCandidate().Build(), cancellationToken);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        (await StoredEpisodesAsync(cancellationToken)).ShouldHaveSingleItem();
        await _sonarr.DidNotReceive().GetEpisodesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await _sonarr.DidNotReceive().GetMissingEpisodesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        _missingHandler.Events.ShouldBeEmpty();
        _addedToMatchedHandler.Events.ShouldBeEmpty();
    }

    private sealed class RecordingHandler<TEvent> : IDomainEventHandler<TEvent>
        where TEvent : IDomainEvent
    {
        public List<TEvent> Events { get; } = [];

        public Task Handle(TEvent @event, CancellationToken cancellationToken)
        {
            Events.Add(@event);
            return Task.CompletedTask;
        }
    }
}
