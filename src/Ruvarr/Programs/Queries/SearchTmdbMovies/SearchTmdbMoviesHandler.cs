using Microsoft.Extensions.Caching.Memory;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Infrastructure.Tmdb;

using TMDbLib.Objects.Exceptions;
using TMDbLib.Objects.General;
using TMDbLib.Objects.Movies;
using TMDbLib.Objects.Search;

namespace Ruvarr.Programs.Queries.SearchTmdbMovies;

internal sealed class SearchTmdbMoviesHandler(ITmdbMovieClient tmdb, IMemoryCache cache)
    : IRequestHandler<SearchTmdbMoviesQuery, IReadOnlyList<TmdbMovieSuggestion>>
{
    private const int MaxResults = 20;

    // TMDB search results carry no runtime; each one needs its own details call, capped to respect TMDB's rate limit.
    private const int MaxDetailsCalls = 10;

    public async Task<IReadOnlyList<TmdbMovieSuggestion>> Handle(SearchTmdbMoviesQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        string cacheKey = $"tmdb-search-movies-{request.SearchText}";

        if (cache.TryGetValue(cacheKey, out IReadOnlyList<TmdbMovieSuggestion>? cached))
        {
            return cached!;
        }

        SearchContainer<SearchMovie>? response = await tmdb.SearchMovieAsync(request.SearchText, cancellationToken);

        List<SearchMovie> movies = [.. (response?.Results ?? [])
            .Where(x => x.MediaType == MediaType.Movie)
            .Take(MaxResults)];

        List<TmdbMovieSuggestion> suggestions = [];
        bool anyDetailsFailed = false;
        for (int i = 0; i < movies.Count; i++)
        {
            SearchMovie movie = movies[i];
            int? runtime = null;
            if (i < MaxDetailsCalls)
            {
                try
                {
                    Movie? details = await tmdb.GetMovieAsync(movie.Id, MovieMethods.Undefined, cancellationToken);
                    runtime = details?.Runtime;
                }
                catch (Exception ex) when (ex is TMDbException or HttpRequestException)
                {
                    anyDetailsFailed = true;
                }
            }

            suggestions.Add(new TmdbMovieSuggestion(
                movie.Id,
                movie.Title ?? movie.OriginalTitle ?? string.Empty,
                movie.ReleaseDate?.Year,
                runtime,
                string.IsNullOrWhiteSpace(movie.PosterPath) ? null : new Uri($"https://image.tmdb.org/t/p/w92{movie.PosterPath}")));
        }

        // A row missing its runtime after a failed call would hide the runtime marker for the whole cache lifetime.
        if (!anyDetailsFailed)
        {
            cache.Set<IReadOnlyList<TmdbMovieSuggestion>>(cacheKey, suggestions, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5),
                Size = 1
            });
        }

        return suggestions;
    }
}
