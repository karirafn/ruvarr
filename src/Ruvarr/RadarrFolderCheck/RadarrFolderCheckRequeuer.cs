using Microsoft.EntityFrameworkCore;

using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;

namespace Ruvarr.RadarrFolderCheck;

// Level-triggered: every Passing result re-queues whatever still carries the kind, so a restart that
// fixes the mount needs no memory of the earlier Failing result.
internal sealed class RadarrFolderCheckRequeuer(RuvarrDbContext dbContext, ILogger<RadarrFolderCheckRequeuer> logger)
{
    public async Task RequeueAsync(RadarrFolderCheckResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.Status != RadarrFolderCheckStatus.Passing)
        {
            return;
        }

        List<DownloadQueueItem> candidates = await dbContext.Set<DownloadQueueItem>()
            .Include(x => x.Episode)
                .ThenInclude(x => x.TvdbEpisodes)
            .Include(x => x.Episode)
                .ThenInclude(x => x.Program)
            .Where(x => x.Status == DownloadQueueStatus.Failed || x.Status == DownloadQueueStatus.Exhausted)
            .Where(x => x.FailureKind == DownloadFailureKind.RadarrCannotSeeDownloadFolder)
            .ToListAsync(cancellationToken);

        // Superseded items are left for DownloadRetryJob to dismiss; re-queueing them would import a duplicate.
        List<DownloadQueueItem> stranded = [.. candidates.Where(x => !x.IsSuperseded)];
        if (stranded.Count == 0)
        {
            return;
        }

        foreach (DownloadQueueItem item in stranded)
        {
            item.RetryNow();
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Radarr can see the movie folder {Folder} again; re-queued {Count} downloads that failed because it could not",
            result.Folder, stranded.Count);
    }
}
