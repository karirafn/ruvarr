using Microsoft.EntityFrameworkCore;

using Quartz;

using Ruvarr.Contracts;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;

namespace Ruvarr.Jobs;

[DisallowConcurrentExecution]
internal sealed class DownloadRetryJob(
    ILogger<DownloadRetryJob> logger,
    RuvarrDbContext dbContext,
    ISettingsStore settingsStore) : IJob
{
    // How long Sonarr or Radarr gets to carry out an accepted ManualImport command (ADR 0018).
    private static readonly TimeSpan ImportWait = TimeSpan.FromMinutes(30);

    private enum ImportCheck
    {
        Pending,
        Confirmed,
        NotImported,
    }

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        logger.LogDebug("Starting download retry job");

        DateTime utcNow = DateTime.UtcNow;

        List<DownloadQueueItem> candidates = await dbContext.Set<DownloadQueueItem>()
            .Include(x => x.Episode)
                .ThenInclude(x => x.TvdbEpisodes)
            .Include(x => x.Episode)
                .ThenInclude(x => x.Program)
            .Where(x => x.Status == DownloadQueueStatus.Failed || x.Status == DownloadQueueStatus.Exhausted)
            .ToListAsync(cancellationToken);

        int dismissed = 0;
        int requeued = 0;

        foreach (DownloadQueueItem item in candidates)
        {
            // Superseded wins over a due retry: re-queueing would import a duplicate of what Sonarr already has.
            if (item.IsSuperseded)
            {
                item.Dismiss();
                dbContext.Set<DownloadQueueItem>().Remove(item);
                dismissed++;
            }
            else if (item.Status == DownloadQueueStatus.Failed && item.NextRetryAt <= utcNow)
            {
                item.RequeueForRetry();
                requeued++;
            }
        }

        DateTime acceptedBefore = utcNow - ImportWait;
        List<DownloadQueueItem> awaitingImport = await dbContext.Set<DownloadQueueItem>()
            .Include(x => x.Episode)
                .ThenInclude(x => x.TvdbEpisodes)
            .Include(x => x.Episode)
                .ThenInclude(x => x.Program)
            .Include(x => x.Episode)
                .ThenInclude(x => x.DownloadQueueItems)
            .Where(x => x.Status == DownloadQueueStatus.Complete
                && x.AwaitingImportSince != null
                && x.AwaitingImportSince <= acceptedBefore)
            .ToListAsync(cancellationToken);

        int confirmed = 0;
        int notImported = 0;
        RuvarrSettings settings = settingsStore.Current;

        foreach (DownloadQueueItem item in awaitingImport)
        {
            switch (await CheckImportAsync(item, settings, cancellationToken))
            {
                case ImportCheck.Confirmed:
                    item.ClearAwaitingImport();
                    confirmed++;
                    break;

                case ImportCheck.NotImported:
                    item.MarkFailed(item.Kind == DownloadKind.Movie
                        ? "Radarr did not import the file"
                        : "Sonarr did not import the file");
                    notImported++;
                    break;
            }
        }

        if (dismissed + requeued + confirmed + notImported == 0)
        {
            return;
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        if (dismissed > 0)
        {
            logger.LogInformation("Dismissed {Count} superseded download queue items", dismissed);
        }

        if (requeued > 0)
        {
            logger.LogInformation("Requeued {Count} download queue items for retry", requeued);
        }

        if (notImported > 0)
        {
            logger.LogInformation("Marked {Count} download queue items failed as unconfirmed imports", notImported);
        }
    }

    // The import mode is Move, so the file leaving the completed directory confirms the import (ADR 0018).
    private async Task<ImportCheck> CheckImportAsync(
        DownloadQueueItem item,
        RuvarrSettings settings,
        CancellationToken cancellationToken)
    {
        // A missing directory says nothing about the file, e.g. an unmounted share; check again on the next run.
        if (!Directory.Exists(DownloadFileStore.CompletedDirectory(settings, item.Kind)))
        {
            return ImportCheck.Pending;
        }

        if (item.FileName is null || !DownloadFileStore.CompletedFileExists(settings, item.Kind, item.FileName))
        {
            return ImportCheck.Confirmed;
        }

        // Failing the item would break the one-unfinished-item-per-episode index, and the newer item replaces it.
        if (await HasUnfinishedReplacementAsync(item, cancellationToken))
        {
            return ImportCheck.Confirmed;
        }

        // A repair's episode can be reported downloaded because of the misplaced file it is meant to replace.
        if (!item.IsRepair && item.IsDownloadedInSonarrOrRadarr)
        {
            logger.LogWarning(
                "{Episode} is downloaded in {Service} but its file {Path} is still in the completed directory",
                item.Episode.ToString(),
                item.Kind == DownloadKind.Movie ? "Radarr" : "Sonarr",
                DownloadFileStore.CompletedPath(settings, item.Kind, item.FileName));
            return ImportCheck.Confirmed;
        }

        return ImportCheck.NotImported;
    }

    private async Task<bool> HasUnfinishedReplacementAsync(DownloadQueueItem item, CancellationToken cancellationToken)
    {
        IEnumerable<RuvEpisode> episodes = item.Episode.Program.Movie is { } movie
            ? await dbContext.LoadMovieEpisodesAsync(movie.TmdbId, cancellationToken)
            : [item.Episode];

        return episodes
            .SelectMany(x => x.DownloadQueueItems)
            .Any(x => x != item && x.Status != DownloadQueueStatus.Complete);
    }
}
