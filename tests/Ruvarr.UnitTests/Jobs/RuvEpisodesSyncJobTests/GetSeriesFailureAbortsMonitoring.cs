using Microsoft.EntityFrameworkCore;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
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
using Ruvarr.Testing.Logging;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.RuvEpisodesSyncJobTests;

public sealed class GetSeriesFailureAbortsMonitoring
{
    private const int RuvProgramId = 201;
    private const int TvdbSeriesId = 9001;
    private const int TvdbEpisodeId = 5001;
    private const string MatchedEpisodeId = "201-matched";
    private const string StaleEpisodeId = "201-stale";
    private const string NewEpisodeId = "201-new";
    private const string UpdatedTitle = "Nýr titill";

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IRuvClient _ruv = Substitute.For<IRuvClient>();
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly ProgramRefreshNotifier _syncQueue = new(TimeProvider.System);
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly RecordingEpisodeMissingHandler _missingHandler = new();
    private readonly RecordingLogger<RuvEpisodesSyncJob> _logger = new();
    private readonly string _databaseName = Guid.NewGuid().ToString();

    public GetSeriesFailureAbortsMonitoring()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _serviceProvider.GetService(typeof(IEnumerable<IDomainEventHandler<EpisodeMissingEvent>>))
            .Returns(new IDomainEventHandler<EpisodeMissingEvent>[] { _missingHandler });
        _settingsStore.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key"));
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>()).Returns((Result<RuvTvProgram>)new RuvTvProgramBuilder()
            .WithId(RuvProgramId)
            .WithEpisodes([
                new RuvTvEpisodeBuilder().WithId(MatchedEpisodeId).WithTitle(UpdatedTitle).Build(),
                new RuvTvEpisodeBuilder().WithId(NewEpisodeId).WithTitle("Nýr þáttur").Build(),
            ])
            .Build());
    }

    public enum SonarrOutage
    {
        Failure,
        Exception,
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .Options,
        _serviceProvider);

    private async Task SeedMonitoredProgramWithMissingEpisodeAsync(CancellationToken cancellationToken)
    {
        using RuvarrDbContext seedContext = CreateDbContext();
        RuvProgram program = new RuvProgramBuilder().WithRuvId(RuvProgramId).WithName("Program One").WithMultipleEpisodes().Build();
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(TvdbSeriesId).Build());
        program.SetMonitoredStatus(true);
        program.SetHasMissingEpisodes(true);
        program.TryAddEpisode(MatchedEpisodeId, new Uri("http://ruv.is/matched"), "Gamall titill", string.Empty, DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.TryAddEpisode(StaleEpisodeId, new Uri("http://ruv.is/stale"), "Horfinn þáttur", string.Empty, DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.Episodes.Single(x => x.RuvId == MatchedEpisodeId)
            .Match(TvdbEpisodeId, season: 1, episode: 1, SonarrStatuses.Missing(TvdbEpisodeId), MatchOrigin.Automatic);
        seedContext.Set<RuvProgram>().Add(program);
        await seedContext.SaveChangesAsync(cancellationToken);
        _missingHandler.Events.Clear();
    }

    private void SonarrSeriesReadFails(SonarrOutage outage)
    {
        if (outage == SonarrOutage.Exception)
        {
            _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new HttpRequestException("Sonarr unavailable"));
            return;
        }

        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Series>>(ApiClientErrors.RequestFailed));
    }

    private async Task RunSyncAsync(CancellationToken cancellationToken)
    {
        _syncQueue.Enqueue(RuvProgramId, "Program One");
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvEpisodesSyncJob sut = new(
            _logger, _ruv, dbContext, _sonarr, _syncQueue, new DomainEventBroadcaster(), _settingsStore, Substitute.For<IRadarrClient>(), new ProgramRefreshFailures());
        await sut.Execute(_context, cancellationToken);
    }

    private async Task<RuvProgram> StoredProgramAsync(CancellationToken cancellationToken)
    {
        using RuvarrDbContext assertContext = CreateDbContext();
        return await assertContext.Set<RuvProgram>()
            .Include(x => x.Episodes).ThenInclude(x => x.TvdbEpisodes)
            .SingleAsync(x => x.RuvId == RuvProgramId, cancellationToken);
    }

    [Theory]
    [InlineData(SonarrOutage.Failure)]
    [InlineData(SonarrOutage.Exception)]
    public async Task KeepsMonitoredAndMissingFlags(SonarrOutage outage)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedMonitoredProgramWithMissingEpisodeAsync(cancellationToken);
        SonarrSeriesReadFails(outage);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        RuvProgram program = await StoredProgramAsync(cancellationToken);
        program.ShouldSatisfyAllConditions(
            () => program.IsMonitored.ShouldBeTrue(),
            () => program.HasMissingEpisodes.ShouldBeTrue());
    }

    [Theory]
    [InlineData(SonarrOutage.Failure)]
    [InlineData(SonarrOutage.Exception)]
    public async Task KeepsStoredSonarrEpisodeStatusWithoutReadingSonarrEpisodes(SonarrOutage outage)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedMonitoredProgramWithMissingEpisodeAsync(cancellationToken);
        SonarrSeriesReadFails(outage);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        RuvProgram program = await StoredProgramAsync(cancellationToken);
        program.Episodes.Single(x => x.RuvId == MatchedEpisodeId).TvdbEpisodes.Single().SonarrStatus
            .ShouldBe(SonarrEpisodeStatus.Missing);
        await _sonarr.DidNotReceive().GetEpisodesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await _sonarr.DidNotReceive().GetMissingEpisodesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        _missingHandler.Events.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(SonarrOutage.Failure)]
    [InlineData(SonarrOutage.Exception)]
    public async Task AddsUpdatesAndRemovesRuvEpisodes(SonarrOutage outage)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedMonitoredProgramWithMissingEpisodeAsync(cancellationToken);
        SonarrSeriesReadFails(outage);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        RuvProgram program = await StoredProgramAsync(cancellationToken);
        program.ShouldSatisfyAllConditions(
            () => program.Episodes.Select(x => x.RuvId).ShouldBe([MatchedEpisodeId, NewEpisodeId], ignoreOrder: true),
            () => program.Episodes.Single(x => x.RuvId == MatchedEpisodeId).Title.ShouldBe(UpdatedTitle));
    }

    [Theory]
    [InlineData(SonarrOutage.Failure)]
    [InlineData(SonarrOutage.Exception)]
    public async Task LogsOneErrorThatSonarrUpdatesAreSkipped_AndDrainsQueue(SonarrOutage outage)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedMonitoredProgramWithMissingEpisodeAsync(cancellationToken);
        SonarrSeriesReadFails(outage);

        // Act
        await RunSyncAsync(cancellationToken);

        // Assert
        _syncQueue.Items.ShouldBeEmpty();
        _logger.Entries.Where(e => e.Level == LogLevel.Error).ShouldHaveSingleItem()
            .Message.ShouldContain("Sonarr updates (monitored, missing episodes and Sonarr episode statuses) are skipped for this run", Case.Sensitive);
    }

    private sealed class RecordingEpisodeMissingHandler : IDomainEventHandler<EpisodeMissingEvent>
    {
        public List<EpisodeMissingEvent> Events { get; } = [];

        public Task Handle(EpisodeMissingEvent @event, CancellationToken cancellationToken)
        {
            Events.Add(@event);
            return Task.CompletedTask;
        }
    }
}
