using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.Infrastructure.Tvdb;
using Ruvarr.Infrastructure.Tvdb.Models;
using Ruvarr.ProgramRefreshQueue;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;
using Ruvarr.TvdbEpisodeLookup.Jobs;
using Ruvarr.TvdbEpisodeLookup.Notifiers;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.TvdbEpisodeLookupJobTests;

public sealed class RefreshFailures : IDisposable
{
    private const int RuvProgramId = 1;
    private const int SeriesId = 1000;

    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly ITvdbClient _tvdb = Substitute.For<ITvdbClient>();
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly ITvdbEpisodeMatcher _matcher = Substitute.For<ITvdbEpisodeMatcher>();
    private readonly TvdbEpisodeLookupNotifier _notifier = new();
    private readonly ProgramRefreshFailures _failures = new();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly RuvarrDbContext _dbContext;

    public RefreshFailures()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _sonarr.GetMissingEpisodesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<MissingEpisode>());
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<Ruvarr.Infrastructure.Sonarr.Models.Series>());
        _settingsStore.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key",
            TvdbApiKey: "tvdb-key", TmdbApiKey: "tmdb-key"));
        _dbContext = new RuvarrDbContext(
            new DbContextOptionsBuilder<RuvarrDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            _serviceProvider);
    }

    public void Dispose() => _dbContext.Dispose();

    private async Task RunAsync(bool matched = true)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(RuvProgramId).WithMultipleEpisodes().Build();
        if (matched)
        {
            program.MatchTvdb(new TvdbSeriesBuilder().WithId(SeriesId).Build());
        }

        _dbContext.Set<RuvProgram>().Add(program);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _failures.Watch(RuvProgramId);
        _notifier.PriorityEnqueue(RuvProgramId, program.Name);

        TvdbEpisodeLookupJob sut = new(
            NullLogger<TvdbEpisodeLookupJob>.Instance,
            _dbContext, _tvdb, _sonarr, _notifier, new DomainEventBroadcaster(), _settingsStore, _matcher, _failures);
        await sut.Execute(_context, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task RecordsTheTvdbStep_WhenTvdbReturnsNoSeriesData()
    {
        // Arrange
        _tvdb.GetSeriesAsync(SeriesId, Arg.Any<CancellationToken>()).Returns((SeriesData?)null);

        // Act
        await RunAsync();

        // Assert
        _failures.Take(RuvProgramId).ShouldBe(new RefreshStepFailures(Ruv: false, Tvdb: true));
    }

    [Fact]
    public async Task RecordsTheTvdbStep_WhenTheLookupThrows()
    {
        // Arrange
        _tvdb.GetSeriesAsync(SeriesId, Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("TVDB API unavailable"));

        // Act
        await RunAsync();

        // Assert
        _failures.Take(RuvProgramId).Tvdb.ShouldBeTrue();
    }

    [Fact]
    public async Task RecordsTheTvdbStep_WhenTheLookupTimesOut()
    {
        // Arrange
        _tvdb.GetSeriesAsync(SeriesId, Arg.Any<CancellationToken>())
            .ThrowsAsync(new TaskCanceledException("HttpClient timeout"));

        // Act
        await RunAsync();

        // Assert
        _failures.Take(RuvProgramId).Tvdb.ShouldBeTrue();
    }

    [Fact]
    public async Task RecordsNothing_WhenTheProgramHasNoSeries()
    {
        // Act
        await RunAsync(matched: false);

        // Assert
        _failures.Take(RuvProgramId).Any.ShouldBeFalse();
    }

    [Fact]
    public async Task RecordsNothing_WhenTheLookupSucceeds()
    {
        // Arrange
        _tvdb.GetSeriesAsync(SeriesId, Arg.Any<CancellationToken>())
            .Returns(new TvdbSeriesDataBuilder().WithId(SeriesId).Build());

        // Act
        await RunAsync();

        // Assert
        _failures.Take(RuvProgramId).Any.ShouldBeFalse();
    }
}
