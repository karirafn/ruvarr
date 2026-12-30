using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Events;

namespace Ruvarr.Downloads;

/// <summary>
/// Queues one download per movie, across every RÚV program matched to it (ADR 0019): the newest broadcast,
/// plain while a plain version is available, unless any of the movie's episodes already has an unfinished download.
/// </summary>
internal sealed class MovieMissingEventHandler(RuvarrDbContext dbContext) : IDomainEventHandler<MovieMissingEvent>
{
    public async Task Handle(MovieMissingEvent @event, CancellationToken cancellationToken)
    {
        List<RuvEpisode> episodes = await dbContext.LoadMovieEpisodesAsync(@event.Movie.TmdbId, cancellationToken);

        bool hasUnfinishedItem = episodes
            .SelectMany(x => x.DownloadQueueItems)
            .Any(x => x.Status != DownloadQueueStatus.Complete);

        if (hasUnfinishedItem || VersionPreference.ForMovie(episodes) is not RuvEpisode preferred)
        {
            return;
        }

        dbContext.Set<DownloadQueueItem>().Add(DownloadQueueItem.Create(preferred));
    }
}