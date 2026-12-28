namespace Ruvarr.Downloads.Domain;

/// <summary>The order the download processor picks Pending items in, and the rule for which items it may pick.</summary>
internal static class DownloadQueuePickOrder
{
    // RÚV removes an episode on its expiry date, so the soonest to go is downloaded first.
    public static IOrderedQueryable<DownloadQueueItem> InPickOrder(this IQueryable<DownloadQueueItem> items) => items
        .OrderBy(x => x.Episode.ExpiryDate == null)
        .ThenBy(x => x.Episode.ExpiryDate)
        .ThenBy(x => x.Created);

    // Each item needs the service that imports it: an item of an unconfigured kind stays Pending,
    // and is never picked, so it cannot block the queue for the other kind.
    public static IQueryable<DownloadQueueItem> ThatCanRun(
        this IQueryable<DownloadQueueItem> items,
        bool sonarrConfigured,
        bool radarrConfigured) => items
        .Where(x => (sonarrConfigured && x.Episode.Program.Movie == null)
            || (radarrConfigured && x.Episode.Program.Movie != null));

    public static bool CanRun(DownloadKind kind, bool sonarrConfigured, bool radarrConfigured) => kind switch
    {
        DownloadKind.Episode => sonarrConfigured,
        DownloadKind.Movie => radarrConfigured,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}
