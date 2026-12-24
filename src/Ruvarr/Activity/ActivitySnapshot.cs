using Ruvarr.Contracts;
using Ruvarr.Dashboard;

namespace Ruvarr.Activity;

internal readonly record struct ActivityRunId(string Value);

internal sealed record ActivitySnapshot(DownloadActivity? Download, SyncActivity? Sync)
{
    public static ActivitySnapshot Idle { get; } = new(null, null);

    public int? DownloadPercent =>
        Download is DownloadRunning { TotalSize: > 0 } running
            ? (int)Math.Clamp(running.BytesDownloaded * 100 / running.TotalSize.Value, 0, 100)
            : null;
}

internal abstract record DownloadActivity(ActivityRunId RunId, string Title);

internal sealed record DownloadRunning(
    ActivityRunId RunId,
    string Title,
    long BytesDownloaded,
    long? TotalSize,
    double? RateBytesPerSecond,
    TimeSpan? EstimatedRemaining) : DownloadActivity(RunId, Title);

internal sealed record DownloadDone(
    ActivityRunId RunId,
    string Title,
    long Size,
    TimeSpan Duration) : DownloadActivity(RunId, Title);

internal sealed record DownloadFailed(
    ActivityRunId RunId,
    string Title,
    DownloadQueueStatus Status,
    DateTime? NextRetryAtUtc,
    int RetryCount) : DownloadActivity(RunId, Title);

internal abstract record SyncActivity(ActivityRunId RunId);

internal sealed record SyncRunning(
    ActivityRunId RunId,
    int CompletedCount,
    int TotalCount,
    TimeSpan? EstimatedRemaining) : SyncActivity(RunId);

internal sealed record SyncDone(ActivityRunId RunId, int ProgramCount, int NewEpisodeCount) : SyncActivity(RunId);

internal sealed record SyncStalled(
    ActivityRunId RunId,
    TimeSpan StalledFor,
    StallReason Reason,
    int UpstreamRefreshFailureCount) : SyncActivity(RunId);

internal sealed record SyncFailing(ActivityRunId RunId, int ConsecutiveFailures) : SyncActivity(RunId);

internal sealed record ActivityChangedEvent(ActivitySnapshot Snapshot);
