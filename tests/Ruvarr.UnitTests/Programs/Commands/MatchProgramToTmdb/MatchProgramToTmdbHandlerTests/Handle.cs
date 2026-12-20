using Microsoft.EntityFrameworkCore;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Tmdb;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs;
using Ruvarr.Programs.Commands.MatchProgramToTmdb;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

using TMDbLib.Objects.Exceptions;
using TMDbLib.Objects.Movies;

namespace Ruvarr.UnitTests.Programs.Commands.MatchProgramToTmdb.MatchProgramToTmdbHandlerTests;

public sealed class Handle : IDisposable
{
    private const int RuvId = 37530;
    private const int TmdbId = 9325;

    private readonly ITmdbMovieClient _tmdb = Substitute.For<ITmdbMovieClient>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ProgramRefreshNotifier _refreshNotifier = new(TimeProvider.System);
    private readonly DomainEventBroadcaster _broadcaster = new();
    private readonly RuvarrDbContext _dbContext;

    public Handle()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _dbContext = new RuvarrDbContext(
            new DbContextOptionsBuilder<RuvarrDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options,
            _serviceProvider);
    }

    public void Dispose() => _dbContext.Dispose();

    private MatchProgramToTmdbHandler CreateHandler() => new(_dbContext, _tmdb, _refreshNotifier, _broadcaster);

    private async Task<RuvProgram> AddProgramAsync(Action<RuvProgram>? arrange = null)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(RuvId).WithName("Skógarlíf").WithMovieCandidate().Build();
        arrange?.Invoke(program);
        _dbContext.Add(program);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return program;
    }

    private void DetailsReturn(int id, string title, DateTime? releaseDate) =>
        _tmdb.GetMovieAsync(id, MovieMethods.Undefined, Arg.Any<CancellationToken>())
            .Returns(new Movie { Id = id, Title = title, ReleaseDate = releaseDate, Runtime = 78 });

    private Task<RuvarrResult> MatchAsync(int tmdbId = TmdbId, int ruvId = RuvId) =>
        CreateHandler().Handle(new MatchProgramToTmdbCommand(ruvId, tmdbId), TestContext.Current.CancellationToken);

    private async Task<RuvProgram> ReloadAsync()
    {
        _dbContext.ChangeTracker.Clear();
        return await _dbContext.Set<RuvProgram>()
            .Include(x => x.Movie)
            .Include(x => x.Series)
            .SingleAsync(x => x.RuvId == RuvId, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10_000_001)]
    public async Task ReturnsOutOfRangeWithoutCallingTmdbWhenTheIdIsOutsideTheRange(int tmdbId)
    {
        // Arrange
        await AddProgramAsync();

        // Act
        RuvarrResult result = await MatchAsync(tmdbId);

        // Assert
        result.Error.ShouldBe(ProgramErrors.TmdbMovieIdOutOfRange);
        await _tmdb.DidNotReceive().GetMovieAsync(Arg.Any<int>(), Arg.Any<MovieMethods>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReturnsProgramNotFoundWhenTheProgramDoesNotExist()
    {
        // Act
        RuvarrResult result = await MatchAsync(ruvId: 999);

        // Assert
        result.Error.ShouldBe(ProgramErrors.ProgramNotFound);
    }

    [Fact]
    public async Task ReturnsMovieNotFoundWhenTmdbHasNoSuchMovie()
    {
        // Arrange
        await AddProgramAsync();
        _tmdb.GetMovieAsync(TmdbId, Arg.Any<MovieMethods>(), Arg.Any<CancellationToken>()).Returns((Movie?)null);

        // Act
        RuvarrResult result = await MatchAsync();

        // Assert
        result.Error.ShouldBe(TmdbErrors.MovieNotFound);
    }

    [Fact]
    public async Task ReturnsMovieNotFoundWhenTmdbAnswersNotFound()
    {
        // Arrange
        await AddProgramAsync();
        _tmdb.GetMovieAsync(TmdbId, Arg.Any<MovieMethods>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new NotFoundException(new TMDbStatusMessage()));

        // Act
        RuvarrResult result = await MatchAsync();

        // Assert
        result.Error.ShouldBe(TmdbErrors.MovieNotFound);
    }

    [Fact]
    public async Task ReturnsMovieWithoutReleaseDateAndLeavesTheProgramUnmatched()
    {
        // Arrange
        await AddProgramAsync();
        DetailsReturn(TmdbId, "The Jungle Book", releaseDate: null);

        // Act
        RuvarrResult result = await MatchAsync();

        // Assert
        result.Error.ShouldBe(TmdbErrors.MovieWithoutReleaseDate);
        (await ReloadAsync()).Movie.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsUnreachableWhenTheTmdbRequestFails()
    {
        // Arrange
        await AddProgramAsync();
        _tmdb.GetMovieAsync(TmdbId, Arg.Any<MovieMethods>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("down"));

        // Act
        RuvarrResult result = await MatchAsync();

        // Assert
        result.Error.ShouldBe(TmdbErrors.Unreachable);
    }

    [Fact]
    public async Task ReturnsUnreachableWhenTmdbAnswersWithAnApiError()
    {
        // Arrange
        await AddProgramAsync();
        _tmdb.GetMovieAsync(TmdbId, Arg.Any<MovieMethods>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TMDbServiceUnavailableException(new TMDbStatusMessage()));

        // Act
        RuvarrResult result = await MatchAsync();

        // Assert
        result.Error.ShouldBe(TmdbErrors.Unreachable);
    }

    [Fact]
    public async Task MatchesTheProgramToANewMovieWithItsTitleAndYear()
    {
        // Arrange
        await AddProgramAsync();
        DetailsReturn(TmdbId, "The Jungle Book", new DateTime(1967, 10, 18, 0, 0, 0, DateTimeKind.Utc));

        // Act
        RuvarrResult result = await MatchAsync();

        // Assert
        result.IsSuccess.ShouldBeTrue();
        RuvProgram program = await ReloadAsync();
        program.Movie.ShouldNotBeNull();
        program.Movie.TmdbId.ShouldBe(TmdbId);
        program.Movie.Name.ShouldBe("The Jungle Book");
        program.Movie.Year.ShouldBe(1967);
    }

    [Fact]
    public async Task ReusesTheStoredMovieWithTheSameTmdbId()
    {
        // Arrange
        _dbContext.Add(new TmdbMovieBuilder().WithId(TmdbId).WithName("The Jungle Book").WithYear(1967).Build());
        await AddProgramAsync();
        DetailsReturn(TmdbId, "The Jungle Book", new DateTime(1967, 10, 18, 0, 0, 0, DateTimeKind.Utc));

        // Act
        await MatchAsync();

        // Assert
        _dbContext.ChangeTracker.Clear();
        (await _dbContext.Set<TmdbMovie>().CountAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
        (await ReloadAsync()).Movie!.TmdbId.ShouldBe(TmdbId);
    }

    [Fact]
    public async Task ReplacesTheMovieOfAnAlreadyMatchedProgram()
    {
        // Arrange
        await AddProgramAsync(p => p.MatchTmdb(new TmdbMovieBuilder().WithId(278927).WithYear(2016).Build()));
        DetailsReturn(TmdbId, "The Jungle Book", new DateTime(1967, 10, 18, 0, 0, 0, DateTimeKind.Utc));

        // Act
        await MatchAsync();

        // Assert
        (await ReloadAsync()).Movie!.TmdbId.ShouldBe(TmdbId);
    }

    [Fact]
    public async Task ClearsTheTvdbSeriesOfTheProgram()
    {
        // Arrange
        await AddProgramAsync(p => p.MatchTvdb(new TvdbSeriesBuilder().WithId(12345).Build()));
        DetailsReturn(TmdbId, "The Jungle Book", new DateTime(1967, 10, 18, 0, 0, 0, DateTimeKind.Utc));

        // Act
        await MatchAsync();

        // Assert
        (await ReloadAsync()).Series.ShouldBeNull();
    }

    [Fact]
    public async Task QueuesTheProgramForAPrioritySync()
    {
        // Arrange
        await AddProgramAsync();
        DetailsReturn(TmdbId, "The Jungle Book", new DateTime(1967, 10, 18, 0, 0, 0, DateTimeKind.Utc));

        // Act
        await MatchAsync();

        // Assert
        _refreshNotifier.Items.ShouldHaveSingleItem().RuvId.ShouldBe(RuvId);
    }

    [Fact]
    public async Task DoesNotQueueASyncWhenTheMatchFails()
    {
        // Arrange
        await AddProgramAsync();
        DetailsReturn(TmdbId, "The Jungle Book", releaseDate: null);

        // Act
        await MatchAsync();

        // Assert
        _refreshNotifier.Items.ShouldBeEmpty();
    }
}
