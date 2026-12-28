using Ruvarr.Contracts;

namespace Ruvarr.Downloads.Queries.GetDownloadQueue;

internal sealed record DownloadQueueItemSummary(
    string EpisodeRuvId,
    int ProgramRuvId,
    string ProgramName,
    string EpisodeTitle,
    DownloadQueueStatus Status,
    string? FailureReason,
    int RetryCount,
    DateTime? NextRetryAt,
    DateTime Created,
    string? MovieName = null,
    int? MovieYear = null,
    string? SeasonEpisodeLabel = null,
    Uri? ImageUrl = null,
    TimeSpan Duration = default,
    DateOnly? ExpiryDate = null,
    // Whether the service that imports the item is set up, so the processor may pick it.
    bool CanRun = true)
{
    public bool IsMovie => MovieName is not null;

    /// <summary>The movie as "Title (Year)" for a movie item, otherwise the episode title.</summary>
    public string Title => MovieName is null ? EpisodeTitle : $"{MovieName} ({MovieYear})";

    /// <summary>Failed and Exhausted items offer Retry now and Dismiss.</summary>
    public bool HasRowActions => Status is DownloadQueueStatus.Failed or DownloadQueueStatus.Exhausted;
}
