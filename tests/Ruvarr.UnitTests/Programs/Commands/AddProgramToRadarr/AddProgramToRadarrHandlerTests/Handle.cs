using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.Programs;
using Ruvarr.Programs.Commands.AddProgramToRadarr;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Commands.AddProgramToRadarr.AddProgramToRadarrHandlerTests;

public sealed class Handle : IDisposable
{
    private const int TmdbId = 4441;
    private const string RootFolderPath = "/data/media/movies";
    private const int QualityProfileId = 4;

    private readonly IRadarrClient _radarr = Substitute.For<IRadarrClient>();
    private readonly IRadarrMissingMoviesCache _missingMoviesCache = Substitute.For<IRadarrMissingMoviesCache>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly RuvarrDbContext _dbContext;

    public Handle()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _dbContext = new RuvarrDbContext(
            new DbContextOptionsBuilder<RuvarrDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options,
            _serviceProvider);

        _radarr.GetRootFoldersAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrRootFolder>>([new RadarrRootFolder(1, RootFolderPath)]));
        _radarr.GetQualityProfilesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrQualityProfile>>([new RadarrQualityProfile(QualityProfileId, "HD-1080p")]));
        _radarr.AddMovieAsync(Arg.Any<RadarrAddMovieRequest>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrMovie>>([new RadarrMovie(12, TmdbId, HasFile: false, Monitored: true, IsAvailable: true)]));
        _radarr.GetMissingMoviesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyCollection<RadarrMovie>>([new RadarrMovie(12, TmdbId, HasFile: false, Monitored: true, IsAvailable: true)]));
    }

    public void Dispose() => _dbContext.Dispose();

    private AddProgramToRadarrHandler CreateSut() =>
        new(_dbContext, _radarr, _missingMoviesCache, NullLogger<AddProgramToRadarrHandler>.Instance);

    private static AddProgramToRadarrCommand Command(int ruvId = 1, int qualityProfileId = QualityProfileId, string rootFolderPath = RootFolderPath) =>
        new(ruvId, qualityProfileId, rootFolderPath);

    private async Task AddMatchedProgramAsync()
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).WithName("Stone-fjölskyldan").Build();
        program.MatchTmdb(new TmdbMovieBuilder().WithId(TmdbId).WithName("The Family Stone").WithYear(2005).Build());
        _dbContext.Add(program);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<RadarrMovieStatus> StoredStatusAsync() =>
        (await _dbContext.Set<TmdbMovie>().AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).RadarrStatus;

    [Fact]
    public async Task ReturnsProgramNotFound_WhenProgramDoesNotExist()
    {
        // Act
        RuvarrResult result = await CreateSut().Handle(Command(ruvId: 999), TestContext.Current.CancellationToken);

        // Assert
        result.Error.ShouldBe(ProgramErrors.ProgramNotFound);
        await _radarr.DidNotReceive().AddMovieAsync(Arg.Any<RadarrAddMovieRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReturnsProgramNotMatched_WhenProgramHasNoTmdbMatch()
    {
        // Arrange
        _dbContext.Add(new RuvProgramBuilder().WithRuvId(1).Build());
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        RuvarrResult result = await CreateSut().Handle(Command(), TestContext.Current.CancellationToken);

        // Assert
        result.Error.ShouldBe(ProgramErrors.ProgramNotMatched);
        await _radarr.DidNotReceive().AddMovieAsync(Arg.Any<RadarrAddMovieRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReturnsUnreachable_WhenRootFolderLookupFails()
    {
        // Arrange
        await AddMatchedProgramAsync();
        _radarr.GetRootFoldersAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrRootFolder>>(ApiClientErrors.RequestFailed));

        // Act
        RuvarrResult result = await CreateSut().Handle(Command(), TestContext.Current.CancellationToken);

        // Assert
        result.Error.ShouldBe(RadarrErrors.Unreachable);
        await _radarr.DidNotReceive().AddMovieAsync(Arg.Any<RadarrAddMovieRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReturnsInvalidRootFolderPath_WhenPathIsNotInRadarr()
    {
        // Arrange
        await AddMatchedProgramAsync();

        // Act
        RuvarrResult result = await CreateSut().Handle(Command(rootFolderPath: "/invalid"), TestContext.Current.CancellationToken);

        // Assert
        result.Error.ShouldBe(RadarrErrors.InvalidRootFolderPath);
        await _radarr.DidNotReceive().AddMovieAsync(Arg.Any<RadarrAddMovieRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReturnsUnreachable_WhenQualityProfileLookupFails()
    {
        // Arrange
        await AddMatchedProgramAsync();
        _radarr.GetQualityProfilesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrQualityProfile>>(ApiClientErrors.RequestFailed));

        // Act
        RuvarrResult result = await CreateSut().Handle(Command(), TestContext.Current.CancellationToken);

        // Assert
        result.Error.ShouldBe(RadarrErrors.Unreachable);
        await _radarr.DidNotReceive().AddMovieAsync(Arg.Any<RadarrAddMovieRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReturnsInvalidQualityProfileId_WhenProfileIsNotInRadarr()
    {
        // Arrange
        await AddMatchedProgramAsync();

        // Act
        RuvarrResult result = await CreateSut().Handle(Command(qualityProfileId: 999), TestContext.Current.CancellationToken);

        // Assert
        result.Error.ShouldBe(RadarrErrors.InvalidQualityProfileId);
        await _radarr.DidNotReceive().AddMovieAsync(Arg.Any<RadarrAddMovieRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReturnsAddMovieFailed_AndKeepsTheStoredStatus_WhenRadarrRejectsTheAdd()
    {
        // Arrange
        await AddMatchedProgramAsync();
        _radarr.AddMovieAsync(Arg.Any<RadarrAddMovieRequest>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Failure(ApiClientErrors.RequestFailed));

        // Act
        RuvarrResult result = await CreateSut().Handle(Command(), TestContext.Current.CancellationToken);

        // Assert
        result.Error.ShouldBe(RadarrErrors.AddMovieFailed);
        (await StoredStatusAsync()).ShouldBe(RadarrMovieStatus.NotTracked);
    }

    [Fact]
    public async Task PostsTheTmdbMovie_WithTheChosenRootFolderAndQualityProfile()
    {
        // Arrange
        await AddMatchedProgramAsync();

        // Act
        await CreateSut().Handle(Command(), TestContext.Current.CancellationToken);

        // Assert
        await _radarr.Received(1).AddMovieAsync(
            Arg.Is<RadarrAddMovieRequest>(r =>
                r.TmdbId == TmdbId &&
                r.Title == "The Family Stone" &&
                r.QualityProfileId == QualityProfileId &&
                r.RootFolderPath == RootFolderPath),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RefreshesTheStoredStatus_FromAFreshMissingList_AfterASuccessfulAdd()
    {
        // Arrange
        await AddMatchedProgramAsync();

        // Act
        RuvarrResult result = await CreateSut().Handle(Command(), TestContext.Current.CancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        (await StoredStatusAsync()).ShouldBe(RadarrMovieStatus.Missing);
        Received.InOrder(() =>
        {
            _radarr.AddMovieAsync(Arg.Any<RadarrAddMovieRequest>(), Arg.Any<CancellationToken>());
            _missingMoviesCache.InvalidateMissingMovies();
            _radarr.GetMissingMoviesAsync(Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task StoresThatRadarrHoldsTheMovie_AfterASuccessfulAdd()
    {
        // Arrange
        await AddMatchedProgramAsync();

        // Act
        await CreateSut().Handle(Command(), TestContext.Current.CancellationToken);

        // Assert
        TmdbMovie movie = await _dbContext.Set<TmdbMovie>().AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        movie.IsInRadarr.ShouldBeTrue();
    }

    [Fact]
    public async Task ReturnsSuccess_AndKeepsTheStoredStatus_WhenTheStatusReadFailsAfterTheAdd()
    {
        // Arrange
        await AddMatchedProgramAsync();
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrMovie>>(ApiClientErrors.RequestFailed));

        // Act
        RuvarrResult result = await CreateSut().Handle(Command(), TestContext.Current.CancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        (await StoredStatusAsync()).ShouldBe(RadarrMovieStatus.NotTracked);
    }
}
