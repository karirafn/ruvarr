using TMDbLib.Objects.General;
using TMDbLib.Objects.Movies;
using TMDbLib.Objects.Search;

namespace Ruvarr.Infrastructure.Tmdb;

internal interface ITmdbMovieClient
{
    Task<SearchContainer<SearchMovie>?> SearchMovieAsync(string query, CancellationToken cancellationToken);

    Task<Movie?> GetMovieAsync(int movieId, MovieMethods extraMethods, CancellationToken cancellationToken);
}