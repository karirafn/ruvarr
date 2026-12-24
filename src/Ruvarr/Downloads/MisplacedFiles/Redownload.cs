using Ruvarr.Downloads.Domain;
using Ruvarr.Programs.Domain;

namespace Ruvarr.Downloads.MisplacedFiles;

// One RÚV episode to download again, with the misplaced files' items it is queued for as mover or taker.
internal sealed record Redownload(
    RuvEpisode Episode,
    IReadOnlyList<DownloadQueueItem> MoverOf,
    IReadOnlyList<DownloadQueueItem> TakerOf);
