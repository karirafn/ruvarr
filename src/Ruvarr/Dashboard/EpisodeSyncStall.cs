using Ruvarr.Jobs.Monitoring;

namespace Ruvarr.Dashboard;

public enum StallReason
{
    Unknown,
    UpstreamRefreshFailing,
}

internal sealed record EpisodeSyncStall(TimeSpan StalledFor, StallReason Reason, int UpstreamRefreshFailureCount)
{
    // Stall is judged on ingest completion, not the seconds-apart sync tick. The program refresh
    // feeds this queue, so the threshold follows its interval and moves when that interval changes.
    internal static EpisodeSyncStall? Compute(
        DateTimeOffset now,
        DateTimeOffset? lastCompletedAt,
        DateTimeOffset notifierStartedAt,
        JobOutcome? programRefreshOutcome)
    {
        TimeSpan elapsed = now - (lastCompletedAt ?? notifierStartedAt);
        TimeSpan threshold = TimeSpan.FromHours(RefreshSchedule.ProgramRefreshIntervalHours * 2);

        // Strict >: elapsed exactly equal to threshold is "within" (LastCompletedAt within that
        // threshold → no stall warning), so the boundary itself must not stall.
        if (elapsed <= threshold)
        {
            return null;
        }

        StallReason reason = ComputeReason(elapsed, programRefreshOutcome);
        int upstreamRefreshFailureCount = reason == StallReason.UpstreamRefreshFailing
            ? programRefreshOutcome!.ConsecutiveFailures
            : 0;

        return new EpisodeSyncStall(elapsed, reason, upstreamRefreshFailureCount);
    }

    internal static StallReason ComputeReason(TimeSpan? stalledFor, JobOutcome? programRefreshOutcome)
    {
        if (stalledFor is not null && programRefreshOutcome is { ConsecutiveFailures: > 0 })
        {
            return StallReason.UpstreamRefreshFailing;
        }

        return StallReason.Unknown;
    }
}
