using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Programs.Domain;

namespace Ruvarr.Programs.Commands.RemoveEpisodeMatch;

internal sealed class RemoveEpisodeMatchHandler(
    ILogger<RemoveEpisodeMatchHandler> logger,
    RuvarrDbContext dbContext) : IRequestHandler<RemoveEpisodeMatchCommand>
{
    public async Task<RuvarrResult> Handle(RemoveEpisodeMatchCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // The program decides each item's kind, so the dismissed-file cleanup deletes from the right directory.
        RuvEpisode? episode = await dbContext.Set<RuvEpisode>()
            .Include(x => x.Program)
            .Include(x => x.TvdbEpisodes)
            .Include(x => x.DownloadQueueItems)
            .Where(x => x.RuvId == command.RuvId)
            .FirstOrDefaultAsync(cancellationToken);

        if (episode is null)
        {
            logger.LogWarning("RÚV episode with Ruv ID {RuvId} not found", command.RuvId);
            return ProgramErrors.EpisodeNotFound;
        }

        List<DownloadQueueItem> waiting = [.. episode.DownloadQueueItems
            .Where(x => x.Status is DownloadQueueStatus.Pending or DownloadQueueStatus.Failed or DownloadQueueStatus.Exhausted)];
        foreach (DownloadQueueItem item in waiting)
        {
            item.DismissForRemovedMatch();
            dbContext.Set<DownloadQueueItem>().Remove(item);
        }

        episode.LeaveUnmatched();
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Removed the match of RÚV episode {Episode} and deleted {Count} waiting or failed download(s)",
            episode.ToString(),
            waiting.Count);

        return RuvarrResult.Success;
    }
}
