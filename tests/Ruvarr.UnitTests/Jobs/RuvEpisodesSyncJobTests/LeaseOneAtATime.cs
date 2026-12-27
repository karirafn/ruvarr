using System.Data.Common;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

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
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.RuvEpisodesSyncJobTests;

public sealed class LeaseOneAtATime
{
    private const int A = 401;
    private const int B = 402;
    private const int C = 403;
    private const int D = 404;

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IRuvClient _ruv = Substitute.For<IRuvClient>();
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly ProgramRefreshNotifier _syncQueue = new(TimeProvider.System);
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");
    private readonly List<int> _processed = [];

    public LeaseOneAtATime()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settingsStore.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key"));
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Series>>(Array.Empty<Series>()));
    }

    private static string NameOf(int ruvId) => $"Forrit {ruvId}";

    private static int TvdbIdOf(int ruvId) => ruvId + 9000;

    private RuvarrDbContext CreateDbContext(params IInterceptor[] interceptors) => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(interceptors)
            .Options,
        _serviceProvider);

    private RuvEpisodesSyncJob CreateJob(RuvarrDbContext dbContext) => new(
        NullLogger<RuvEpisodesSyncJob>.Instance,
        _ruv, dbContext, _sonarr, _syncQueue, new DomainEventBroadcaster(), _settingsStore, Substitute.For<IRadarrClient>(), new ProgramRefreshFailures());

    private async Task SeedAsync(CancellationToken cancellationToken, params int[] ruvIds)
    {
        using RuvarrDbContext seedContext = CreateDbContext();
        await seedContext.Database.EnsureCreatedAsync(cancellationToken);

        foreach (int ruvId in ruvIds)
        {
            RuvProgram program = new RuvProgramBuilder()
                .WithRuvId(ruvId)
                .WithName(NameOf(ruvId))
                .WithMultipleEpisodes()
                .Build();
            program.MatchTvdb(new TvdbSeriesBuilder().WithId(TvdbIdOf(ruvId)).Build());
            seedContext.Set<RuvProgram>().Add(program);
        }

        await seedContext.SaveChangesAsync(cancellationToken);
    }

    private void StubRuvProgram(int ruvId, Action? whileProcessing = null) =>
        _ruv.GetProgramAsync(ruvId, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _processed.Add(ruvId);
            whileProcessing?.Invoke();
            return (Result<RuvTvProgram>)new RuvTvProgramBuilder().WithId(ruvId).WithTitle(NameOf(ruvId)).Build();
        });

    private void Enqueue(params int[] ruvIds)
    {
        foreach (int ruvId in ruvIds)
        {
            _syncQueue.Enqueue(ruvId, NameOf(ruvId));
        }
    }

    private async Task ExecuteAsync(CancellationToken cancellationToken, params IInterceptor[] interceptors)
    {
        using RuvarrDbContext actContext = CreateDbContext(interceptors);
        await CreateJob(actContext).Execute(_context, cancellationToken);
    }

    [Fact]
    public async Task WhenProgramIsPriorityEnqueuedDuringRun_SameRunProcessesItBeforeTheRemainingQueue()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedAsync(cancellationToken, A, B, C, D);
        StubRuvProgram(A, () => _syncQueue.PriorityEnqueue(D, NameOf(D)));
        StubRuvProgram(B);
        StubRuvProgram(C);
        StubRuvProgram(D);
        Enqueue(A, B, C);

        // Act
        await ExecuteAsync(cancellationToken);

        // Assert
        _processed.ShouldBe([A, D, B, C]);
        _syncQueue.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenQueuedProgramIsPriorityEnqueuedDuringRun_SameRunProcessesItNextAndOnce()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedAsync(cancellationToken, A, B, C);
        StubRuvProgram(A, () => _syncQueue.PriorityEnqueue(C, NameOf(C)));
        StubRuvProgram(B);
        StubRuvProgram(C);
        Enqueue(A, B, C);

        // Act
        await ExecuteAsync(cancellationToken);

        // Assert
        _processed.ShouldBe([A, C, B]);
        _syncQueue.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenRunHasNoPriorityProgram_SonarrSeriesAreReadOnce()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedAsync(cancellationToken, A, B, C);
        StubRuvProgram(A);
        StubRuvProgram(B);
        StubRuvProgram(C);
        Enqueue(A, B, C);

        // Act
        await ExecuteAsync(cancellationToken);

        // Assert
        _processed.ShouldBe([A, B, C]);
        await _sonarr.Received(1).GetSeriesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhenFirstLeaseOfRunIsPriority_SonarrSeriesAreReadOnce()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedAsync(cancellationToken, A, B);
        StubRuvProgram(A);
        StubRuvProgram(B);
        _syncQueue.PriorityEnqueue(A, NameOf(A));
        Enqueue(B);

        // Act
        await ExecuteAsync(cancellationToken);

        // Assert
        _processed.ShouldBe([A, B]);
        await _sonarr.Received(1).GetSeriesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhenPriorityProgramArrivesDuringRun_SonarrSeriesAreReadAgainAndUsedForItAndTheProgramsAfterIt()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedAsync(cancellationToken, A, B, D);
        StubRuvProgram(A, () => _syncQueue.PriorityEnqueue(D, NameOf(D)));
        StubRuvProgram(B);
        StubRuvProgram(D);
        Series[] everyProgramMonitored =
        [
            SonarrSeriesBuilder.Build(1, TvdbIdOf(A)),
            SonarrSeriesBuilder.Build(2, TvdbIdOf(B)),
            SonarrSeriesBuilder.Build(3, TvdbIdOf(D)),
        ];
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>()).Returns(
            new Result<IReadOnlyList<Series>>(Array.Empty<Series>()),
            new Result<IReadOnlyList<Series>>(everyProgramMonitored));
        Enqueue(A, B);

        // Act
        await ExecuteAsync(cancellationToken);

        // Assert
        _processed.ShouldBe([A, D, B]);
        await _sonarr.Received(2).GetSeriesAsync(Arg.Any<CancellationToken>());

        using RuvarrDbContext assertContext = CreateDbContext();
        Dictionary<int, bool> monitoredByRuvId = await assertContext.Set<RuvProgram>()
            .ToDictionaryAsync(x => x.RuvId, x => x.IsMonitored, cancellationToken);
        monitoredByRuvId[A].ShouldBeFalse("A was processed with the series list read at the start of the run");
        monitoredByRuvId[D].ShouldBeTrue("D was processed with the series list read again before it");
        monitoredByRuvId[B].ShouldBeTrue("B came after D, so it uses the series list read before D");
    }

    [Fact]
    public async Task WhenQueuedIdHasNoEpisodeSyncedProgram_ItsLeaseIsDisposedAndTheOthersAreProcessed()
    {
        // Arrange
        const int Unknown = 499;
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedAsync(cancellationToken, A, B);
        StubRuvProgram(A);
        StubRuvProgram(B);
        StubRuvProgram(Unknown);
        Enqueue(A, Unknown, B);

        // Act
        await ExecuteAsync(cancellationToken);

        // Assert
        _processed.ShouldBe([A, B]);
        _syncQueue.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenLoadingAProgramThrows_ItsLeaseIsDisposedAndTheNextProgramIsProcessed()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await SeedAsync(cancellationToken, A, B);
        StubRuvProgram(A);
        StubRuvProgram(B);
        Enqueue(A, B);

        // Act
        await ExecuteAsync(cancellationToken, new ThrowOnQueryForRuvId(A));

        // Assert
        _processed.ShouldBe([B]);
        _syncQueue.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenRunIsCancelledPartWay_UnreachedProgramsStayPendingAndALaterRunProcessesThem()
    {
        // Arrange
        CancellationToken testToken = TestContext.Current.CancellationToken;
        await SeedAsync(testToken, A, B, C);
        using CancellationTokenSource firstRun = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        _ruv.GetProgramAsync(A, Arg.Any<CancellationToken>()).Returns<Result<RuvTvProgram>>(_ =>
        {
            _processed.Add(A);
            firstRun.Cancel();
            throw new OperationCanceledException(firstRun.Token);
        });
        StubRuvProgram(B);
        StubRuvProgram(C);
        Enqueue(A, B, C);

        // Act
        await Should.ThrowAsync<OperationCanceledException>(() => ExecuteAsync(firstRun.Token));
        IReadOnlyList<ProgramRefreshQueueItemSummary> afterCancel = _syncQueue.Items;
        await ExecuteAsync(testToken);

        // Assert
        afterCancel.Select(x => (x.RuvId, x.Status)).ShouldBe(
            [(B, ProgramRefreshStatus.Pending), (C, ProgramRefreshStatus.Pending)]);
        _processed.ShouldBe([A, B, C]);
        _syncQueue.Items.ShouldBeEmpty();
    }

    private sealed class ThrowOnQueryForRuvId(int ruvId) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.Parameters.Cast<DbParameter>().Any(p => Equals(p.Value, ruvId)))
            {
                throw new InvalidOperationException($"Loading program {ruvId} failed");
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
