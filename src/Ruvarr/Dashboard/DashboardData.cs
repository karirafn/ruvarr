using Ruvarr.SonarrFolderCheck;
using Ruvarr.SonarrWebhook;

namespace Ruvarr.Dashboard;

internal sealed record DashboardData(
    IReadOnlyList<DashboardRecentlyAddedItem> RecentlyAddedEpisodes,
    IReadOnlyList<DashboardEpisodeItem> RequiresTranslationEpisodes,
    IReadOnlyList<DashboardEpisodeItem> LikelyDownloadedOnceMatchedEpisodes,
    DashboardStatistics Statistics,
    DashboardQueueStatus QueueStatus,
    ProgramRefreshCardInfo ProgramRefresh,
    EpisodeSyncCardInfo EpisodeSync,
    TvdbSeriesLookupCardInfo TvdbSeriesLookup,
    TvdbEpisodeLookupCardInfo TvdbEpisodeLookup,
    DownloadCardInfo Download,
    SonarrWebhookCardInfo SonarrWebhook,
    SonarrFolderCheckCardInfo SonarrFolderCheck);

public sealed record JobFailureInfo(
    int ConsecutiveFailures,
    string? LastError,
    DateTimeOffset? LastFailureAt);

public enum StallReason
{
    Unknown,
    UpstreamRefreshFailing,
}

public sealed record DashboardRecentlyAddedItem(
    string ProgramName,
    int ProgramRuvId,
    string? EpisodeTitle,
    int EpisodeCount,
    DateTime Added,
    bool IsMatched);

public sealed record DashboardEpisodeItem(
    string ProgramName,
    int ProgramRuvId,
    string EpisodeTitle,
    DateTime FirstRun);

internal sealed record DashboardStatistics(
    ProgramStatistics Programs,
    EpisodeStatistics Episodes);

public sealed record ProgramStatistics(
    int Total,
    int Monitored,
    int Matched,
    int WithMissingEpisodes);

public sealed record EpisodeStatistics(
    int Total,
    int Matched,
    int Unmatched,
    int WithoutTranslation);

internal sealed record DashboardQueueStatus(
    DashboardQueueInfo TvdbSeriesLookup,
    DashboardQueueInfo TvdbEpisodeLookup,
    DashboardQueueInfo Download);

internal sealed record DashboardQueueInfo(
    int Depth,
    string? ActiveItem);

public sealed record ProgramRefreshCardInfo(
    DateTimeOffset? LastEnqueuedAt,
    int? LastEnqueuedCount,
    DateTimeOffset? NextFireTimeUtc,
    JobFailureInfo? Failure);

public sealed record EpisodeSyncCardInfo(
    bool IsRunning,
    int Depth,
    int CompletedCount,
    string? CurrentProgram,
    DateTimeOffset? LastCompletedAt,
    TimeSpan? LastRunDuration,
    int? LastRunTotal,
    DateTimeOffset? NextFireTimeUtc,
    TimeSpan? StalledFor,
    StallReason Reason,
    JobFailureInfo? Failure,
    int UpstreamRefreshFailureCount = 0);

public sealed record DownloadCardInfo(
    bool IsDownloading,
    string? ProgramName,
    string? EpisodeTitle,
    string? SeasonEpisodeLabel,
    int PendingCount,
    long? BytesDownloaded,
    long? TotalSize,
    double? RateBytesPerSecond,
    TimeSpan? EstimatedRemaining,
    IReadOnlyList<DownloadCardPendingItem> PendingItems,
    DateTimeOffset? LastDownloadedAt,
    int CompletedLast7Days,
    int FailedCount,
    int QueueDepth,
    JobFailureInfo? Failure);

public sealed record TvdbSeriesLookupCardInfo(
    bool IsProcessing,
    string? CurrentProgram,
    int PendingCount,
    DateTimeOffset? LastLookedUpAt,
    int RetryCount,
    JobFailureInfo? Failure);

public sealed record TvdbEpisodeLookupCardInfo(
    bool IsProcessing,
    string? CurrentProgram,
    int PendingCount,
    DateTimeOffset? LastLookedUpAt,
    int RetryCount,
    JobFailureInfo? Failure);

public sealed record SonarrWebhookCardInfo(
    SonarrWebhookStatus Status,
    Uri? CallbackUrl,
    IReadOnlyList<Uri> TriedUrls,
    DateTimeOffset? LastAttemptAt,
    DateTimeOffset? NextAttemptUtc);

public sealed record DownloadCardPendingItem(string ProgramName, string EpisodeTitle);

public sealed record SonarrFolderCheckCardInfo(
    SonarrFolderCheckResult? LastCheck,
    DateTimeOffset? NextCheckUtc)
{
    public SonarrFolderCheckStatus Status => LastCheck?.Status ?? SonarrFolderCheckStatus.Unknown;
}
