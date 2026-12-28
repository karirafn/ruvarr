using System.Collections.Immutable;

using Ruvarr.Contracts;
using Ruvarr.Dashboard;
using Ruvarr.ProgramRefreshQueue;

namespace Ruvarr.Activity;

internal readonly record struct ActivityRunId(string Value);

internal sealed record ActivitySnapshot(
    DownloadActivity? Download,
    SyncActivity? Sync,
    LibraryCheckActivity? LibraryCheck = null,
    RefreshActivity? Refresh = null,
    RefreshingPrograms? Refreshing = null)
{
    public static ActivitySnapshot Idle { get; } = new(null, null);

    // The programs of the running refresh run that are still in one of its queues.
    public RefreshingPrograms Refreshing { get; init; } = Refreshing ?? RefreshingPrograms.None;

    // Null while nothing runs or the size of the running download is unknown.
    public DownloadProgress? DownloadProgress => Download switch
    {
        DownloadRunning { Percent: { } percent } => new PercentDownloaded(percent),
        DownloadFinishing => new FinishingUp(),
        _ => null,
    };
}

internal abstract record DownloadActivity(ActivityRunId RunId, string Title);

internal sealed record DownloadRunning(
    ActivityRunId RunId,
    string Title,
    long BytesDownloaded,
    long? TotalSize,
    double? RateBytesPerSecond,
    TimeSpan? EstimatedRemaining) : DownloadActivity(RunId, Title)
{
    // The estimated total can be too low; 100 is kept for finishing and done.
    public int? Percent => TotalSize is > 0 and { } total
        ? (int)Math.Clamp(BytesDownloaded * 100 / total, 0, 99)
        : null;
}

// The file has arrived; subtitles, trimming and the import to Sonarr or Radarr still run.
internal sealed record DownloadFinishing(ActivityRunId RunId, string Title) : DownloadActivity(RunId, Title);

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

internal abstract record LibraryCheckActivity(ActivityRunId RunId);

internal sealed record LibraryCheckRunning(ActivityRunId RunId, int CheckedCount, int TotalCount) : LibraryCheckActivity(RunId);

internal sealed record LibraryCheckDone(ActivityRunId RunId, int FoundCount) : LibraryCheckActivity(RunId);

internal sealed record LibraryCheckFailed(ActivityRunId RunId, string Reason) : LibraryCheckActivity(RunId);

// A refresh run covers the programs the user refreshed while it ran.
internal abstract record RefreshTarget(int ProgramCount);

internal sealed record RefreshOfOne(int RuvId, string Name) : RefreshTarget(1);

internal sealed record RefreshOfSeveral(int Count) : RefreshTarget(Count);

internal abstract record RefreshActivity(ActivityRunId RunId);

internal sealed record RefreshRunningOne(ActivityRunId RunId, RefreshOfOne Program, RefreshStep Step) : RefreshActivity(RunId);

internal sealed record RefreshRunningSeveral(ActivityRunId RunId, int DoneCount, int TotalCount) : RefreshActivity(RunId);

// Changes is null when the state before or after the refresh could not be read.
internal sealed record RefreshDone(ActivityRunId RunId, RefreshTarget Target, RefreshChanges? Changes) : RefreshActivity(RunId);

// The RÚV sync deleted the one refreshed program because RÚV no longer has it.
internal sealed record RefreshGone(ActivityRunId RunId, string Name) : RefreshActivity(RunId);

internal sealed record RefreshFailed(
    ActivityRunId RunId,
    RefreshTarget Target,
    int FailedCount,
    RefreshStepFailures FailedSteps,
    RefreshChanges? Changes) : RefreshActivity(RunId);

// Compares by content, so a rebuilt snapshot with the same programs equals the published one.
internal sealed record RefreshingPrograms
{
    private readonly ImmutableSortedSet<int> _ruvIds;

    private RefreshingPrograms(ImmutableSortedSet<int> ruvIds) => _ruvIds = ruvIds;

    public static RefreshingPrograms None { get; } = new(ImmutableSortedSet<int>.Empty);

    public static RefreshingPrograms Of(IEnumerable<int> ruvIds) => new(ruvIds.ToImmutableSortedSet());

    public bool Contains(int ruvId) => _ruvIds.Contains(ruvId);

    // The programs listed here that are no longer listed in next.
    public IReadOnlyList<int> LeftIn(RefreshingPrograms next) => [.. _ruvIds.Except(next._ruvIds)];

    public bool Equals(RefreshingPrograms? other) => other is not null && _ruvIds.SequenceEqual(other._ruvIds);

    public override int GetHashCode()
    {
        HashCode hash = new();
        foreach (int ruvId in _ruvIds)
        {
            hash.Add(ruvId);
        }

        return hash.ToHashCode();
    }
}

internal sealed record ActivityChangedEvent(ActivitySnapshot Snapshot);
