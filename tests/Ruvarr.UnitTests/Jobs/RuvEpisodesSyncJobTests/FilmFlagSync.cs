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

public sealed class FilmFlagSync
{
    private const int RuvProgramId = 37530;
    private const string ProgramName = "Aleinn heima";

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IRuvClient _ruv = Substitute.For<IRuvClient>();
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly ProgramRefreshNotifier _syncQueue = new(TimeProvider.System);
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly string _databaseName = Guid.NewGuid().ToString();

    public FilmFlagSync()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Series>>([SonarrSeriesBuilder.Build(42, 9001)]));
    }

    private void GivenRadarrConfigured(bool configured) =>
        _settingsStore.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr",
            SonarrApiKey: "key",
            RadarrBaseAddress: configured ? "http://radarr:7878" : "",
            RadarrApiKey: configured ? "radarr-key" : ""));

    private void GivenRuvReturns(RuvTvProgramBuilder builder) =>
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns((Result<RuvTvProgram>)builder
                .WithId(RuvProgramId)
                .WithMultipleEpisodes(false)
                .WithEpisodes([new RuvTvEpisodeBuilder().WithId("37530-1").WithTitle(ProgramName).Build()])
                .Build());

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

    private async Task<RuvProgram> StoredProgramAsync(CancellationToken cancellationToken)
    {
        using RuvarrDbContext assertContext = CreateDbContext();
        return await assertContext.Set<RuvProgram>().SingleAsync(x => x.RuvId == RuvProgramId, cancellationToken);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProgramTaggedFilm_IsStoredAsFilm(bool radarrConfigured)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        GivenRadarrConfigured(radarrConfigured);
        await SeedAsync(new RuvProgramBuilder().WithRuvId(RuvProgramId).WithName(ProgramName).WithMovieCandidate().Build(), cancellationToken);
        GivenRuvReturns(new RuvTvProgramBuilder().WithCategories("kvikmyndir"));

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        (await StoredProgramAsync(cancellationToken)).IsFilm.ShouldBeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FilmNoLongerTaggedFilm_LosesFlag(bool radarrConfigured)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        GivenRadarrConfigured(radarrConfigured);
        await SeedAsync(new RuvProgramBuilder().WithRuvId(RuvProgramId).WithName(ProgramName).WithMovieCandidate().WithFilm().Build(), cancellationToken);
        GivenRuvReturns(new RuvTvProgramBuilder().WithCategories("heimildarefni"));

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        (await StoredProgramAsync(cancellationToken)).IsFilm.ShouldBeFalse();
    }
}
