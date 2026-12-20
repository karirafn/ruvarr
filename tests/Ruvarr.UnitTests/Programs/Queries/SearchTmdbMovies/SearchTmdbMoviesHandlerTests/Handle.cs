using Microsoft.Extensions.Caching.Memory;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

using Ruvarr.Contracts;
using Ruvarr.Infrastructure.Tmdb;
using Ruvarr.Programs.Queries.SearchTmdbMovies;

using Shouldly;

using TMDbLib.Objects.Exceptions;
using TMDbLib.Objects.General;
using TMDbLib.Objects.Movies;
using TMDbLib.Objects.Search;

namespace Ruvarr.UnitTests.Programs.Queries.SearchTmdbMovies.SearchTmdbMoviesHandlerTests;

public sealed class Handle : IDisposable
{
    private const string Title = "The Jungle Book";

    private readonly ITmdbMovieClient _tmdb = Substitute.For<ITmdbMovieClient>();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 512 });
    private readonly SearchTmdbMoviesHandler _sut;

    public Handle()
    {
        _sut = new SearchTmdbMoviesHandler(_tmdb, _cache);
    }

    public void Dispose() => _cache.Dispose();

    private void SearchReturns(params SearchMovie[] results) =>
        _tmdb.SearchMovieAsync(Title, Arg.Any<CancellationToken>())
            .Returns(new SearchContainer<SearchMovie> { Results = [.. results] });

    private void DetailsReturn(int id, int? runtime) =>
        _tmdb.GetMovieAsync(id, MovieMethods.Undefined, Arg.Any<CancellationToken>())
            .Returns(new Movie { Id = id, Title = Title, Runtime = runtime });

    private static SearchMovie Result(int id, DateTime? releaseDate = null, string? posterPath = null) =>
        new() { Id = id, Title = Title, OriginalTitle = Title, ReleaseDate = releaseDate, PosterPath = posterPath };

    private Task<IReadOnlyList<TmdbMovieSuggestion>> SearchAsync() =>
        _sut.Handle(new SearchTmdbMoviesQuery(Title), TestContext.Current.CancellationToken);

    [Fact]
    public async Task MapsTitleYearRuntimeAndPoster()
    {
        // Arrange
        SearchReturns(Result(9325, new DateTime(1967, 10, 18, 0, 0, 0, DateTimeKind.Utc), "/abc.jpg"));
        DetailsReturn(9325, 78);

        // Act
        IReadOnlyList<TmdbMovieSuggestion> result = await SearchAsync();

        // Assert
        TmdbMovieSuggestion suggestion = result.ShouldHaveSingleItem();
        suggestion.TmdbId.ShouldBe(9325);
        suggestion.Title.ShouldBe(Title);
        suggestion.Year.ShouldBe(1967);
        suggestion.RuntimeMinutes.ShouldBe(78);
        suggestion.PosterUrl.ShouldBe(new Uri("https://image.tmdb.org/t/p/w92/abc.jpg"));
    }

    [Fact]
    public async Task LeavesYearAndPosterEmptyWhenTmdbHasNone()
    {
        // Arrange
        SearchReturns(Result(9325));
        DetailsReturn(9325, 78);

        // Act
        IReadOnlyList<TmdbMovieSuggestion> result = await SearchAsync();

        // Assert
        TmdbMovieSuggestion suggestion = result.ShouldHaveSingleItem();
        suggestion.Year.ShouldBeNull();
        suggestion.PosterUrl.ShouldBeNull();
    }

    [Fact]
    public async Task KeepsOnlyMovieResults()
    {
        // Arrange
        SearchMovie tv = Result(2);
        tv.MediaType = MediaType.Tv;
        SearchReturns(Result(1), tv);
        DetailsReturn(1, 90);

        // Act
        IReadOnlyList<TmdbMovieSuggestion> result = await SearchAsync();

        // Assert
        result.ShouldHaveSingleItem().TmdbId.ShouldBe(1);
    }

    [Fact]
    public async Task ReadsRuntimeForTheFirstTenResultsOnly()
    {
        // Arrange
        SearchReturns([.. Enumerable.Range(1, 12).Select(id => Result(id))]);
        foreach (int id in Enumerable.Range(1, 12))
        {
            DetailsReturn(id, 90);
        }

        // Act
        IReadOnlyList<TmdbMovieSuggestion> result = await SearchAsync();

        // Assert
        result.Count.ShouldBe(12);
        result.Take(10).ShouldAllBe(x => x.RuntimeMinutes == 90);
        result.Skip(10).ShouldAllBe(x => x.RuntimeMinutes == null);
        await _tmdb.Received(10).GetMovieAsync(Arg.Any<int>(), Arg.Any<MovieMethods>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReturnsEmptyListWhenTmdbReturnsNoResults()
    {
        // Arrange
        _tmdb.SearchMovieAsync(Title, Arg.Any<CancellationToken>()).Returns((SearchContainer<SearchMovie>?)null);

        // Act
        IReadOnlyList<TmdbMovieSuggestion> result = await SearchAsync();

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task CachesResultsPerSearchText()
    {
        // Arrange
        SearchReturns(Result(9325));
        DetailsReturn(9325, 78);

        // Act
        await SearchAsync();
        IReadOnlyList<TmdbMovieSuggestion> result = await SearchAsync();

        // Assert
        result.ShouldHaveSingleItem();
        await _tmdb.Received(1).SearchMovieAsync(Title, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LeavesRuntimeEmptyForAResultWhoseDetailsFail()
    {
        // Arrange
        SearchReturns(Result(1), Result(2));
        _tmdb.GetMovieAsync(1, Arg.Any<MovieMethods>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("down"));
        DetailsReturn(2, 106);

        // Act
        IReadOnlyList<TmdbMovieSuggestion> result = await SearchAsync();

        // Assert
        result[0].RuntimeMinutes.ShouldBeNull();
        result[1].RuntimeMinutes.ShouldBe(106);
    }

    [Fact]
    public async Task DoesNotCacheAResultWithFailedDetails()
    {
        // Arrange
        SearchReturns(Result(1));
        _tmdb.GetMovieAsync(1, Arg.Any<MovieMethods>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TMDbServiceUnavailableException(new TMDbStatusMessage()));

        // Act
        await SearchAsync();
        await SearchAsync();

        // Assert
        await _tmdb.Received(2).SearchMovieAsync(Title, Arg.Any<CancellationToken>());
    }
}
