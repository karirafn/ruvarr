using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;

namespace Ruvarr.RadarrWebhook.Commands.ReceiveRadarrWebhook;

// A delivery only nudges a refresh of the movie's Radarr status; the status is read from Radarr's API.
internal sealed class ReceiveRadarrWebhookHandler(
    RuvarrDbContext dbContext,
    ISettingsStore settingsStore,
    IRadarrClient radarr,
    IRadarrMissingMoviesCache missingMoviesCache,
    ILogger<ReceiveRadarrWebhookHandler> logger) : IRequestHandler<ReceiveRadarrWebhookCommand>
{
    // An upgrade is delivered as Download.
    private static readonly HashSet<string> FileEventTypes = new(StringComparer.Ordinal)
    {
        "Download",
        "Rename",
        "MovieFileDelete",
        "MovieDelete",
    };

    public async Task<RuvarrResult> Handle(ReceiveRadarrWebhookCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.EventType is null
            || !FileEventTypes.Contains(request.EventType)
            || request.Movie?.TmdbId is not int tmdbId)
        {
            logger.LogDebug("Ignoring Radarr webhook delivery {EventType}", request.EventType);
            return RuvarrResult.Success;
        }

        if (!settingsStore.Current.IsRadarrConfigured)
        {
            logger.LogDebug("Ignoring Radarr webhook delivery {EventType}: Radarr is not configured", request.EventType);
            return RuvarrResult.Success;
        }

        TmdbMovie? movie = await dbContext.Set<TmdbMovie>()
            .FirstOrDefaultAsync(m => m.TmdbId == tmdbId, cancellationToken);

        if (movie is null)
        {
            logger.LogDebug("Radarr webhook {EventType} for TMDB movie {TmdbId} matches no movie", request.EventType, tmdbId);
            return RuvarrResult.Success;
        }

        // Cleared before reading so the refresh cannot see a missing list from before the event.
        missingMoviesCache.InvalidateMissingMovies();

        Result<RadarrMovieStatus> status = await radarr.GetMovieStatusAsync(tmdbId, cancellationToken);

        if (status.IsFailure)
        {
            logger.LogWarning(
                "Radarr movie status lookup failed for '{Movie}' after webhook {EventType} ({ErrorCode}); keeping the stored Radarr status",
                movie.Name,
                request.EventType,
                status.Error.Code);
            return RuvarrResult.Success;
        }

        movie.UpdateRadarrStatus(status.FromResult());
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Radarr webhook {EventType} refreshed '{Movie}' to Radarr status {Status}",
            request.EventType,
            movie.Name,
            movie.RadarrStatus);

        return RuvarrResult.Success;
    }
}