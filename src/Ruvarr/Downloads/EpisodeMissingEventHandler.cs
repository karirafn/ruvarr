using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Events;

namespace Ruvarr.Downloads;

/// <summary>
/// Queues a download of the missing episode, or of its plain version when the episode has burned-in English subtitles
/// and a plain version is available. A waiting download of the English-subtitled version gives way to the plain one.
/// </summary>
internal sealed class EpisodeMissingEventHandler(RuvarrDbContext dbContext) : IDomainEventHandler<EpisodeMissingEvent>
{
    public async Task Handle(EpisodeMissingEvent @event, CancellationToken cancellationToken)
    {
        List<RuvEpisode> versions = await dbContext.LoadVersionsAsync(@event.Episode, cancellationToken);
        await RefreshItemsAsync(versions, cancellationToken);

        RuvEpisode? plainVersion = VersionPreference.PlainVersionFor(@event.Episode, versions);
        RuvEpisode target = plainVersion ?? @event.Episode;

        if (target.DownloadQueueItems.Any(x => x.Status == DownloadQueueStatus.Exhausted))
        {
            return;
        }

        List<DownloadQueueItem> englishItems = [.. versions
            .Where(target.IsPlainVersionOf)
            .SelectMany(x => x.DownloadQueueItems)];

        if (englishItems.Any(x => x.Status == DownloadQueueStatus.Downloading || x.AwaitingImportSince is not null))
        {
            return;
        }

        foreach (DownloadQueueItem item in englishItems.Where(x => x.Status != DownloadQueueStatus.Complete))
        {
            item.DismissForPlainVersion();
            dbContext.Set<DownloadQueueItem>().Remove(item);
        }

        bool plainVersionUnderway = plainVersion is not null
            && VersionPreference.IsPlainVersionUnderway(@event.Episode, versions);

        if (plainVersionUnderway || target.DownloadQueueItems.Any(x => x.Status != DownloadQueueStatus.Complete))
        {
            return;
        }

        dbContext.Set<DownloadQueueItem>().Add(DownloadQueueItem.Create(target));
    }

    // The episode sync keeps one context for its whole run, so an item it tracks as Pending may be downloading by now.
    private async Task RefreshItemsAsync(IEnumerable<RuvEpisode> episodes, CancellationToken cancellationToken)
    {
        List<DownloadQueueItem> stored = [.. episodes
            .SelectMany(x => x.DownloadQueueItems)
            .Where(x => dbContext.Entry(x).State == EntityState.Unchanged)];

        foreach (DownloadQueueItem item in stored)
        {
            await dbContext.Entry(item).ReloadAsync(cancellationToken);
        }
    }
}
