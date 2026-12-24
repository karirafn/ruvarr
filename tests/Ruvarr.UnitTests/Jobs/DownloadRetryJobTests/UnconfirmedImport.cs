using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Contracts;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Jobs;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.DownloadRetryJobTests;

public sealed class UnconfirmedImport : IDisposable
{
    private static readonly TimeSpan PastTheWait = TimeSpan.FromMinutes(31);

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ruvarr-ui-{Guid.NewGuid()}");
    private readonly string _databaseName = Guid.NewGuid().ToString();
    private readonly RuvarrSettings _settings;

    public UnconfirmedImport()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _context.CancellationToken.Returns(CancellationToken.None);
        _settings = new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key",
            RadarrBaseAddress: "http://radarr", RadarrApiKey: "key")
        {
            DownloadsRoot = _tempRoot
        };
        _settingsStore.Current.Returns(_settings);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .Options,
        _serviceProvider);

    private async Task RunJobAsync()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        DownloadRetryJob sut = new(NullLogger<DownloadRetryJob>.Instance, dbContext, _settingsStore);
        await sut.Execute(_context, TestContext.Current.CancellationToken);
    }

    private async Task<DownloadQueueItem> ReadItemAsync(DownloadQueueItem item)
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        List<DownloadQueueItem> items = await dbContext.Set<DownloadQueueItem>()
            .AsNoTracking()
            .ToListAsync(TestContext.Current.CancellationToken);
        return items.Single(x => x.Created == item.Created && x.FileName == item.FileName);
    }

    private static DownloadQueueItem AcceptedImport(RuvEpisode episode, bool repair = false)
    {
        DownloadQueueItem item = repair ? DownloadQueueItem.CreateRepair(episode) : DownloadQueueItem.Create(episode);
        item.MarkDownloading();
        item.MarkImportRequested();
        item.MarkDownloaded();
        item.ClearDomainEvents();
        return item;
    }

    private async Task<DownloadQueueItem> SeedAsync(RuvProgram program, DownloadQueueItem item, TimeSpan age, params DownloadQueueItem[] others)
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        dbContext.Set<RuvProgram>().Add(program);
        dbContext.Set<DownloadQueueItem>().Add(item);
        dbContext.Set<DownloadQueueItem>().AddRange(others);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        dbContext.Entry(item).Property(x => x.AwaitingImportSince).CurrentValue = DateTime.UtcNow - age;
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        return item;
    }

    private static RuvProgram EpisodeProgram(SonarrEpisodeStatus status = SonarrEpisodeStatus.Missing)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).Build();
        program.TryAddEpisode("ep0001", new Uri("http://test.com/stream"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(5000).Build());
        program.Episodes[0].Match(tvdbId: 5001, season: 1, episode: 1, sonarrStatuses: SonarrStatuses.Of(5001, status), origin: MatchOrigin.Automatic);
        program.ClearDomainEvents();
        return program;
    }

    private static RuvProgram MovieProgram(int episodeCount = 1)
    {
        TmdbMovie movie = new TmdbMovieBuilder().WithId(771).WithName("Home Alone").WithYear(1990).Build();
        movie.UpdateRadarrStatus(RadarrMovieLookup.Held(RadarrMovieStatus.Missing));
        movie.ClearDomainEvents();
        RuvProgram program = new RuvProgramBuilder().WithRuvId(3).WithMovieCandidate().Build();
        for (int i = 1; i <= episodeCount; i++)
        {
            program.TryAddEpisode($"mov000{i}", new Uri("http://test.com"), $"Aleinn heima {i}", "", DateTime.UtcNow, TimeSpan.FromMinutes(98));
        }

        program.MatchTmdb(movie);
        program.ClearDomainEvents();
        return program;
    }

    private void GivenCompletedDirectory(DownloadKind kind) =>
        Directory.CreateDirectory(DownloadFileStore.CompletedDirectory(_settings, kind));

    private void GivenLeftoverFile(DownloadQueueItem item)
    {
        GivenCompletedDirectory(item.Kind);
        File.WriteAllText(DownloadFileStore.CompletedPath(_settings, item.Kind, item.FileName!), "leftover");
    }

    [Fact]
    public async Task WhenTheCompletedDirectoryDoesNotExist_LeavesTheItemAwaitingImport()
    {
        // Arrange
        RuvProgram program = EpisodeProgram();
        DownloadQueueItem item = await SeedAsync(program, AcceptedImport(program.Episodes[0]), PastTheWait);

        // Act
        await RunJobAsync();

        // Assert
        DownloadQueueItem stored = await ReadItemAsync(item);
        stored.Status.ShouldBe(DownloadQueueStatus.Complete);
        stored.AwaitingImportSince.ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenTheFileHasLeftTheCompletedDirectory_ClearsAwaitingImport_AndStaysComplete()
    {
        // Arrange
        GivenCompletedDirectory(DownloadKind.Episode);
        RuvProgram program = EpisodeProgram();
        DownloadQueueItem item = await SeedAsync(program, AcceptedImport(program.Episodes[0]), PastTheWait);

        // Act
        await RunJobAsync();

        // Assert
        DownloadQueueItem stored = await ReadItemAsync(item);
        stored.Status.ShouldBe(DownloadQueueStatus.Complete);
        stored.AwaitingImportSince.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTheEpisodeHasAnotherUnfinishedItem_ClearsAwaitingImport_AndStaysComplete()
    {
        // Arrange
        RuvProgram program = EpisodeProgram();
        DownloadQueueItem item = AcceptedImport(program.Episodes[0]);
        GivenLeftoverFile(item);
        DownloadQueueItem newer = DownloadQueueItem.Create(program.Episodes[0]);
        await SeedAsync(program, item, PastTheWait, newer);

        // Act
        await RunJobAsync();

        // Assert
        DownloadQueueItem stored = await ReadItemAsync(item);
        stored.Status.ShouldBe(DownloadQueueStatus.Complete);
        stored.AwaitingImportSince.ShouldBeNull();
    }

    [Fact]
    public async Task WhenSonarrReportsTheEpisodeDownloaded_ClearsAwaitingImport_AndStaysComplete()
    {
        // Arrange
        RuvProgram program = EpisodeProgram(SonarrEpisodeStatus.Downloaded);
        DownloadQueueItem item = AcceptedImport(program.Episodes[0]);
        GivenLeftoverFile(item);
        await SeedAsync(program, item, PastTheWait);

        // Act
        await RunJobAsync();

        // Assert
        DownloadQueueItem stored = await ReadItemAsync(item);
        stored.Status.ShouldBe(DownloadQueueStatus.Complete);
        stored.AwaitingImportSince.ShouldBeNull();
    }

    [Fact]
    public async Task WhenARepairsFileIsStillThere_AndSonarrReportsTheEpisodeDownloaded_MarksTheItemFailed()
    {
        // Arrange
        RuvProgram program = EpisodeProgram(SonarrEpisodeStatus.Downloaded);
        DownloadQueueItem item = AcceptedImport(program.Episodes[0], repair: true);
        GivenLeftoverFile(item);
        await SeedAsync(program, item, PastTheWait);

        // Act
        await RunJobAsync();

        // Assert
        DownloadQueueItem stored = await ReadItemAsync(item);
        stored.ShouldSatisfyAllConditions(
            () => stored.Status.ShouldBe(DownloadQueueStatus.Failed),
            () => stored.FailureReason.ShouldBe("Sonarr did not import the file"));
    }

    [Fact]
    public async Task WhenARepairIsFailed_AndSonarrReportsTheEpisodeDownloaded_KeepsTheItem()
    {
        // Arrange
        RuvProgram program = EpisodeProgram(SonarrEpisodeStatus.Downloaded);
        DownloadQueueItem item = new DownloadQueueItemBuilder().WithEpisode(program.Episodes[0]).AsRepair().Failed("reason").Build();
        using (RuvarrDbContext dbContext = CreateDbContext())
        {
            dbContext.Set<RuvProgram>().Add(program);
            dbContext.Set<DownloadQueueItem>().Add(item);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Act
        await RunJobAsync();

        // Assert
        DownloadQueueItem stored = await ReadItemAsync(item);
        stored.Status.ShouldBe(DownloadQueueStatus.Failed);
    }

    [Fact]
    public async Task WhenTheEpisodeFileIsStillThere_MarksTheItemFailed_AsNotImportedBySonarr()
    {
        // Arrange
        RuvProgram program = EpisodeProgram();
        DownloadQueueItem item = AcceptedImport(program.Episodes[0]);
        GivenLeftoverFile(item);
        await SeedAsync(program, item, PastTheWait);
        DateTime before = DateTime.UtcNow;

        // Act
        await RunJobAsync();

        // Assert
        DownloadQueueItem stored = await ReadItemAsync(item);
        stored.ShouldSatisfyAllConditions(
            () => stored.Status.ShouldBe(DownloadQueueStatus.Failed),
            () => stored.FailureReason.ShouldBe("Sonarr did not import the file"),
            () => stored.FailureKind.ShouldBe(DownloadFailureKind.Unclassified),
            () => stored.AwaitingImportSince.ShouldBeNull(),
            () => stored.RetryCount.ShouldBe(1),
            () => stored.NextRetryAt.ShouldNotBeNull(),
            () => stored.NextRetryAt!.Value.ShouldBeInRange(before.AddHours(1), DateTime.UtcNow.AddHours(1)));
    }

    [Fact]
    public async Task WhenTheImportWasAcceptedLessThanThirtyMinutesAgo_LeavesTheItemAwaitingImport()
    {
        // Arrange
        RuvProgram program = EpisodeProgram();
        DownloadQueueItem item = AcceptedImport(program.Episodes[0]);
        GivenLeftoverFile(item);
        await SeedAsync(program, item, TimeSpan.FromMinutes(29));

        // Act
        await RunJobAsync();

        // Assert
        DownloadQueueItem stored = await ReadItemAsync(item);
        stored.Status.ShouldBe(DownloadQueueStatus.Complete);
        stored.AwaitingImportSince.ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenTheCompleteItemIsNotAwaitingImport_LeavesItComplete()
    {
        // Arrange
        RuvProgram program = EpisodeProgram();
        DownloadQueueItem item = new DownloadQueueItemBuilder().WithEpisode(program.Episodes[0]).Downloaded().Build();
        GivenLeftoverFile(item);
        using (RuvarrDbContext dbContext = CreateDbContext())
        {
            dbContext.Set<RuvProgram>().Add(program);
            dbContext.Set<DownloadQueueItem>().Add(item);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Act
        await RunJobAsync();

        // Assert
        DownloadQueueItem stored = await ReadItemAsync(item);
        stored.Status.ShouldBe(DownloadQueueStatus.Complete);
        stored.RetryCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenTheMovieFileHasLeftTheCompletedDirectory_ClearsAwaitingImport_AndStaysComplete()
    {
        // Arrange
        GivenCompletedDirectory(DownloadKind.Movie);
        RuvProgram program = MovieProgram();
        DownloadQueueItem item = await SeedAsync(program, AcceptedImport(program.Episodes[0]), PastTheWait);

        // Act
        await RunJobAsync();

        // Assert
        DownloadQueueItem stored = await ReadItemAsync(item);
        stored.Status.ShouldBe(DownloadQueueStatus.Complete);
        stored.AwaitingImportSince.ShouldBeNull();
    }

    [Fact]
    public async Task WhenAnotherEpisodeOfTheMovieHasAnUnfinishedItem_ClearsAwaitingImport_AndStaysComplete()
    {
        // Arrange
        RuvProgram program = MovieProgram(episodeCount: 2);
        DownloadQueueItem item = AcceptedImport(program.Episodes[0]);
        GivenLeftoverFile(item);
        DownloadQueueItem newer = DownloadQueueItem.Create(program.Episodes[1]);
        await SeedAsync(program, item, PastTheWait, newer);

        // Act
        await RunJobAsync();

        // Assert
        DownloadQueueItem stored = await ReadItemAsync(item);
        stored.Status.ShouldBe(DownloadQueueStatus.Complete);
        stored.AwaitingImportSince.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTheMovieFileIsStillThere_MarksTheItemFailed_AsNotImportedByRadarr()
    {
        // Arrange
        RuvProgram program = MovieProgram();
        DownloadQueueItem item = AcceptedImport(program.Episodes[0]);
        GivenLeftoverFile(item);
        await SeedAsync(program, item, PastTheWait);

        // Act
        await RunJobAsync();

        // Assert
        DownloadQueueItem stored = await ReadItemAsync(item);
        stored.ShouldSatisfyAllConditions(
            () => stored.Status.ShouldBe(DownloadQueueStatus.Failed),
            () => stored.FailureReason.ShouldBe("Radarr did not import the file"),
            () => stored.FailureKind.ShouldBe(DownloadFailureKind.Unclassified),
            () => stored.AwaitingImportSince.ShouldBeNull(),
            () => stored.RetryCount.ShouldBe(1));
    }
}
