namespace Ruvarr.Contracts;

internal static class LibraryStatusRule
{
    public static LibraryStatusView? From(IReadOnlyCollection<LibraryStatusItem> items, SonarrEpisodeStatus? status) =>
        From(items, status switch
        {
            SonarrEpisodeStatus.Downloaded => ArrStatus.Downloaded,
            SonarrEpisodeStatus.Missing => ArrStatus.Missing,
            SonarrEpisodeStatus.NotTracked => ArrStatus.NotTracked,
            null => null,
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
        });

    public static LibraryStatusView? From(IReadOnlyCollection<LibraryStatusItem> items, RadarrMovieStatus? status) =>
        From(items, status switch
        {
            RadarrMovieStatus.Downloaded => ArrStatus.Downloaded,
            RadarrMovieStatus.Missing => ArrStatus.Missing,
            RadarrMovieStatus.NotTracked => ArrStatus.NotTracked,
            null => null,
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
        });

    // First match wins: an unfinished download says more than the Sonarr or Radarr status it will change.
    public static LibraryStatusView? From(IReadOnlyCollection<LibraryStatusItem> items, ArrStatus? status)
    {
        if (items.Any(x => x.Status == DownloadQueueStatus.Downloading))
        {
            return new LibraryStatusView(LibraryStatus.Downloading);
        }

        if (items.Any(x => x.Status == DownloadQueueStatus.Pending))
        {
            return new LibraryStatusView(LibraryStatus.Pending);
        }

        if (Newest(items, DownloadQueueStatus.Failed) is { } failed)
        {
            return new LibraryStatusView(LibraryStatus.Failed, NextRetryAt: failed.NextRetryAt, RetryEpisodeRuvId: failed.EpisodeRuvId);
        }

        if (Newest(items, DownloadQueueStatus.Exhausted) is { } exhausted)
        {
            return new LibraryStatusView(LibraryStatus.Exhausted, RetryEpisodeRuvId: exhausted.EpisodeRuvId);
        }

        if (status == ArrStatus.Downloaded)
        {
            return new LibraryStatusView(items.Any(x => x.Status == DownloadQueueStatus.Complete)
                ? LibraryStatus.InLibraryViaRuvarr
                : LibraryStatus.InLibrary);
        }

        if (items.Any(x => x is { Status: DownloadQueueStatus.Complete, AwaitingImportSince: not null }))
        {
            return new LibraryStatusView(LibraryStatus.Importing);
        }

        return status switch
        {
            ArrStatus.Missing => new LibraryStatusView(LibraryStatus.Missing),
            ArrStatus.NotTracked => new LibraryStatusView(LibraryStatus.NotTracked),
            _ => null,
        };
    }

    private static LibraryStatusItem? Newest(IEnumerable<LibraryStatusItem> items, DownloadQueueStatus status) =>
        items.Where(x => x.Status == status).MaxBy(x => x.Created);
}
