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

public sealed class SonarrTitleSlugSync
{
    private const int RuvProgramId = 301;
    private const int TvdbSeriesId = 9001;

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IRuvClient _ruv = Substitute.For<IRuvClient>();
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly ProgramRefreshNotifier _syncQueue = new(TimeProvider.System);
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly string _databaseName = Guid.NewGuid().ToString();

    public SonarrTitleSlugSync()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settingsStore.Current.Returns(new RuvarrSettings(SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key"));
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>()).Returns((Result<RuvTvProgram>)new RuvTvProgramBuilder()
            .WithId(RuvProgramId)
            .WithEpisodes([new RuvTvEpisodeBuilder().WithId("301-1").WithTitle("Fyrsti þáttur").Build()])
            .Build());
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .Options,
        _serviceProvider);

    private async Task SeedMatchedProgramAsync(string? storedSlug, CancellationToken cancellationToken)
    {
        using RuvarrDbContext seedContext = CreateDbContext();
        RuvProgram program = new RuvProgramBuilder().WithRuvId(RuvProgramId).WithName("Ráðherrann").WithMultipleEpisodes().Build();
        TvdbSeries series = new TvdbSeriesBuilder().WithId(TvdbSeriesId).Build();
        series.UpdateSonarrTitleSlug(storedSlug);
        program.MatchTvdb(series);
        seedContext.Set<RuvProgram>().Add(program);
        await seedContext.SaveChangesAsync(cancellationToken);
    }

    private void GivenSonarrSeries(params Series[] series) =>
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>()).Returns(new Result<IReadOnlyList<Series>>(series));

    private async Task RunSyncAsync(CancellationToken cancellationToken)
    {
        _syncQueue.Enqueue(RuvProgramId, "Ráðherrann");
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvEpisodesSyncJob sut = new(
            NullLogger<RuvEpisodesSyncJob>.Instance, _ruv, dbContext, _sonarr, _syncQueue, new DomainEventBroadcaster(), _settingsStore, Substitute.For<IRadarrClient>(), new ProgramRefreshFailures());
        await sut.Execute(_context, cancellationToken);
    }

    private async Task<string?> StoredSlugAsync(CancellationToken cancellationToken)
    {
        using RuvarrDbContext assertContext = CreateDbContext();
        return (await assertContext.Set<TvdbSeries>().SingleAsync(cancellationToken)).SonarrTitleSlug;
    }

    [Fact]
    public async Task StoresTheTitleSlugOfTheSonarrSeriesWithTheSameTvdbId()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedMatchedProgramAsync(null, cancellationToken);
        GivenSonarrSeries(
            SonarrSeriesBuilder.Build(1, 1234) with { TitleSlug = "other-show" },
            SonarrSeriesBuilder.Build(2, TvdbSeriesId) with { TitleSlug = "radherrann" });

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        (await StoredSlugAsync(cancellationToken)).ShouldBe("radherrann");
    }

    [Fact]
    public async Task ClearsTheTitleSlug_WhenSonarrNoLongerHoldsTheSeries()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedMatchedProgramAsync("radherrann", cancellationToken);
        GivenSonarrSeries(SonarrSeriesBuilder.Build(1, 1234) with { TitleSlug = "other-show" });

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        (await StoredSlugAsync(cancellationToken)).ShouldBeNull();
    }

    [Fact]
    public async Task KeepsTheTitleSlug_WhenTheSonarrSeriesReadFails()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedMatchedProgramAsync("radherrann", cancellationToken);
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Series>>(ApiClientErrors.RequestFailed));

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        (await StoredSlugAsync(cancellationToken)).ShouldBe("radherrann");
    }
}
