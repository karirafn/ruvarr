namespace Ruvarr.Downloads.Domain;

/// <summary>Finds the items that recorded a file, which a name and the kind's completed directory identify.</summary>
internal static class RecordedFileNames
{
    public static IQueryable<DownloadQueueItem> ThatRecorded(
        this IQueryable<DownloadQueueItem> items,
        DownloadKind kind,
        string fileName) => items
        .Where(x => x.FileName == fileName)
        .Where(x => (x.Episode.Program.Movie != null) == (kind == DownloadKind.Movie));
}
