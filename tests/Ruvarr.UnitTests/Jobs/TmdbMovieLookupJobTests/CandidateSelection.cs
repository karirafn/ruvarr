using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Tmdb;
using Ruvarr.Jobs;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.TmdbMovieLookupJobTests;

public sealed class CandidateSelection : IDisposable
{
    private readonly ITmdbMovieClient _tmdb = Substitute.For<ITmdbMovieClient>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly RuvarrDbContext _dbContext;

    public CandidateSelection()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _context.CancellationToken.Returns(CancellationToken.None);
        _settingsStore.Current.Returns(new RuvarrSettings(TmdbApiKey: "tmdb-key"));
        _dbContext = new RuvarrDbContext(
            new DbContextOptionsBuilder<RuvarrDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options,
            _serviceProvider);
    }

    public void Dispose() => _dbContext.Dispose();

    private TmdbMovieLookupJob CreateJob() => new(
        NullLogger<TmdbMovieLookupJob>.Instance, _dbContext, _tmdb, _settingsStore, Substitute.For<IRadarrClient>());

    private static void AddEpisode(RuvProgram program) =>
        program.TryAddEpisode(
            "ep-1",
            new Uri("https://example.test/ep"),
            "Title",
            "Description",
            new DateTime(2025, 12, 20, 20, 0, 0, DateTimeKind.Utc),
            TimeSpan.FromMinutes(98));

    private async Task SaveAsync(RuvProgram program)
    {
        _dbContext.Add(program);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task SearchesACandidateWithAnEpisode()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder().WithForeignName("Home Alone").WithMovieCandidate().Build();
        AddEpisode(program);
        await SaveAsync(program);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        await _tmdb.Received(1).SearchMovieAsync("Home Alone", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SearchesACandidateWhoseEpisodeArrivedUntitled()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder().WithName("Aleinn heima").WithForeignName(null).WithMovieCandidate().Build();
        program.TryAddEpisode(
            "ep-1",
            new Uri("https://example.test/ep"),
            null,
            "Description",
            new DateTime(2025, 12, 20, 20, 0, 0, DateTimeKind.Utc),
            TimeSpan.FromMinutes(98));
        await SaveAsync(program);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        await _tmdb.Received(1).SearchMovieAsync("Aleinn heima", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LeavesACandidateWithoutAnEpisodeUntouched()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).WithMovieCandidate().Build();
        await SaveAsync(program);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        await _tmdb.DidNotReceive().SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        _dbContext.ChangeTracker.Clear();
        RuvProgram stored = await _dbContext.Set<RuvProgram>().SingleAsync(TestContext.Current.CancellationToken);
        stored.LookupCount.ShouldBe(0);
        stored.NextLookup.ShouldBeNull();
    }

    [Fact]
    public async Task SkipsASingleEpisodeProgramThatIsNotACandidate()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder().Build();
        AddEpisode(program);
        await SaveAsync(program);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        await _tmdb.DidNotReceive().SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SkipsACandidateThatHoldsASeries()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder().WithMovieCandidate().Build();
        program.MatchTvdb(new TvdbSeriesBuilder().Build());
        AddEpisode(program);
        await SaveAsync(program);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        await _tmdb.DidNotReceive().SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SkipsACandidateThatHoldsAMovie()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder().WithMovieCandidate().Build();
        program.MatchTmdb(new TmdbMovieBuilder().Build());
        AddEpisode(program);
        await SaveAsync(program);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        await _tmdb.DidNotReceive().SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SkipsACandidateWhoseLookupIsNotDue()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder().WithMovieCandidate().Build();
        program.ScheduleLookup();
        AddEpisode(program);
        await SaveAsync(program);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        await _tmdb.DidNotReceive().SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SkipsACandidateWhoseMatchWasRemoved()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder().WithMovieCandidate().Build();
        program.MatchTmdb(new TmdbMovieBuilder().Build());
        program.LeaveUnmatched();
        AddEpisode(program);
        await SaveAsync(program);

        // Act
        await CreateJob().Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        await _tmdb.DidNotReceive().SearchMovieAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }
}
