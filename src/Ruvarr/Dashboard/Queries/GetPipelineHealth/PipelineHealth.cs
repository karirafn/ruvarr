using Ruvarr.SonarrFolderCheck;
using Ruvarr.SonarrWebhook;

namespace Ruvarr.Dashboard.Queries.GetPipelineHealth;

public enum StageStatus
{
    Unknown,
    Healthy,
    Running,
    Waiting,
    Failing,
}

public sealed record PipelineHealth(
    bool IsReady,
    ProgramRefreshHealth ProgramRefresh,
    EpisodeSyncHealth EpisodeSync,
    LookupHealth TvdbSeriesLookup,
    LookupHealth TvdbEpisodeLookup,
    DownloadHealth Download,
    SonarrWebhookCardInfo SonarrWebhook,
    SonarrFolderCheckCardInfo SonarrFolderCheck)
{
    public StageStatus StatusOf(PipelineStage stage)
    {
        if (!IsReady)
        {
            return StageStatus.Unknown;
        }

        return stage switch
        {
            PipelineStage.Ruv => RuvStatus(),
            PipelineStage.Matching => MatchingStatus(),
            PipelineStage.Download => DownloadStatus(),
            PipelineStage.Sonarr => SonarrStatus(),
            _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, null),
        };
    }

    private StageStatus RuvStatus()
    {
        if (ProgramRefresh.Failure is not null || EpisodeSync.Failure is not null || EpisodeSync.Stall is not null)
        {
            return StageStatus.Failing;
        }

        return EpisodeSync.IsRunning ? StageStatus.Running : StageStatus.Healthy;
    }

    private StageStatus MatchingStatus()
    {
        if (TvdbSeriesLookup.Failure is not null || TvdbEpisodeLookup.Failure is not null)
        {
            return StageStatus.Failing;
        }

        if (TvdbSeriesLookup.IsProcessing || TvdbEpisodeLookup.IsProcessing)
        {
            return StageStatus.Running;
        }

        return TvdbSeriesLookup.PendingCount + TvdbEpisodeLookup.PendingCount > 0 ? StageStatus.Waiting : StageStatus.Healthy;
    }

    private StageStatus DownloadStatus()
    {
        if (Download.Failure is not null || Download.ExhaustedCount > 0)
        {
            return StageStatus.Failing;
        }

        if (Download.IsDownloading)
        {
            return StageStatus.Running;
        }

        return Download.RetryingCount + Download.PendingCount > 0 ? StageStatus.Waiting : StageStatus.Healthy;
    }

    private StageStatus SonarrStatus()
    {
        if (SonarrWebhook.Status == SonarrWebhookStatus.NotConfigured)
        {
            return StageStatus.Unknown;
        }

        if (SonarrWebhook.Status is SonarrWebhookStatus.SonarrUnreachable or SonarrWebhookStatus.CallbackUnreachable
            || SonarrFolderCheck.Status == SonarrFolderCheckStatus.Failing)
        {
            return StageStatus.Failing;
        }

        return SonarrWebhook.Status == SonarrWebhookStatus.Pending || SonarrFolderCheck.Status == SonarrFolderCheckStatus.Unknown
            ? StageStatus.Waiting
            : StageStatus.Healthy;
    }
}

public sealed record ProgramRefreshHealth(
    DateTimeOffset? LastRunAt,
    int? LastQueuedCount,
    DateTimeOffset? NextRunAt,
    JobFailureInfo? Failure);

public sealed record EpisodeSyncHealth(
    bool IsRunning,
    int PendingCount,
    DateTimeOffset? LastCompletedAt,
    TimeSpan? LastRunDuration,
    DateTimeOffset? NextRunAt,
    EpisodeSyncStallInfo? Stall,
    JobFailureInfo? Failure);

public sealed record EpisodeSyncStallInfo(TimeSpan StalledFor, StallReason Reason, int UpstreamRefreshFailureCount);

public sealed record LookupHealth(
    bool IsProcessing,
    int PendingCount,
    DateTimeOffset? LastRunAt,
    DateTimeOffset? NextRunAt,
    JobFailureInfo? Failure);

public sealed record DownloadHealth(
    bool IsDownloading,
    int PendingCount,
    int RetryingCount,
    int ExhaustedCount,
    DateTimeOffset? LastDownloadedAt,
    DateTimeOffset? NextRunAt,
    JobFailureInfo? Failure);

public sealed record SonarrWebhookCardInfo(
    SonarrWebhookStatus Status,
    Uri? CallbackUrl,
    IReadOnlyList<Uri> TriedUrls,
    DateTimeOffset? LastAttemptAt,
    DateTimeOffset? NextAttemptUtc);

public sealed record SonarrFolderCheckCardInfo(
    SonarrFolderCheckResult? LastCheck,
    DateTimeOffset? NextCheckUtc)
{
    public SonarrFolderCheckStatus Status => LastCheck?.Status ?? SonarrFolderCheckStatus.Unknown;
}
