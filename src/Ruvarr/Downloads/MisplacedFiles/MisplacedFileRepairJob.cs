using Microsoft.EntityFrameworkCore;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;

namespace Ruvarr.Downloads.MisplacedFiles;

// Sonarr keeps a file at its old number when TVDB renumbers an episode; this downloads the misplaced
// episodes again in the order MisplacedFileOrder allows (ADR 0018).
[DisallowConcurrentExecution]
internal sealed class MisplacedFileRepairJob(
    ILogger<MisplacedFileRepairJob> logger,
    RuvarrDbContext dbContext,
    ISonarrClient sonarr,
    ISettingsStore settingsStore) : IJob
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        if (!settingsStore.Current.IsSonarrConfigured)
        {
            logger.LogDebug("Skipping {JobName}: Sonarr is not configured", nameof(MisplacedFileRepairJob));
            return;
        }

        List<RuvProgram> programs = await dbContext.Set<RuvProgram>()
            .Where(p => p.Series != null)
            // Every program of the series, because a plain version may not have been downloaded yet.
            .Where(p => p.Series!.Programs.Any(s => s.Episodes.Any(e => e.DownloadQueueItems.Any(i =>
                i.Status == DownloadQueueStatus.Complete && i.ImportedEpisodes.Count > 0))))
            .Include(p => p.Episodes)
                .ThenInclude(e => e.TvdbEpisodes)
            .Include(p => p.Episodes)
                .ThenInclude(e => e.DownloadQueueItems)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        if (programs.Count == 0)
        {
            return;
        }

        Result<IReadOnlyList<Series>> seriesResult = await sonarr.GetSeriesAsync(cancellationToken);
        if (seriesResult.IsFailure)
        {
            logger.LogWarning("Sonarr series read failed ({ErrorCode}); checking misplaced files on the next run", seriesResult.Error.Code);
            return;
        }

        IReadOnlyList<Series> sonarrSeries = seriesResult.FromResult();
        int queued = 0;

        foreach (IGrouping<int, RuvProgram> series in programs.GroupBy(p => p.Series!.TvdbId))
        {
            if (sonarrSeries.FirstOrDefault(s => s.TvdbId == series.Key) is not { } match)
            {
                continue;
            }

            Result<IReadOnlyList<SonarrEpisode>> episodesResult = await sonarr.GetEpisodesAsync(match.Id, cancellationToken);
            if (episodesResult.IsFailure)
            {
                logger.LogWarning(
                    "Sonarr episode read for series {SeriesId} failed ({ErrorCode}); checking its misplaced files on the next run",
                    match.Id,
                    episodesResult.Error.Code);
                continue;
            }

            queued += Queue(series, episodesResult.FromResult());
        }

        if (queued == 0)
        {
            return;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Queued {Count} downloads to replace files misplaced by a TVDB renumbering", queued);
    }

    private int Queue(IEnumerable<RuvProgram> programs, IReadOnlyList<SonarrEpisode> sonarrEpisodes)
    {
        List<RuvEpisode> episodes = [.. programs.SelectMany(p => p.Episodes)];
        List<DownloadQueueItem> items = [.. episodes.SelectMany(e => e.DownloadQueueItems)];

        int queued = 0;
        foreach (Redownload redownload in MisplacedFileOrder.Next(episodes, items, sonarrEpisodes))
        {
            // An unfinished item downloads the episode anyway; its import is judged like any other.
            if (redownload.Episode.DownloadQueueItems.Any(x => x.Status != DownloadQueueStatus.Complete))
            {
                continue;
            }

            // The English-subtitled version's import could land after the plain one's and replace it.
            if (episodes.Where(redownload.Episode.IsPlainVersionOf).Any(x => x.DownloadQueueItems.Any(i => i.IsUnderway)))
            {
                continue;
            }

            dbContext.Set<DownloadQueueItem>().Add(DownloadQueueItem.CreateRepair(redownload.Episode));

            foreach (DownloadQueueItem item in redownload.MoverOf)
            {
                item.MarkMoverRedownloadQueued();
            }

            foreach (DownloadQueueItem item in redownload.TakerOf)
            {
                item.MarkTakerRedownloadQueued();
            }

            logger.LogInformation("Downloading {Episode} again: its file is misplaced in Sonarr", redownload.Episode.ToString());
            queued++;
        }

        return queued;
    }
}
