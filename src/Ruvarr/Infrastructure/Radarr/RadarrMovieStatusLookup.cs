using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Infrastructure.Radarr.Models;

namespace Ruvarr.Infrastructure.Radarr;

internal static class RadarrMovieStatusLookup
{
    /// <summary>
    /// Looks up the Radarr movie status of the movie with <paramref name="tmdbId"/>, and whether Radarr holds it.
    /// A failed read returns its error, never a status, so the caller keeps the values it stored.
    /// </summary>
    public static async Task<Result<RadarrMovieLookup>> GetMovieStatusAsync(
        this IRadarrClient radarr,
        int tmdbId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(radarr);

        Result<IReadOnlyList<RadarrMovie>> moviesResult = await radarr.GetMoviesAsync(tmdbId, cancellationToken);

        if (moviesResult.IsFailure)
        {
            return moviesResult.Error;
        }

        if (moviesResult.FromResult().FirstOrDefault(m => m.TmdbId == tmdbId) is not RadarrMovie movie)
        {
            return RadarrMovieLookup.Absent;
        }

        // hasFile wins over the (cached) missing list, so a stale list cannot show a downloaded movie as Missing.
        if (movie.HasFile)
        {
            return RadarrMovieLookup.Held(RadarrMovieStatus.Downloaded);
        }

        // The movie's own monitored and availability flags are fresh, so a stale list cannot queue a movie that
        // Radarr was told to stop wanting, or one that Radarr does not yet consider released.
        if (!movie.Monitored || !movie.IsAvailable)
        {
            return RadarrMovieLookup.Held(RadarrMovieStatus.NotTracked);
        }

        Result<IReadOnlyCollection<RadarrMovie>> missingResult = await radarr.GetMissingMoviesAsync(cancellationToken);

        if (missingResult.IsFailure)
        {
            return missingResult.Error;
        }

        return RadarrMovieLookup.Held(missingResult.FromResult().Any(m => m.TmdbId == tmdbId)
            ? RadarrMovieStatus.Missing
            : RadarrMovieStatus.NotTracked);
    }
}