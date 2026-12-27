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
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.RuvEpisodesSyncJobTests;

public sealed class ChangedUriSync
{
    private const int RuvProgramId = 56;
    private const string EpisodeId = "ep-uri1";
    private const string EpisodeTitle = "Episode title";

    private static readonly Uri StoredUri = new("http://ruv.is/old.m3u8");

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IRuvClient _ruv = Substitute.For<IRuvClient>();
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly ProgramRefreshNotifier _syncQueue = new(TimeProvider.System);
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");

    public ChangedUriSync()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settingsStore.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key"));
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Series>>(Array.Empty<Series>()));
        _sonarr.GetMissingEpisodesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<MissingEpisode>());
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .UseSnakeCaseNamingConvention()
            .Options,
        _serviceProvider);

    private async Task SeedEpisodeAsync(CancellationToken cancellationToken)
    {
        using RuvarrDbContext seedContext = CreateDbContext();
        await seedContext.Database.EnsureCreatedAsync(cancellationToken);

        RuvProgram program = new RuvProgramBuilder()
            .WithRuvId(RuvProgramId)
            .WithMultipleEpisodes()
            .Build();
        program.TryAddEpisode(EpisodeId, StoredUri, EpisodeTitle, "Some description", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        seedContext.Set<RuvProgram>().Add(program);
        await seedContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<RuvEpisode> SyncAsync(Uri servedUri, CancellationToken cancellationToken)
    {
        RuvTvEpisode apiEpisode = new RuvTvEpisodeBuilder()
            .WithId(EpisodeId)
            .WithTitle(EpisodeTitle)
            .WithFile(servedUri)
            .Build();
        RuvTvProgram apiResponse = new RuvTvProgramBuilder()
            .WithId(RuvProgramId)
            .WithEpisodes([apiEpisode])
            .Build();
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns((Result<RuvTvProgram>)apiResponse);
        _syncQueue.Enqueue(RuvProgramId, "Test Program");

        using (RuvarrDbContext actContext = CreateDbContext())
        {
            RuvEpisodesSyncJob sut = new(
                NullLogger<RuvEpisodesSyncJob>.Instance,
                _ruv, actContext, _sonarr, _syncQueue, new DomainEventBroadcaster(), _settingsStore, Substitute.For<IRadarrClient>(), new ProgramRefreshFailures());
            await sut.Execute(_context, cancellationToken);
        }

        using RuvarrDbContext assertContext = CreateDbContext();
        return await assertContext.Set<RuvEpisode>().SingleAsync(e => e.RuvId == EpisodeId, cancellationToken);
    }

    [Fact]
    public async Task WhenRuvServesNewAddress_StoredAddressFollows()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedEpisodeAsync(cancellationToken);
        Uri newUri = new("http://ruv.is/new.m3u8");

        // Act
        RuvEpisode episode = await SyncAsync(newUri, cancellationToken);

        // Assert
        episode.Uri.ShouldBe(newUri);
    }

    [Fact]
    public async Task WhenRuvServesSameAddress_EpisodeIsNotMarkedModified()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedEpisodeAsync(cancellationToken);

        RuvTvEpisode apiEpisode = new RuvTvEpisodeBuilder()
            .WithId(EpisodeId)
            .WithTitle(EpisodeTitle)
            .WithFile(StoredUri)
            .Build();
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns((Result<RuvTvProgram>)new RuvTvProgramBuilder().WithId(RuvProgramId).WithEpisodes([apiEpisode]).Build());
        _syncQueue.Enqueue(RuvProgramId, "Test Program");

        // A SaveChanges interceptor-free way to observe modification: track the entity in the
        // sync's own context and inspect it after the job has saved.
        using RuvarrDbContext actContext = CreateDbContext();
        RuvEpisodesSyncJob sut = new(
            NullLogger<RuvEpisodesSyncJob>.Instance,
            _ruv, actContext, _sonarr, _syncQueue, new DomainEventBroadcaster(), _settingsStore, Substitute.For<IRadarrClient>(), new ProgramRefreshFailures());
        List<string> modifiedWhileSaving = [];
        actContext.SavingChanges += (_, _) => modifiedWhileSaving.AddRange(
            actContext.ChangeTracker.Entries<RuvEpisode>()
                .Where(e => e.State == EntityState.Modified)
                .Select(e => e.Entity.RuvId));

        // Act
        await sut.Execute(_context, cancellationToken);

        // Assert
        modifiedWhileSaving.ShouldBeEmpty();
        using RuvarrDbContext assertContext = CreateDbContext();
        (await assertContext.Set<RuvEpisode>().SingleAsync(e => e.RuvId == EpisodeId, cancellationToken)).Uri.ShouldBe(StoredUri);
    }
}
