using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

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

public sealed class MultipleEpisodesGuard : IDisposable
{
    private readonly ITvdbClient _tvdb = Substitute.For<ITvdbClient>();
    private readonly TvdbSeriesLookupNotifier _lookupQueue = new();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly RuvarrDbContext _dbContext;

    public MultipleEpisodesGuard()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _context.CancellationToken.Returns(CancellationToken.None);
        _settingsStore.Current.Returns(new RuvarrSettings(TvdbApiKey: "tvdb-key"));
        _dbContext = new RuvarrDbContext(
            new DbContextOptionsBuilder<RuvarrDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options,
            _serviceProvider);
        _tvdb.SearchAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(new SearchResponse(
                Status: "success",
                Data: [],
                Links: new Links(Prev: null, Self: new Uri("http://test.com"), Next: null, TotalItems: 0, PageSize: 100)));
    }

    public void Dispose() => _dbContext.Dispose();

    private TvdbSeriesLookupJob CreateJob() => new(
        NullLogger<TvdbSeriesLookupJob>.Instance,
        _dbContext,
        _tvdb,
        _lookupQueue,
        new DomainEventBroadcaster(),
        _settingsStore,
        new ProgramRefreshFailures());

    private async Task<RuvProgram> EnqueueSingleEpisodeProgramAsync()
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).WithMovieCandidate().Build();
        _dbContext.Add(program);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _lookupQueue.Enqueue(1, program.Name);
        return program;
    }

    [Fact]
    public async Task DoesNotSearchTvdbForASingleEpisodeProgram()
    {
        // Arrange
        await EnqueueSingleEpisodeProgramAsync();

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        await _tvdb.DidNotReceive().SearchAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DoesNotScheduleALookupForASingleEpisodeProgram()
    {
        // Arrange
        RuvProgram program = await EnqueueSingleEpisodeProgramAsync();

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        program.LookupCount.ShouldBe(0);
        program.NextLookup.ShouldBeNull();
    }

    [Fact]
    public async Task CompletesTheQueueItemOfASingleEpisodeProgram()
    {
        // Arrange
        await EnqueueSingleEpisodeProgramAsync();

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        _lookupQueue.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task DoesNotSearchTvdbForAProgramWhoseMatchWasRemovedAfterItWasQueued()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder().WithRuvId(2).WithMultipleEpisodes().Build();
        _dbContext.Add(program);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _lookupQueue.Enqueue(2, program.Name);
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(1000).Build());
        program.LeaveUnmatched();
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        await _tvdb.DidNotReceive().SearchAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<CancellationToken>());
        program.NextLookup.ShouldBeNull();
        _lookupQueue.Items.ShouldBeEmpty();
    }
}
