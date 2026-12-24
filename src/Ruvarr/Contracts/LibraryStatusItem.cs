namespace Ruvarr.Contracts;

public sealed record LibraryStatusItem(
    string EpisodeRuvId,
    DownloadQueueStatus Status,
    DateTime? NextRetryAt,
    DateTime? AwaitingImportSince,
    DateTime Created);
