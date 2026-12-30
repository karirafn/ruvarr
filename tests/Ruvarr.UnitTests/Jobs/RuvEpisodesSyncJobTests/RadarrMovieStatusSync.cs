using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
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

public sealed class RadarrMovieStatusSync
{
    private const int RuvProgramId = 37530;
    private const int SiblingProgramId = 41000;
    private const string RuvEpisodeId = "37530-1";
    private const int TmdbId = 771;

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IRuvClient _ruv = Substitute.For<IRuvClient>();
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly IRadarrClient _radarr = Substitute.For<IRadarrClient>();
    private readonly ProgramRefreshNotifier _syncQueue = new(TimeProvider.System);
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly RecordingHandler _movieMissingHandler = new();
    private readonly string _databaseName = Guid.NewGuid().ToString();

    public RadarrMovieStatusSync()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _serviceProvider.GetService(typeof(IEnumerable<IDomainEventHandler<MovieMissingEvent>>))
            .Returns(new IDomainEventHandler<MovieMissingEvent>[] { _movieMissingHandler });
        GivenRadarrConfigured(true);
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Series>>([SonarrSeriesBuilder.Build(42, 9001)]));
        GivenRadarrReports(hasFile: false, onMissingList: true);

        RuvTvProgram apiResponse = new RuvTvProgramBuilder()
            .WithId(RuvProgramId)
            .WithMultipleEpisodes(false)
            .WithCategories("kvikmyndir")
            .WithEpisodes([new RuvTvEpisodeBuilder()
                .WithId(RuvEpisodeId)
                .WithTitle("Aleinn heima")
                .WithDuration(5880)
                .WithFirstRun(new DateTime(2025, 12, 24, 21, 0, 0, DateTimeKind.Utc))
                .Build()])
            .Build();
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns((Result<RuvTvProgram>)apiResponse);
    }

    private void GivenRadarrConfigured(bool configured) =>
        _settingsStore.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr",
            SonarrApiKey: "key",
            RadarrBaseAddress: configured ? "http://radarr:7878" : "",
            RadarrApiKey: configured ? "radarr-key" : ""));

    private void GivenRadarrReports(bool hasFile, bool onMissingList)
    {
        RadarrMovie movie = new(12, TmdbId, hasFile, Monitored: true, IsAvailable: true);
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrMovie>>([movie]));
        _radarr.GetMissingMoviesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyCollection<RadarrMovie>>(onMissingList ? [movie] : []));
    }

    private void GivenRadarrReadFails() =>
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrMovie>>(ApiClientErrors.RequestFailed));

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .Options,
        _serviceProvider);

    private static TmdbMovie MovieWithStatus(RadarrMovieStatus status)
    {
        TmdbMovie movie = new TmdbMovieBuilder().WithId(TmdbId).Build();
        movie.UpdateRadarrStatus(RadarrMovieLookup.Held(status));
        movie.ClearDomainEvents();
        return movie;
    }

    private async Task<RuvProgram> SeedMatchedProgramAsync(TmdbMovie movie, CancellationToken cancellationToken)
    {
        using RuvarrDbContext seedContext = CreateDbContext();
        RuvProgram program = new RuvProgramBuilder().WithRuvId(RuvProgramId).WithMovieCandidate().Build();
        program.MatchTmdb(movie);
        seedContext.Set<RuvProgram>().Add(program);
        await seedContext.SaveChangesAsync(cancellationToken);
        return program;
    }

    private async Task RunSyncAsync(CancellationToken cancellationToken)
    {
        _movieMissingHandler.Events.Clear();
        _syncQueue.Enqueue(RuvProgramId, "Aleinn heima");
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvEpisodesSyncJob sut = new(
            NullLogger<RuvEpisodesSyncJob>.Instance, _ruv, dbContext, _sonarr, _syncQueue, new DomainEventBroadcaster(), _settingsStore, _radarr, new ProgramRefreshFailures());
        await sut.Execute(_context, cancellationToken);
    }

    private async Task<RadarrMovieStatus> StoredStatusAsync(CancellationToken cancellationToken)
    {
        using RuvarrDbContext assertContext = CreateDbContext();
        return (await assertContext.Set<TmdbMovie>().SingleAsync(cancellationToken)).RadarrStatus;
    }

    private async Task<bool> StoredIsInRadarrAsync(CancellationToken cancellationToken)
    {
        using RuvarrDbContext assertContext = CreateDbContext();
        return (await assertContext.Set<TmdbMovie>().SingleAsync(cancellationToken)).IsInRadarr;
    }

    private async Task<List<DownloadQueueItem>> StoredItemsAsync(CancellationToken cancellationToken)
    {
        using RuvarrDbContext assertContext = CreateDbContext();
        return await assertContext.Set<DownloadQueueItem>().Include(x => x.Episode).ToListAsync(cancellationToken);
    }

    [Fact]
    public async Task Sync_RefreshesTheStoredRadarrMovieStatus()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedMatchedProgramAsync(MovieWithStatus(RadarrMovieStatus.Missing), cancellationToken);
        GivenRadarrReports(hasFile: true, onMissingList: false);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        (await StoredStatusAsync(cancellationToken)).ShouldBe(RadarrMovieStatus.Downloaded);
    }

    [Fact]
    public async Task Sync_RefreshesTheRadarrStatusAndQueuesTheMissingMovie_WhenTheSonarrSeriesReadFails()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedMatchedProgramAsync(MovieWithStatus(RadarrMovieStatus.NotTracked), cancellationToken);
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Series>>(ApiClientErrors.RequestFailed));

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        (await StoredStatusAsync(cancellationToken)).ShouldBe(RadarrMovieStatus.Missing);
        (await StoredItemsAsync(cancellationToken)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Sync_RaisesMovieMissingEvent_OnATransitionIntoMissing()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedMatchedProgramAsync(MovieWithStatus(RadarrMovieStatus.NotTracked), cancellationToken);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        _movieMissingHandler.Events.ShouldHaveSingleItem().Movie.TmdbId.ShouldBe(TmdbId);
    }

    [Fact]
    public async Task Sync_KeepsTheStoredStatus_WhenTheRadarrReadFails()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedMatchedProgramAsync(MovieWithStatus(RadarrMovieStatus.Downloaded), cancellationToken);
        GivenRadarrReadFails();

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        (await StoredStatusAsync(cancellationToken)).ShouldBe(RadarrMovieStatus.Downloaded);
    }

    [Fact]
    public async Task Sync_StoresThatRadarrHoldsTheMovie_WhenItIsUnmonitored()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        TmdbMovie movie = new TmdbMovieBuilder().WithId(TmdbId).Build();
        await SeedMatchedProgramAsync(movie, cancellationToken);
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrMovie>>([new RadarrMovie(12, TmdbId, HasFile: false, Monitored: false, IsAvailable: true)]));

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        (await StoredStatusAsync(cancellationToken)).ShouldBe(RadarrMovieStatus.NotTracked);
        (await StoredIsInRadarrAsync(cancellationToken)).ShouldBeTrue();
    }

    [Fact]
    public async Task Sync_StoresThatRadarrDoesNotHoldTheMovie_WhenRadarrLacksIt()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedMatchedProgramAsync(MovieWithStatus(RadarrMovieStatus.NotTracked), cancellationToken);
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrMovie>>([]));

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        (await StoredIsInRadarrAsync(cancellationToken)).ShouldBeFalse();
    }

    [Fact]
    public async Task Sync_KeepsWhetherRadarrHoldsTheMovie_WhenTheRadarrReadFails()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedMatchedProgramAsync(MovieWithStatus(RadarrMovieStatus.Downloaded), cancellationToken);
        GivenRadarrReadFails();

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        (await StoredIsInRadarrAsync(cancellationToken)).ShouldBeTrue();
    }

    [Fact]
    public async Task Sync_ReadsNothingFromRadarrAndQueuesNothing_WhenRadarrIsNotConfigured()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        GivenRadarrConfigured(false);
        await SeedMatchedProgramAsync(MovieWithStatus(RadarrMovieStatus.Missing), cancellationToken);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        _radarr.ReceivedCalls().ShouldBeEmpty();
        (await StoredItemsAsync(cancellationToken)).ShouldBeEmpty();
    }

    [Fact]
    public async Task MissingMovieWhoseEpisodeIsSyncedLater_QueuesThatEpisode()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedMatchedProgramAsync(MovieWithStatus(RadarrMovieStatus.Missing), cancellationToken);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        DownloadQueueItem item = (await StoredItemsAsync(cancellationToken)).ShouldHaveSingleItem();
        item.Episode.RuvId.ShouldBe(RuvEpisodeId);
        item.Status.ShouldBe(DownloadQueueStatus.Pending);
        _movieMissingHandler.Events.ShouldBeEmpty();
    }

    [Fact]
    public async Task MissingMovieWithAnyItemOnAnyOfItsPrograms_QueuesNothing()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        TmdbMovie movie = MovieWithStatus(RadarrMovieStatus.Missing);
        await SeedMatchedProgramAsync(movie, cancellationToken);
        using (RuvarrDbContext seedContext = CreateDbContext())
        {
            TmdbMovie stored = await seedContext.Set<TmdbMovie>().SingleAsync(cancellationToken);
            RuvProgram sibling = new RuvProgramBuilder().WithRuvId(SiblingProgramId).WithMovieCandidate().Build();
            sibling.TryAddEpisode("41000-1", new Uri("https://example.test/old"), "Aleinn heima", "", new DateTime(2022, 12, 24, 21, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(98));
            sibling.MatchTmdb(stored);
            seedContext.Set<RuvProgram>().Add(sibling);
            seedContext.Set<DownloadQueueItem>().Add(new DownloadQueueItemBuilder().WithEpisode(sibling.Episodes[0]).Exhausted().Build());
            await seedContext.SaveChangesAsync(cancellationToken);
        }

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        (await StoredItemsAsync(cancellationToken)).ShouldHaveSingleItem().Episode.RuvId.ShouldBe("41000-1");
    }

    [Fact]
    public async Task MissingMovieWithAnOlderPlainVersion_QueuesThePlainOne()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        TmdbMovie movie = MovieWithStatus(RadarrMovieStatus.Missing);
        using (RuvarrDbContext seedContext = CreateDbContext())
        {
            RuvProgram english = new RuvProgramBuilder().WithRuvId(RuvProgramId).WithName("Aleinn heima (with English subtitles)").WithMovieCandidate().Build();
            english.MatchTmdb(movie);
            RuvProgram plain = new RuvProgramBuilder().WithRuvId(SiblingProgramId).WithName("Aleinn heima").WithMovieCandidate().Build();
            plain.TryAddEpisode("41000-1", new Uri("https://example.test/old"), "Aleinn heima", "", new DateTime(2022, 12, 24, 21, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(98));
            plain.MatchTmdb(movie);
            seedContext.Set<RuvProgram>().AddRange(english, plain);
            await seedContext.SaveChangesAsync(cancellationToken);
        }

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        (await StoredItemsAsync(cancellationToken)).ShouldHaveSingleItem().Episode.RuvId.ShouldBe("41000-1");
    }

    [Fact]
    public async Task MovieNotMissing_QueuesNothing()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedMatchedProgramAsync(MovieWithStatus(RadarrMovieStatus.NotTracked), cancellationToken);
        GivenRadarrReports(hasFile: false, onMissingList: false);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        (await StoredItemsAsync(cancellationToken)).ShouldBeEmpty();
    }

    private sealed class RecordingHandler : IDomainEventHandler<MovieMissingEvent>
    {
        public List<MovieMissingEvent> Events { get; } = [];

        public Task Handle(MovieMissingEvent @event, CancellationToken cancellationToken)
        {
            Events.Add(@event);
            return Task.CompletedTask;
        }
    }
}