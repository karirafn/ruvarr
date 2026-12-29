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
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.RuvEpisodesSyncJobTests;

public sealed class GetProgramFailureKeepsProgram
{
    private const int RuvProgramId = 77;
    private const string ExistingEpisodeId = "ep-existing";

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IRuvClient _ruv = Substitute.For<IRuvClient>();
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly ProgramRefreshNotifier _syncQueue = new(TimeProvider.System);
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly IRadarrClient _radarr = Substitute.For<IRadarrClient>();

    public GetProgramFailureKeepsProgram()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settingsStore.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key"));
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Series>>(Array.Empty<Series>()));
        _sonarr.GetMissingEpisodesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<MissingEpisode>());
    }

    private RuvarrDbContext CreateDbContext() => CreateDbContext(Guid.NewGuid().ToString());

    private RuvarrDbContext CreateDbContext(string databaseName) => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(databaseName)
            .Options,
        _serviceProvider);

    private RuvEpisodesSyncJob CreateJob(RuvarrDbContext dbContext) => new(
        NullLogger<RuvEpisodesSyncJob>.Instance,
        _ruv, dbContext, _sonarr, _syncQueue, new DomainEventBroadcaster(), _settingsStore, _radarr, new ProgramRefreshFailures());

    [Fact]
    public async Task WhenGetProgramAsyncReturnsRequestFailure_ProgramAndEpisodesUnchanged()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using RuvarrDbContext dbContext = CreateDbContext();

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(RuvProgramId)
            .WithMultipleEpisodes()
            .Build();

        program.TryAddEpisode(
            id: ExistingEpisodeId,
            uri: new Uri("http://ruv.is/ep1"),
            title: "Episode 1",
            description: "First",
            firstRun: DateTime.UtcNow,
            duration: TimeSpan.FromMinutes(30));

        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);

        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns(new Result<RuvTvProgram>(ApiClientErrors.RequestFailed));

        _syncQueue.Enqueue(RuvProgramId, "Test Program");

        RuvEpisodesSyncJob sut = CreateJob(dbContext);

        // Act
        await sut.Execute(_context, TestContext.Current.CancellationToken);

        // Assert — queue drained
        _syncQueue.Items.ShouldBeEmpty();

        // Assert — program and episode still in database
        List<RuvProgram> programs = await dbContext.Set<RuvProgram>().ToListAsync(cancellationToken);
        List<RuvEpisode> episodes = await dbContext.Set<RuvEpisode>().ToListAsync(cancellationToken);

        programs.ShouldHaveSingleItem();
        episodes.ShouldHaveSingleItem();
        episodes[0].RuvId.ShouldBe(ExistingEpisodeId);
    }

    [Fact]
    public async Task WhenGetProgramAsyncReturnsRequestFailure_SecondProgramInSameBatchStillProcesses()
    {
        // Arrange
        const int Program2RuvId = 78;
        const string Program2EpisodeId = "ep-p2";
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using RuvarrDbContext dbContext = CreateDbContext();

        RuvProgram program1 = new RuvProgramBuilder()
            .WithRuvId(RuvProgramId)
            .WithName("Program One")
            .WithMultipleEpisodes()
            .Build();

        RuvProgram program2 = new RuvProgramBuilder()
            .WithRuvId(Program2RuvId)
            .WithName("Program Two")
            .WithMultipleEpisodes()
            .Build();

        dbContext.Set<RuvProgram>().Add(program1);
        dbContext.Set<RuvProgram>().Add(program2);
        await dbContext.SaveChangesAsync(cancellationToken);

        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns(new Result<RuvTvProgram>(ApiClientErrors.RequestFailed));

        RuvTvEpisode program2Episode = new RuvTvEpisodeBuilder()
            .WithId(Program2EpisodeId)
            .WithTitle("Episode 1")
            .Build();

        RuvTvProgram program2ApiResponse = new RuvTvProgramBuilder()
            .WithId(Program2RuvId)
            .WithTitle("Program Two")
            .WithEpisodes([program2Episode])
            .Build();

        _ruv.GetProgramAsync(Program2RuvId, Arg.Any<CancellationToken>())
            .Returns(new Result<RuvTvProgram>(program2ApiResponse));

        _syncQueue.Enqueue(RuvProgramId, "Program One");
        _syncQueue.Enqueue(Program2RuvId, "Program Two");

        RuvEpisodesSyncJob sut = CreateJob(dbContext);

        // Act
        await sut.Execute(_context, TestContext.Current.CancellationToken);

        // Assert — queue fully drained
        _syncQueue.Items.ShouldBeEmpty();

        // Assert — program2's episode persisted
        List<RuvEpisode> episodes = await dbContext.Set<RuvEpisode>().ToListAsync(cancellationToken);
        episodes.ShouldContain(e => e.RuvId == Program2EpisodeId);
    }

    [Fact]
    public async Task WhenGetProgramAsyncReturnsNotFound_KeepsTheProgramAndAnEpisodeWithARunningDownload_AndStillUpdatesSonarrStatus()
    {
        // Arrange
        const int TvdbSeriesId = 9001;
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string databaseName = Guid.NewGuid().ToString();

        using (RuvarrDbContext seedContext = CreateDbContext(databaseName))
        {
            RuvProgram program = new RuvProgramBuilder().WithRuvId(RuvProgramId).WithMultipleEpisodes().Build();
            program.TryAddEpisode(ExistingEpisodeId, new Uri("http://ruv.is/ep1"), "Episode 1", "First", DateTime.UtcNow, TimeSpan.FromMinutes(30));
            program.TryAddEpisode("ep-other", new Uri("http://ruv.is/ep2"), "Episode 2", "Second", DateTime.UtcNow, TimeSpan.FromMinutes(30));
            program.MatchTvdb(new TvdbSeriesBuilder().WithId(TvdbSeriesId).Build());
            DownloadQueueItem item = DownloadQueueItem.Create(program.Episodes.Single(x => x.RuvId == ExistingEpisodeId));
            item.MarkDownloading();
            seedContext.Set<RuvProgram>().Add(program);
            seedContext.Set<DownloadQueueItem>().Add(item);
            await seedContext.SaveChangesAsync(cancellationToken);
        }

        Season incompleteSeason = new(1, true, new Statistics(1, 10, 10, 0, [], 0));
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Series>>([SonarrSeriesBuilder.Build(1, TvdbSeriesId, seasons: [incompleteSeason])]));
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns(new Result<RuvTvProgram>(ApiClientErrors.NotFound));
        _syncQueue.Enqueue(RuvProgramId, "Test Program");

        // Act
        using (RuvarrDbContext actContext = CreateDbContext(databaseName))
        {
            await CreateJob(actContext).Execute(_context, cancellationToken);
        }

        // Assert
        using RuvarrDbContext assertContext = CreateDbContext(databaseName);
        RuvProgram stored = (await assertContext.Set<RuvProgram>().ToListAsync(cancellationToken)).ShouldHaveSingleItem();
        stored.HasMissingEpisodes.ShouldBeTrue();
        List<RuvEpisode> episodes = await assertContext.Set<RuvEpisode>().ToListAsync(cancellationToken);
        episodes.ShouldHaveSingleItem().RuvId.ShouldBe(ExistingEpisodeId);
        (await assertContext.Set<DownloadQueueItem>().ToListAsync(cancellationToken))
            .ShouldHaveSingleItem().Status.ShouldBe(DownloadQueueStatus.Downloading);
    }

    [Fact]
    public async Task WhenGetProgramAsyncReturnsNotFound_KeepsTheMovieProgramWithARunningDownload_AndStillUpdatesRadarrStatus()
    {
        // Arrange
        const int TmdbId = 771;
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string databaseName = Guid.NewGuid().ToString();
        _settingsStore.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key",
            RadarrBaseAddress: "http://radarr:7878", RadarrApiKey: "radarr-key"));

        using (RuvarrDbContext seedContext = CreateDbContext(databaseName))
        {
            RuvProgram program = new RuvProgramBuilder().WithRuvId(RuvProgramId).WithMovieCandidate().Build();
            program.TryAddEpisode(ExistingEpisodeId, new Uri("http://ruv.is/ep1"), "Aleinn heima", "", DateTime.UtcNow, TimeSpan.FromMinutes(98));
            program.MatchTmdb(new TmdbMovieBuilder().WithId(TmdbId).Build());
            DownloadQueueItem item = DownloadQueueItem.Create(program.Episodes[0]);
            item.MarkDownloading();
            seedContext.Set<RuvProgram>().Add(program);
            seedContext.Set<DownloadQueueItem>().Add(item);
            await seedContext.SaveChangesAsync(cancellationToken);
        }

        RadarrMovie radarrMovie = new(12, TmdbId, HasFile: true, Monitored: true, IsAvailable: true);
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrMovie>>([radarrMovie]));
        _radarr.GetMissingMoviesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyCollection<RadarrMovie>>([]));
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns(new Result<RuvTvProgram>(ApiClientErrors.NotFound));
        _syncQueue.Enqueue(RuvProgramId, "Test Program");

        // Act
        using (RuvarrDbContext actContext = CreateDbContext(databaseName))
        {
            await CreateJob(actContext).Execute(_context, cancellationToken);
        }

        // Assert
        using RuvarrDbContext assertContext = CreateDbContext(databaseName);
        (await assertContext.Set<RuvProgram>().ToListAsync(cancellationToken)).ShouldHaveSingleItem();
        (await assertContext.Set<RuvEpisode>().ToListAsync(cancellationToken)).ShouldHaveSingleItem().RuvId.ShouldBe(ExistingEpisodeId);
        (await assertContext.Set<TmdbMovie>().SingleAsync(cancellationToken)).RadarrStatus.ShouldBe(RadarrMovieStatus.Downloaded);
    }
}
