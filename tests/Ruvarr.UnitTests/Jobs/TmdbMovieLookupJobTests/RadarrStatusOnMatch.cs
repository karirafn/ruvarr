using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.Infrastructure.Tmdb;
using Ruvarr.Jobs;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;

using Shouldly;

using TMDbLib.Objects.General;
using TMDbLib.Objects.Movies;
using TMDbLib.Objects.Search;

namespace Ruvarr.UnitTests.Jobs.TmdbMovieLookupJobTests;

public sealed class RadarrStatusOnMatch : IDisposable
{
    private const string Title = "Home Alone";
    private const int TmdbId = 771;

    private readonly ITmdbMovieClient _tmdb = Substitute.For<ITmdbMovieClient>();
    private readonly IRadarrClient _radarr = Substitute.For<IRadarrClient>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly RuvarrDbContext _dbContext;

    public RadarrStatusOnMatch()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _context.CancellationToken.Returns(CancellationToken.None);
        GivenRadarrConfigured(true);
        _dbContext = new RuvarrDbContext(
            new DbContextOptionsBuilder<RuvarrDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options,
            _serviceProvider);

        _tmdb.SearchMovieAsync(Title, Arg.Any<CancellationToken>())
            .Returns(new SearchContainer<SearchMovie> { Results = [new() { Id = TmdbId, Title = Title, OriginalTitle = Title }] });
        _tmdb.GetMovieAsync(TmdbId, Arg.Any<MovieMethods>(), Arg.Any<CancellationToken>())
            .Returns(new Movie { Id = TmdbId, Title = Title, Runtime = 103, ReleaseDate = new DateTime(1990, 11, 16, 0, 0, 0, DateTimeKind.Utc) });
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrMovie>>([new RadarrMovie(12, TmdbId, HasFile: false, Monitored: true, IsAvailable: true)]));
        _radarr.GetMissingMoviesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyCollection<RadarrMovie>>([new RadarrMovie(12, TmdbId, HasFile: false, Monitored: true, IsAvailable: true)]));
    }

    public void Dispose() => _dbContext.Dispose();

    private void GivenRadarrConfigured(bool configured) =>
        _settingsStore.Current.Returns(new RuvarrSettings(
            TmdbApiKey: "tmdb-key",
            RadarrBaseAddress: configured ? "http://radarr:7878" : "",
            RadarrApiKey: configured ? "radarr-key" : ""));

    private async Task AddCandidateAsync()
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).WithName("Aleinn heima").WithForeignName(Title).WithMovieCandidate().Build();
        program.TryAddEpisode("1-1", new Uri("https://example.test/ep"), "Aleinn heima", "", new DateTime(2025, 12, 24, 20, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(98));
        _dbContext.Add(program);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task RunAsync() =>
        await new TmdbMovieLookupJob(NullLogger<TmdbMovieLookupJob>.Instance, _dbContext, _tmdb, _settingsStore, _radarr)
            .Execute(_context, TestContext.Current.CancellationToken);

    private async Task<TmdbMovie> StoredMovieAsync()
    {
        _dbContext.ChangeTracker.Clear();
        return await _dbContext.Set<TmdbMovie>().SingleAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Match_StoresTheRadarrMovieStatus()
    {
        // Arrange
        await AddCandidateAsync();

        // Act
        await RunAsync();

        // Assert
        (await StoredMovieAsync()).RadarrStatus.ShouldBe(RadarrMovieStatus.Missing);
    }

    [Fact]
    public async Task Match_StoresThatRadarrHoldsTheMovie_WhenItIsUnmonitored()
    {
        // Arrange
        await AddCandidateAsync();
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrMovie>>([new RadarrMovie(12, TmdbId, HasFile: false, Monitored: false, IsAvailable: true)]));

        // Act
        await RunAsync();

        // Assert
        TmdbMovie movie = await StoredMovieAsync();
        movie.RadarrStatus.ShouldBe(RadarrMovieStatus.NotTracked);
        movie.IsInRadarr.ShouldBeTrue();
    }

    [Fact]
    public async Task Match_KeepsTheStoredStatus_WhenTheRadarrReadFails()
    {
        // Arrange
        await AddCandidateAsync();
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrMovie>>(ApiClientErrors.RequestFailed));

        // Act
        await RunAsync();

        // Assert
        TmdbMovie movie = await StoredMovieAsync();
        movie.RadarrStatus.ShouldBe(RadarrMovieStatus.NotTracked);
    }

    [Fact]
    public async Task Match_ReadsNothingFromRadarr_WhenRadarrIsNotConfigured()
    {
        // Arrange
        GivenRadarrConfigured(false);
        await AddCandidateAsync();

        // Act
        await RunAsync();

        // Assert
        _radarr.ReceivedCalls().ShouldBeEmpty();
        (await StoredMovieAsync()).RadarrStatus.ShouldBe(RadarrMovieStatus.NotTracked);
    }
}