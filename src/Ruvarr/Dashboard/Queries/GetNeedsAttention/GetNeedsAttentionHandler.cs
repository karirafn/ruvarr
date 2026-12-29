using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Dashboard.Queries.GetPipelineHealth;
using Ruvarr.Downloads.Domain;
using Ruvarr.Jobs.Monitoring;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Domain;
using Ruvarr.RadarrFolderCheck;
using Ruvarr.RadarrWebhook;
using Ruvarr.Settings;
using Ruvarr.SonarrFolderCheck;
using Ruvarr.SonarrWebhook;

namespace Ruvarr.Dashboard.Queries.GetNeedsAttention;

internal sealed class GetNeedsAttentionHandler(
    RuvarrDbContext dbContext,
    ProgramRefreshNotifier programRefreshNotifier,
    JobOutcomeNotifier jobOutcomeNotifier,
    SonarrWebhookHealth sonarrWebhookHealth,
    SonarrFolderCheckHealth sonarrFolderCheckHealth,
    RadarrWebhookHealth radarrWebhookHealth,
    RadarrFolderCheckHealth radarrFolderCheckHealth,
    ISettingsStore settingsStore,
    TimeProvider timeProvider)
    : IRequestHandler<GetNeedsAttentionQuery, NeedsAttentionList>
{
    public async Task<NeedsAttentionList> Handle(GetNeedsAttentionQuery request, CancellationToken cancellationToken)
    {
        List<NeedsAttentionItem> items = [];

        foreach (PipelineJob job in PipelineJobExtensions.All)
        {
            if (JobFailureInfo.From(jobOutcomeNotifier.GetOutcome(job.JobKey().Name)) is { } failure)
            {
                items.Add(new JobFailingItem(job, failure));
            }
        }

        EpisodeSyncStall? stall = EpisodeSyncStall.Compute(
            timeProvider.GetUtcNow(),
            programRefreshNotifier.LastCompletedAt,
            programRefreshNotifier.StartedAt,
            jobOutcomeNotifier.GetOutcome(PipelineJob.ProgramRefresh.JobKey().Name));
        if (stall is not null)
        {
            items.Add(new EpisodeSyncStalledItem(stall.StalledFor, stall.Reason, stall.UpstreamRefreshFailureCount));
        }

        SonarrWebhookCardInfo webhook = GetPipelineHealthHandler.ToSonarrWebhookCard(
            settingsStore.Current.IsSonarrConfigured,
            sonarrWebhookHealth.LastOutcome,
            nextAttemptUtc: null);
        if (webhook.Status is SonarrWebhookStatus.SonarrUnreachable or SonarrWebhookStatus.CallbackUnreachable)
        {
            items.Add(new SonarrWebhookFailingItem(webhook.Status, webhook.TriedUrls));
        }

        if (sonarrFolderCheckHealth.LastResult is { Status: SonarrFolderCheckStatus.Failing } failingCheck)
        {
            items.Add(new SonarrFolderCheckFailingItem(failingCheck));
        }

        if (settingsStore.Current.IsRadarrConfigured)
        {
            RadarrWebhookCardInfo radarrWebhook = GetPipelineHealthHandler.ToRadarrWebhookCard(
                true,
                radarrWebhookHealth.LastOutcome,
                nextAttemptUtc: null);
            if (radarrWebhook.Status is RadarrWebhookStatus.RadarrUnreachable or RadarrWebhookStatus.CallbackUnreachable)
            {
                items.Add(new RadarrWebhookFailingItem(radarrWebhook.Status, radarrWebhook.TriedUrls));
            }

            if (radarrFolderCheckHealth.LastResult is { Status: RadarrFolderCheckStatus.Failing } failingRadarrCheck)
            {
                items.Add(new RadarrFolderCheckFailingItem(failingRadarrCheck));
            }
        }

        items.AddRange(await GetFailedDownloadsAsync(cancellationToken));
        items.AddRange(await GetUnmatchedEpisodesAsync(cancellationToken));

        return new NeedsAttentionList(items);
    }

    private async Task<IEnumerable<NeedsAttentionItem>> GetFailedDownloadsAsync(CancellationToken cancellationToken)
    {
        List<DownloadQueueItem> failed = await dbContext.Set<DownloadQueueItem>()
            .Include(x => x.Episode).ThenInclude(e => e.Program).ThenInclude(p => p.Movie)
            .Include(x => x.Episode).ThenInclude(e => e.TvdbEpisodes)
            .Where(x => x.Status == DownloadQueueStatus.Exhausted || x.Status == DownloadQueueStatus.Failed)
            .ToListAsync(cancellationToken);

        return failed
            .OrderBy(x => x.Status == DownloadQueueStatus.Exhausted ? 0 : 1)
            .ThenByDescending(x => x.Created)
            .Select(x =>
            {
                string name = x.Kind == DownloadKind.Movie
                    ? $"{x.Episode.Program.Movie!.Name} ({x.Episode.Program.Movie.Year})"
                    : x.Episode.DownloadName;
                return x.Status == DownloadQueueStatus.Exhausted
                    ? (NeedsAttentionItem)new DownloadExhaustedItem(x.Episode.RuvId, name, x.RetryCount, x.Episode.ExpiryDate)
                    : new DownloadRetryingItem(x.Episode.RuvId, name, x.NextRetryAt, x.Episode.ExpiryDate);
            });
    }

    private async Task<IEnumerable<NeedsAttentionItem>> GetUnmatchedEpisodesAsync(CancellationToken cancellationToken)
    {
        var candidates = await dbContext.Set<RuvEpisode>()
            .Where(e => e.Program.IsMonitored)
            .Where(e => e.Program.HasMissingEpisodes)
            .Where(e => e.Program.Series != null)
            .Where(e => e.TvdbEpisodes.Count == 0)
            .Where(e => !e.IsLeftUnmatched)
            .Select(e => new { e.Program.RuvId, e.Program.Name, e.ExpiryDate })
            .ToListAsync(cancellationToken);

        return candidates
            .GroupBy(e => new { e.RuvId, e.Name })
            .Select(g => new UnmatchedEpisodesItem(
                g.Key.RuvId,
                g.Key.Name,
                g.Count(),
                g.Min(e => e.ExpiryDate)))
            .OrderBy(i => i.NearestExpiryDate is null)
            .ThenBy(i => i.NearestExpiryDate)
            .ThenByDescending(i => i.EpisodeCount)
            .ThenBy(i => i.ProgramName, StringComparer.CurrentCulture);
    }
}
