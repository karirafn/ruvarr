using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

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

public sealed class RefreshFailures : IDisposable
{
    private const int RuvProgramId = 501;

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IRuvClient _ruv = Substitute.For<IRuvClient>();
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly ProgramRefreshNotifier _syncQueue = new(TimeProvider.System);
    private readonly ProgramRefreshFailures _failures = new();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly RuvarrDbContext _dbContext;

    public RefreshFailures()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settingsStore.Current.Returns(new RuvarrSettings(SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key"));
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Series>>(Array.Empty<Series>()));
        _dbContext = new RuvarrDbContext(
            new DbContextOptionsBuilder<RuvarrDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            _serviceProvider);
    }

    public void Dispose() => _dbContext.Dispose();

    private async Task RunAsync()
    {
        _dbContext.Set<RuvProgram>().Add(new RuvProgramBuilder().WithRuvId(RuvProgramId).WithMultipleEpisodes().Build());
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _failures.Watch(RuvProgramId);
        _syncQueue.PriorityEnqueue(RuvProgramId, "Program");

        RuvEpisodesSyncJob sut = new(
            NullLogger<RuvEpisodesSyncJob>.Instance,
            _ruv, _dbContext, _sonarr, _syncQueue, new DomainEventBroadcaster(), _settingsStore, Substitute.For<IRadarrClient>(), _failures);
        await sut.Execute(_context, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task RecordsTheRuvStep_WhenRuvReturnsAnErrorOtherThanNotFound()
    {
        // Arrange
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns(new Result<RuvTvProgram>(ApiClientErrors.RequestFailed));

        // Act
        await RunAsync();

        // Assert
        _failures.Take(RuvProgramId).ShouldBe(new RefreshStepFailures(Ruv: true, Tvdb: false));
    }

    [Fact]
    public async Task RecordsNothing_WhenRuvNoLongerHasTheProgram()
    {
        // Arrange
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns(new Result<RuvTvProgram>(ApiClientErrors.NotFound));

        // Act
        await RunAsync();

        // Assert
        _failures.Take(RuvProgramId).Any.ShouldBeFalse();
    }

    [Fact]
    public async Task RecordsTheRuvStep_WhenProcessingThrows()
    {
        // Arrange
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));

        // Act
        await RunAsync();

        // Assert
        _failures.Take(RuvProgramId).Ruv.ShouldBeTrue();
    }

    [Fact]
    public async Task RecordsTheRuvStep_WhenProcessingTimesOut()
    {
        // Arrange
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .ThrowsAsync(new TaskCanceledException("timeout", new TimeoutException()));

        // Act
        await RunAsync();

        // Assert
        _failures.Take(RuvProgramId).Ruv.ShouldBeTrue();
    }

    [Fact]
    public async Task RecordsNothing_WhenTheSyncSucceeds()
    {
        // Arrange
        _ruv.GetProgramAsync(RuvProgramId, Arg.Any<CancellationToken>())
            .Returns(new Result<RuvTvProgram>(new RuvTvProgramBuilder().WithId(RuvProgramId).WithEpisodes([]).Build()));

        // Act
        await RunAsync();

        // Assert
        _failures.Take(RuvProgramId).Any.ShouldBeFalse();
    }
}
