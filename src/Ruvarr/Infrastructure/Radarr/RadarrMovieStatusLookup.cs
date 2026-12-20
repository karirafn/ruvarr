using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Infrastructure.Radarr.Models;

namespace Ruvarr.Infrastructure.Radarr;

internal static class RadarrMovieStatusLookup
{
    /// <summary>
    /// Looks up the Radarr movie status of the movie with <paramref name="tmdbId"/>. A failed read returns
    /// its error, never a status, so the caller keeps the status it stored.
    /// </summary>
    public static async Task<Result<RadarrMovieStatus>> GetMovieStatusAsync(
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
            return RadarrMovieStatus.NotTracked;
        }

        // hasFile wins over the (cached) missing list, so a stale list cannot show a downloaded movie as Missing.
        if (movie.HasFile)
        {
            return RadarrMovieStatus.Downloaded;
        }

        // The movie's own monitored and availability flags are fresh, so a stale list cannot queue a movie that
        // Radarr was told to stop wanting, or one that Radarr does not yet consider released.
        if (!movie.Monitored || !movie.IsAvailable)
        {
            return RadarrMovieStatus.NotTracked;
        }

        Result<IReadOnlyCollection<RadarrMovie>> missingResult = await radarr.GetMissingMoviesAsync(cancellationToken);

        if (missingResult.IsFailure)
        {
            return missingResult.Error;
        }

        return missingResult.FromResult().Any(m => m.TmdbId == tmdbId)
            ? RadarrMovieStatus.Missing
            : RadarrMovieStatus.NotTracked;
    }
}