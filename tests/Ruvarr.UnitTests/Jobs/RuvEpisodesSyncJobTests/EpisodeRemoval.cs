using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
using Ruvarr.Infrastructure.Radarr;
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

public sealed class EpisodeRemoval : IDisposable
{
    private const int RuvProgramId = 42;
    private const string KeptEpisodeId = "ep-1";
    private const string RemovedEpisodeId = "ep-2";

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IRuvClient _ruv = Substitute.For<IRuvClient>();
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly ProgramRefreshNotifier _syncQueue = new(TimeProvider.System);
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");
    private readonly string _downloadsRoot = Path.Combine(Path.GetTempPath(), $"ruvarr-{Guid.NewGuid()}");
    private readonly ProgramRefreshFailures _refreshFailures = new();
    private readonly RuvarrSettings _settings;

    public EpisodeRemoval()
    {
        _settings = new RuvarrSettings(SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key")
        {
            DownloadsRoot = _downloadsRoot,
        };
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _serviceProvider.GetService(typeof(IEnumerable<IDomainEventHandler<DownloadDismissedEvent>>))
            .Returns(_ => new IDomainEventHandler<DownloadDismissedEvent>[]
            {
                new DeleteDismissedDownloadFilesHandler(CreateDbContext(), new DownloadFileStore(NullLogger<DownloadFileStore>.Instance), _settingsStore),
            });
        _settingsStore.Current.Returns(_settings);
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Series>>(Array.Empty<Series>()));
        _sonarr.GetMissingEpisodesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<MissingEpisode>());
    }

    public enum DroppedItem
    {
        Queued,
        Interrupted,
        Downloading,
        Failed,
        Exhausted,
        Complete,
        AwaitingImport,
    }

    public void Dispose()
    {
        if (Directory.Exists(_downloadsRoot))
        {
            Directory.Delete(_downloadsRoot, recursive: true);
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_dbPath);
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .UseSnakeCaseNamingConvention()
            .Options,
        _serviceProvider);

    private RuvEpisodesSyncJob CreateJob(RuvarrDbContext dbContext) => new(
        NullLogger<RuvEpisodesSyncJob>.Instance,
        _ruv, dbContext, _sonarr, _syncQueue, new DomainEventBroadcaster(), _settingsStore, Substitute.For<IRadarrClient>(), _refreshFailures);

    [Fact]
    public async Task RemovesEpisode_WhenNoLongerInRuvApiResponse()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using (RuvarrDbContext seedContext = CreateDbContext())
        {
            await seedContext.Database.EnsureCreatedAsync(cancellationToken);

            RuvProgram program = new RuvProgramBuilder()
                .WithRuvId(RuvProgramId)
                .WithMultipleEpisodes()
                .Build();

            program.TryAddEpisode(
                id: KeptEpisodeId,
                uri: new Uri("http://ruv.is/ep1"),
                title: "Episode 1",
                description: "First",
                firstRun: DateTime.UtcNow,
                duration: TimeSpan.FromMinutes(30));

            program.TryAddEpisode(
                id: RemovedEpisodeId,
                uri: new Uri("http://ruv.is/ep2"),
                title: "Episode 2",
                description: "Second",
                firstRun: DateTime.UtcNow,
                duration: TimeSpan.FromMinutes(30));

            seedContext.Set<RuvProgram>().Add(program);
            await seedContext.SaveChangesAsync(cancellationToken);
        }

        RuvTvEpisode keptApiEpisode = new RuvTvEpisodeBuilder()
            .WithId(KeptEpisodeId)
            .WithTitle("Episode 1")
            .Build();

        RuvTvProgram apiResponse = new RuvTvProgramBuilder()
            .WithId(RuvProgramId)
            .WithEpisodes([keptApiEpisode])
            .Build();

        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns((Result<RuvTvProgram>)apiResponse);

        _syncQueue.Enqueue(RuvProgramId, "Test Program");

        using RuvarrDbContext actContext = CreateDbContext();
        RuvEpisodesSyncJob sut = CreateJob(actContext);

        // Act
        await sut.Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        using RuvarrDbContext assertContext = CreateDbContext();
        List<RuvEpisode> remaining = await assertContext.Set<RuvEpisode>().ToListAsync(cancellationToken);
        remaining.Count.ShouldBe(1);
        remaining[0].RuvId.ShouldBe(KeptEpisodeId);
    }

    [Fact]
    public async Task DeletesProgramAndEpisodes_WhenGetProgramAsyncReturnsNotFound()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using (RuvarrDbContext seedContext = CreateDbContext())
        {
            await seedContext.Database.EnsureCreatedAsync(cancellationToken);

            RuvProgram program = new RuvProgramBuilder()
                .WithRuvId(RuvProgramId)
                .WithMultipleEpisodes()
                .Build();

            program.TryAddEpisode(
                id: KeptEpisodeId,
                uri: new Uri("http://ruv.is/ep1"),
                title: "Episode 1",
                description: "First",
                firstRun: DateTime.UtcNow,
                duration: TimeSpan.FromMinutes(30));

            seedContext.Set<RuvProgram>().Add(program);
            await seedContext.SaveChangesAsync(cancellationToken);
        }

        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns(new Result<RuvTvProgram>(ApiClientErrors.NotFound));

        _syncQueue.Enqueue(RuvProgramId, "Test Program");

        using RuvarrDbContext actContext = CreateDbContext();
        RuvEpisodesSyncJob sut = CreateJob(actContext);

        // Act
        await sut.Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        using RuvarrDbContext assertContext = CreateDbContext();
        List<RuvProgram> programs = await assertContext.Set<RuvProgram>().ToListAsync(cancellationToken);
        List<RuvEpisode> episodes = await assertContext.Set<RuvEpisode>().ToListAsync(cancellationToken);

        programs.ShouldBeEmpty();
        episodes.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(DroppedItem.Interrupted)]
    [InlineData(DroppedItem.Failed)]
    [InlineData(DroppedItem.Exhausted)]
    public async Task KeepsDroppedEpisodeAndItsItem_WhenTheItemsFileIsInTheCompletedDirectory(DroppedItem state)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        DownloadQueueItem seeded = await SeedDroppedEpisodeAsync(state, cancellationToken);
        GivenCompletedFile(seeded);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        await AssertDroppedEpisodeKeptUnchangedAsync(seeded, cancellationToken);
    }

    [Fact]
    public async Task KeepsDroppedEpisodeAndItsItem_WhenItsCompleteItemAwaitsImport()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        DownloadQueueItem seeded = await SeedDroppedEpisodeAsync(DroppedItem.AwaitingImport, cancellationToken);
        GivenCompletedDirectory(DownloadKind.Episode);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        await AssertDroppedEpisodeKeptUnchangedAsync(seeded, cancellationToken);
    }

    [Fact]
    public async Task KeepsDroppedEpisodeAndItsItem_WhenItsItemIsDownloading()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        DownloadQueueItem seeded = await SeedDroppedEpisodeAsync(DroppedItem.Downloading, cancellationToken);
        GivenCompletedDirectory(DownloadKind.Episode);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        await AssertDroppedEpisodeKeptUnchangedAsync(seeded, cancellationToken);
    }

    [Theory]
    [InlineData(DroppedItem.Interrupted)]
    [InlineData(DroppedItem.Failed)]
    [InlineData(DroppedItem.Exhausted)]
    public async Task KeepsDroppedEpisodeAndItsItem_WhenTheCompletedDirectoryDoesNotExist(DroppedItem state)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        DownloadQueueItem seeded = await SeedDroppedEpisodeAsync(state, cancellationToken);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        Directory.Exists(DownloadFileStore.CompletedDirectory(_settings, DownloadKind.Episode)).ShouldBeFalse();
        await AssertDroppedEpisodeKeptUnchangedAsync(seeded, cancellationToken);
    }

    [Theory]
    [InlineData(DroppedItem.Failed)]
    [InlineData(DroppedItem.Exhausted)]
    public async Task DismissesTheFailedItemAndRemovesTheDroppedEpisode_WhenNoCompletedFileExists(DroppedItem state)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        DownloadQueueItem seeded = await SeedDroppedEpisodeAsync(state, cancellationToken);
        GivenCompletedDirectory(DownloadKind.Episode);
        (string incomplete, string sibling) = GivenIncompleteFiles(seeded);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        await AssertDroppedEpisodeRemovedAsync(cancellationToken);
        File.Exists(incomplete).ShouldBeFalse();
        File.Exists(sibling).ShouldBeFalse();
    }

    [Fact]
    public async Task DismissesTheFailedMovieItemAndRemovesTheDroppedEpisode_WhenNoCompletedFileExists()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        DownloadQueueItem seeded = await SeedDroppedEpisodeAsync(DroppedItem.Failed, cancellationToken, movie: true);
        GivenCompletedDirectory(DownloadKind.Movie);
        (string incomplete, string sibling) = GivenIncompleteFiles(seeded);
        _refreshFailures.Watch(RuvProgramId);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        _refreshFailures.Take(RuvProgramId).Any.ShouldBeFalse();
        await AssertDroppedEpisodeRemovedAsync(cancellationToken);
        File.Exists(incomplete).ShouldBeFalse();
        File.Exists(sibling).ShouldBeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(DroppedItem.Complete)]
    [InlineData(DroppedItem.Queued)]
    [InlineData(DroppedItem.Interrupted)]
    public async Task RemovesTheDroppedEpisode_WhenNoDownloadOfItIsUnsettled(DroppedItem? state)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedDroppedEpisodeAsync(state, cancellationToken);
        GivenCompletedDirectory(DownloadKind.Episode);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        await AssertDroppedEpisodeRemovedAsync(cancellationToken);
    }

    [Fact]
    public async Task RemovesAKeptEpisodeOnALaterSync_WhenItsImportWasConfirmed()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedDroppedEpisodeAsync(DroppedItem.AwaitingImport, cancellationToken);
        GivenCompletedDirectory(DownloadKind.Episode);
        await RunSyncAsync(cancellationToken);

        using (RuvarrDbContext confirmContext = CreateDbContext())
        {
            DownloadQueueItem item = await confirmContext.Set<DownloadQueueItem>().SingleAsync(cancellationToken);
            item.ClearAwaitingImport();
            await confirmContext.SaveChangesAsync(cancellationToken);
        }

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        await AssertDroppedEpisodeRemovedAsync(cancellationToken);
    }

    [Fact]
    public async Task RemovesAKeptEpisodeOnALaterSync_WhenItsItemWasDismissed()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        DownloadQueueItem seeded = await SeedDroppedEpisodeAsync(DroppedItem.Failed, cancellationToken);
        GivenCompletedFile(seeded);
        await RunSyncAsync(cancellationToken);

        using (RuvarrDbContext dismissContext = CreateDbContext())
        {
            DownloadQueueItem item = await dismissContext.Set<DownloadQueueItem>()
                .Include(x => x.Episode).ThenInclude(x => x.Program)
                .SingleAsync(cancellationToken);
            item.Dismiss();
            dismissContext.Set<DownloadQueueItem>().Remove(item);
            await dismissContext.SaveChangesAsync(cancellationToken);
        }

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        await AssertDroppedEpisodeRemovedAsync(cancellationToken);
    }

    [Fact]
    public async Task DismissesTheFailedItemAndDeletesTheProgram_WhenGetProgramAsyncReturnsNotFound()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        DownloadQueueItem seeded = await SeedDroppedEpisodeAsync(DroppedItem.Failed, cancellationToken);
        GivenCompletedDirectory(DownloadKind.Episode);
        (string incomplete, string sibling) = GivenIncompleteFiles(seeded);
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns(new Result<RuvTvProgram>(ApiClientErrors.NotFound));
        _syncQueue.Enqueue(RuvProgramId, "Test Program");

        // Act
        using (RuvarrDbContext actContext = CreateDbContext())
        {
            await CreateJob(actContext).Execute(_context, cancellationToken);
        }

        // Assert
        using RuvarrDbContext assertContext = CreateDbContext();
        (await assertContext.Set<RuvProgram>().ToListAsync(cancellationToken)).ShouldBeEmpty();
        (await assertContext.Set<RuvEpisode>().ToListAsync(cancellationToken)).ShouldBeEmpty();
        (await assertContext.Set<DownloadQueueItem>().ToListAsync(cancellationToken)).ShouldBeEmpty();
        File.Exists(incomplete).ShouldBeFalse();
        File.Exists(sibling).ShouldBeFalse();
    }

    // The listed episode is KeptEpisodeId; RemovedEpisodeId is the dropped episode and holds the item, if any.
    private async Task<DownloadQueueItem> SeedDroppedEpisodeAsync(DroppedItem? state, CancellationToken cancellationToken, bool movie = false)
    {
        using RuvarrDbContext seedContext = CreateDbContext();
        await seedContext.Database.EnsureCreatedAsync(cancellationToken);

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(RuvProgramId)
            .WithMultipleEpisodes()
            .Build();
        program.TryAddEpisode(KeptEpisodeId, new Uri("http://ruv.is/ep1"), "Episode 1", "First", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.TryAddEpisode(RemovedEpisodeId, new Uri("http://ruv.is/ep2"), "Episode 2", "Second", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        if (movie)
        {
            program.MatchTmdb(new TmdbMovieBuilder().WithName("Home Alone").WithYear(1990).Build());
        }

        seedContext.Set<RuvProgram>().Add(program);

        RuvEpisode dropped = program.Episodes.Single(x => x.RuvId == RemovedEpisodeId);
        DownloadQueueItem item = DownloadQueueItem.Create(dropped);

        switch (state)
        {
            case DroppedItem.Interrupted:
                item.MarkDownloading();
                item.MarkInterrupted();
                break;
            case DroppedItem.Downloading:
                item.MarkDownloading();
                break;
            case DroppedItem.Failed:
                item.MarkDownloading();
                item.MarkFailed("Sonarr is down");
                break;
            case DroppedItem.Exhausted:
                item.MarkDownloading();
                for (int i = 0; i <= RetrySchedule.MaxRetries; i++)
                {
                    item.MarkFailed("Sonarr is down");
                }

                break;
            case DroppedItem.Complete:
                item.MarkDownloading();
                item.MarkDownloaded();
                break;
            case DroppedItem.AwaitingImport:
                item.MarkDownloading();
                item.MarkImportRequested();
                item.MarkDownloaded();
                break;
        }

        if (state is not null)
        {
            seedContext.Set<DownloadQueueItem>().Add(item);
        }

        await seedContext.SaveChangesAsync(cancellationToken);
        return item;
    }

    private async Task RunSyncAsync(CancellationToken cancellationToken)
    {
        RuvTvProgram apiResponse = new RuvTvProgramBuilder()
            .WithId(RuvProgramId)
            .WithEpisodes([new RuvTvEpisodeBuilder().WithId(KeptEpisodeId).WithTitle("Episode 1").Build()])
            .Build();
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns((Result<RuvTvProgram>)apiResponse);
        _syncQueue.Enqueue(RuvProgramId, "Test Program");

        using RuvarrDbContext actContext = CreateDbContext();
        await CreateJob(actContext).Execute(_context, cancellationToken);
    }

    private void GivenCompletedDirectory(DownloadKind kind) =>
        Directory.CreateDirectory(DownloadFileStore.CompletedDirectory(_settings, kind));

    private void GivenCompletedFile(DownloadQueueItem item)
    {
        GivenCompletedDirectory(item.Kind);
        File.WriteAllText(DownloadFileStore.CompletedPath(_settings, item.Kind, item.FileName!), "finished");
    }

    private (string Incomplete, string Sibling) GivenIncompleteFiles(DownloadQueueItem item)
    {
        DownloadFileStore.EnsureIncompleteDirectory(_settings);
        string incomplete = DownloadFileStore.IncompletePath(_settings, item.FileName!);
        string sibling = Path.ChangeExtension(incomplete, ".tmp" + Path.GetExtension(incomplete));
        File.WriteAllText(incomplete, "partial");
        File.WriteAllText(sibling, "partial");
        return (incomplete, sibling);
    }

    private async Task AssertDroppedEpisodeKeptUnchangedAsync(DownloadQueueItem seeded, CancellationToken cancellationToken)
    {
        using RuvarrDbContext assertContext = CreateDbContext();
        List<RuvEpisode> episodes = await assertContext.Set<RuvEpisode>().ToListAsync(cancellationToken);
        episodes.Select(x => x.RuvId).ShouldBe([KeptEpisodeId, RemovedEpisodeId], ignoreOrder: true);

        DownloadQueueItem item = await assertContext.Set<DownloadQueueItem>()
            .Include(x => x.Episode)
            .SingleAsync(cancellationToken);
        item.ShouldSatisfyAllConditions(
            () => item.Episode.RuvId.ShouldBe(RemovedEpisodeId),
            () => item.Status.ShouldBe(seeded.Status),
            () => item.FileName.ShouldBe(seeded.FileName),
            () => item.RetryCount.ShouldBe(seeded.RetryCount),
            () => item.AwaitingImportSince.ShouldBe(seeded.AwaitingImportSince));
    }

    private async Task AssertDroppedEpisodeRemovedAsync(CancellationToken cancellationToken)
    {
        using RuvarrDbContext assertContext = CreateDbContext();
        List<RuvEpisode> episodes = await assertContext.Set<RuvEpisode>().ToListAsync(cancellationToken);
        episodes.ShouldHaveSingleItem().RuvId.ShouldBe(KeptEpisodeId);
        (await assertContext.Set<DownloadQueueItem>().ToListAsync(cancellationToken)).ShouldBeEmpty();
    }
}
