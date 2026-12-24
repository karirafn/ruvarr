using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Radarr;

public sealed class RadarrMovieStatusLookupTests
{
    private const int TmdbId = 771;

    private readonly IRadarrClient _radarr = Substitute.For<IRadarrClient>();

    public RadarrMovieStatusLookupTests() => GivenMissing();

    private static RadarrMovie Movie(int tmdbId = TmdbId, bool hasFile = false, bool monitored = true, bool isAvailable = true) =>
        new(Id: tmdbId + 1000, TmdbId: tmdbId, HasFile: hasFile, Monitored: monitored, IsAvailable: isAvailable);

    private void GivenMovies(params RadarrMovie[] movies) =>
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrMovie>>(movies));

    private void GivenMissing(params RadarrMovie[] movies) =>
        _radarr.GetMissingMoviesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyCollection<RadarrMovie>>(movies));

    private Task<Result<RadarrMovieLookup>> LookUpAsync() =>
        _radarr.GetMovieStatusAsync(TmdbId, TestContext.Current.CancellationToken);

    [Fact]
    public async Task MovieAbsentFromRadarr_IsNotTracked()
    {
        // Arrange
        GivenMovies();

        // Act
        Result<RadarrMovieLookup> result = await LookUpAsync();

        // Assert
        result.FromResult().Status.ShouldBe(RadarrMovieStatus.NotTracked);
    }

    [Fact]
    public async Task MovieWithFile_IsDownloaded_EvenWhenOnTheMissingList()
    {
        // Arrange
        GivenMovies(Movie(hasFile: true));
        GivenMissing(Movie());

        // Act
        Result<RadarrMovieLookup> result = await LookUpAsync();

        // Assert
        result.FromResult().Status.ShouldBe(RadarrMovieStatus.Downloaded);
    }

    [Fact]
    public async Task MovieOnTheMissingList_IsMissing()
    {
        // Arrange
        GivenMovies(Movie());
        GivenMissing(Movie(tmdbId: 5), Movie());

        // Act
        Result<RadarrMovieLookup> result = await LookUpAsync();

        // Assert
        result.FromResult().Status.ShouldBe(RadarrMovieStatus.Missing);
    }

    [Fact]
    public async Task MovieWithoutFileAndNotOnTheMissingList_IsNotTracked()
    {
        // Arrange
        GivenMovies(Movie());
        GivenMissing(Movie(tmdbId: 5));

        // Act
        Result<RadarrMovieLookup> result = await LookUpAsync();

        // Assert
        result.FromResult().Status.ShouldBe(RadarrMovieStatus.NotTracked);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task UnmonitoredOrUnavailableMovie_IsNotTracked_EvenWhenOnACachedMissingList(bool monitored, bool isAvailable)
    {
        // Arrange
        GivenMovies(Movie(monitored: monitored, isAvailable: isAvailable));
        GivenMissing(Movie());

        // Act
        Result<RadarrMovieLookup> result = await LookUpAsync();

        // Assert
        result.FromResult().Status.ShouldBe(RadarrMovieStatus.NotTracked);
    }

    [Fact]
    public async Task MovieAbsentFromRadarr_IsNotInRadarr()
    {
        // Arrange
        GivenMovies(Movie(tmdbId: 5));

        // Act
        Result<RadarrMovieLookup> result = await LookUpAsync();

        // Assert
        result.FromResult().IsInRadarr.ShouldBeFalse();
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    public async Task MovieRadarrHolds_IsInRadarr_WhetherOrNotMonitoredOrDownloaded(bool hasFile, bool monitored, bool isAvailable)
    {
        // Arrange
        GivenMovies(Movie(hasFile: hasFile, monitored: monitored, isAvailable: isAvailable));

        // Act
        Result<RadarrMovieLookup> result = await LookUpAsync();

        // Assert
        result.FromResult().IsInRadarr.ShouldBeTrue();
    }

    [Fact]
    public async Task FailedMovieRead_ReturnsTheError()
    {
        // Arrange
        _radarr.GetMoviesAsync(TmdbId, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrMovie>>(ApiClientErrors.RequestFailed));

        // Act
        Result<RadarrMovieLookup> result = await LookUpAsync();

        // Assert
        result.Error.ShouldBe(ApiClientErrors.RequestFailed);
    }

    [Fact]
    public async Task FailedMissingListRead_ReturnsTheError()
    {
        // Arrange
        GivenMovies(Movie());
        _radarr.GetMissingMoviesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyCollection<RadarrMovie>>(ApiClientErrors.RequestFailed));

        // Act
        Result<RadarrMovieLookup> result = await LookUpAsync();

        // Assert
        result.Error.ShouldBe(ApiClientErrors.RequestFailed);
    }
}