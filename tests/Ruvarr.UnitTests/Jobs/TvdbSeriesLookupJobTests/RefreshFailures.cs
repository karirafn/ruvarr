using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Tvdb;
using Ruvarr.Infrastructure.Tvdb.Models;
using Ruvarr.ProgramRefreshQueue;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;
using Ruvarr.TvdbSeriesLookup.Jobs;
using Ruvarr.TvdbSeriesLookup.Notifiers;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.TvdbSeriesLookupJobTests;

public sealed class RefreshFailures : IDisposable
{
    private const int RuvProgramId = 1;

    private readonly ITvdbClient _tvdb = Substitute.For<ITvdbClient>();
    private readonly TvdbSeriesLookupNotifier _lookupQueue = new();
    private readonly ProgramRefreshFailures _failures = new();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly RuvarrDbContext _dbContext;

    public RefreshFailures()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settingsStore.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://sonarr", SonarrApiKey: "key",
            TvdbApiKey: "tvdb-key", TmdbApiKey: "tmdb-key"));
        _dbContext = new RuvarrDbContext(
            new DbContextOptionsBuilder<RuvarrDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            _serviceProvider);
    }

    public void Dispose() => _dbContext.Dispose();

    private Task<SearchResponse> Search() =>
        _tvdb.SearchAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<CancellationToken>());

    private async Task RunAsync()
    {
        RuvProgram program = new RuvProgramBuilder()
            .WithMultipleEpisodes()
            .WithRuvId(RuvProgramId)
            .WithName("Test Program")
            .WithForeignName(null)
            .Build();
        _dbContext.Set<RuvProgram>().Add(program);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _failures.Watch(RuvProgramId);
        _lookupQueue.PriorityEnqueue(RuvProgramId, program.Name);

        TvdbSeriesLookupJob sut = new(
            NullLogger<TvdbSeriesLookupJob>.Instance,
            _dbContext,
            _tvdb,
            _lookupQueue,
            new DomainEventBroadcaster(),
            _settingsStore,
            _failures);
        await sut.Execute(_context, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task RecordsTheTvdbStep_WhenTheLookupThrows()
    {
        // Arrange
        Search().ThrowsAsync(new HttpRequestException("TVDB API unavailable"));

        // Act
        await RunAsync();

        // Assert
        _failures.Take(RuvProgramId).ShouldBe(new RefreshStepFailures(Ruv: false, Tvdb: true));
    }

    [Fact]
    public async Task RecordsTheTvdbStep_WhenTheLookupTimesOut()
    {
        // Arrange
        Search().ThrowsAsync(new TaskCanceledException("HttpClient timeout"));

        // Act
        await RunAsync();

        // Assert
        _failures.Take(RuvProgramId).Tvdb.ShouldBeTrue();
    }

    [Fact]
    public async Task RecordsNothing_WhenNoSeriesIsFound()
    {
        // Arrange
        Search().Returns(new SearchResponse(
            Status: "success",
            Data: [],
            Links: new Links(Prev: null, Self: new Uri("http://test.com"), Next: null, TotalItems: 0, PageSize: 0)));

        // Act
        await RunAsync();

        // Assert
        _failures.Take(RuvProgramId).Any.ShouldBeFalse();
    }
}
