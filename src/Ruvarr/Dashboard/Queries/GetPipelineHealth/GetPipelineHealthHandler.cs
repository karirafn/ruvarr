using Microsoft.EntityFrameworkCore;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Notifiers;
using Ruvarr.Jobs.Monitoring;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Settings;
using Ruvarr.SonarrFolderCheck;
using Ruvarr.SonarrFolderCheck.Jobs;
using Ruvarr.SonarrWebhook;
using Ruvarr.SonarrWebhook.Jobs;
using Ruvarr.TvdbEpisodeLookup.Notifiers;
using Ruvarr.TvdbSeriesLookup.Notifiers;

namespace Ruvarr.Dashboard.Queries.GetPipelineHealth;

internal sealed class GetPipelineHealthHandler(
    RuvarrDbContext dbContext,
    TvdbSeriesLookupNotifier tvdbSeriesLookupNotifier,
    TvdbEpisodeLookupNotifier tvdbEpisodeLookupNotifier,
    ProgramRefreshNotifier programRefreshNotifier,
    DownloadProgressNotifier downloadProgressNotifier,
    ISchedulerFactory schedulerFactory,
    TimeProvider timeProvider,
    JobOutcomeNotifier jobOutcomeNotifier,
    SonarrWebhookHealth sonarrWebhookHealth,
    SonarrFolderCheckHealth sonarrFolderCheckHealth,
    ISettingsStore settingsStore)
    : IRequestHandler<GetPipelineHealthQuery, PipelineHealth>
{
    public async Task<PipelineHealth> Handle(GetPipelineHealthQuery request, CancellationToken cancellationToken)
    {
        RuvarrSettings settings = settingsStore.Current;

        ProgramRefreshHealth programRefresh = new(
            programRefreshNotifier.LastEnqueuedAt,
            programRefreshNotifier.LastEnqueuedCount,
            await NextRunAsync(PipelineJob.ProgramRefresh.JobKey(), cancellationToken),
            FailureOf(PipelineJob.ProgramRefresh));

        EpisodeSyncStall? stall = EpisodeSyncStall.Compute(
            timeProvider.GetUtcNow(),
            programRefreshNotifier.LastCompletedAt,
            programRefreshNotifier.StartedAt,
            jobOutcomeNotifier.GetOutcome(PipelineJob.ProgramRefresh.JobKey().Name));
        IReadOnlyList<ProgramRefreshQueueItemSummary> syncItems = programRefreshNotifier.Items;
        EpisodeSyncHealth episodeSync = new(
            syncItems.Count > 0,
            syncItems.Count,
            programRefreshNotifier.LastCompletedAt,
            programRefreshNotifier.LastRunDuration,
            await NextRunAsync(PipelineJob.EpisodeSync.JobKey(), cancellationToken),
            stall is null ? null : new EpisodeSyncStallInfo(stall.StalledFor, stall.Reason, stall.UpstreamRefreshFailureCount),
            FailureOf(PipelineJob.EpisodeSync));

        LookupHealth tvdbSeriesLookup = new(
            tvdbSeriesLookupNotifier.Items.Any(x => x.IsProcessing),
            tvdbSeriesLookupNotifier.Items.Count(x => !x.IsProcessing),
            tvdbSeriesLookupNotifier.LastLookedUpAt,
            await NextRunAsync(PipelineJob.TvdbSeriesLookup.JobKey(), cancellationToken),
            FailureOf(PipelineJob.TvdbSeriesLookup));

        LookupHealth tvdbEpisodeLookup = new(
            tvdbEpisodeLookupNotifier.Items.Any(x => x.IsProcessing),
            tvdbEpisodeLookupNotifier.Items.Count(x => !x.IsProcessing),
            tvdbEpisodeLookupNotifier.LastLookedUpAt,
            await NextRunAsync(PipelineJob.TvdbEpisodeLookup.JobKey(), cancellationToken),
            FailureOf(PipelineJob.TvdbEpisodeLookup));

        Dictionary<DownloadQueueStatus, int> downloadCounts = await dbContext.Set<DownloadQueueItem>()
            .Where(x => x.Status == DownloadQueueStatus.Pending
                || x.Status == DownloadQueueStatus.Failed
                || x.Status == DownloadQueueStatus.Exhausted)
            .GroupBy(x => x.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, cancellationToken);
        DownloadHealth download = new(
            downloadProgressNotifier.IsDownloading,
            downloadCounts.GetValueOrDefault(DownloadQueueStatus.Pending),
            downloadCounts.GetValueOrDefault(DownloadQueueStatus.Failed),
            downloadCounts.GetValueOrDefault(DownloadQueueStatus.Exhausted),
            downloadProgressNotifier.LastDownloadedAt,
            await NextRunAsync(PipelineJob.Download.JobKey(), cancellationToken),
            FailureOf(PipelineJob.Download));

        SonarrWebhookCardInfo webhook = ToSonarrWebhookCard(
            settings.IsSonarrConfigured,
            sonarrWebhookHealth.LastOutcome,
            await NextRunAsync(SonarrWebhookReconcileJob.Key, cancellationToken));

        SonarrFolderCheckCardInfo folderCheck = new(
            sonarrFolderCheckHealth.LastResult,
            await NextRunAsync(SonarrFolderCheckJob.Key, cancellationToken));

        return new PipelineHealth(
            settings.IsReady,
            programRefresh,
            episodeSync,
            tvdbSeriesLookup,
            tvdbEpisodeLookup,
            download,
            webhook,
            folderCheck);
    }

    internal static SonarrWebhookCardInfo ToSonarrWebhookCard(
        bool isSonarrConfigured,
        SonarrWebhookReconcileOutcome? lastOutcome,
        DateTimeOffset? nextAttemptUtc)
    {
        if (!isSonarrConfigured)
        {
            return new SonarrWebhookCardInfo(SonarrWebhookStatus.NotConfigured, null, [], null, nextAttemptUtc);
        }

        // A reconcile that found Sonarr unconfigured attempted nothing; Sonarr has been configured since.
        if (lastOutcome is null or { Status: SonarrWebhookStatus.NotConfigured })
        {
            return new SonarrWebhookCardInfo(SonarrWebhookStatus.Pending, null, [], null, nextAttemptUtc);
        }

        return new SonarrWebhookCardInfo(
            lastOutcome.Status,
            lastOutcome.CallbackUrl,
            lastOutcome.TriedUrls,
            lastOutcome.AttemptedAt,
            nextAttemptUtc);
    }

    private JobFailureInfo? FailureOf(PipelineJob job) =>
        JobFailureInfo.From(jobOutcomeNotifier.GetOutcome(job.JobKey().Name));

    private Task<DateTimeOffset?> NextRunAsync(JobKey jobKey, CancellationToken cancellationToken) =>
        JobSchedule.GetNextFireTimeAsync(schedulerFactory, jobKey, cancellationToken);
}
