using TMDbLib.Objects.General;
using TMDbLib.Objects.Movies;
using TMDbLib.Objects.Search;

namespace Ruvarr.Infrastructure.Tmdb;

internal sealed class TmdbMovieClient(TmdbClientProvider tmdbClientProvider) : ITmdbMovieClient
{
    public async Task<SearchContainer<SearchMovie>?> SearchMovieAsync(string query, CancellationToken cancellationToken) =>
        await tmdbClientProvider.Client.SearchMovieAsync(query, cancellationToken: cancellationToken);

    public async Task<Movie?> GetMovieAsync(int movieId, MovieMethods extraMethods, CancellationToken cancellationToken) =>
        await tmdbClientProvider.Client.GetMovieAsync(movieId, extraMethods, cancellationToken);
}