using Ruvarr.RadarrFolderCheck;
using Ruvarr.RadarrWebhook;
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
    LookupHealth TmdbMovieLookup,
    DownloadHealth Download,
    SonarrWebhookCardInfo SonarrWebhook,
    SonarrFolderCheckCardInfo SonarrFolderCheck,
    bool IsRadarrConfigured,
    RadarrWebhookCardInfo RadarrWebhook,
    RadarrFolderCheckCardInfo RadarrFolderCheck)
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
            PipelineStage.Radarr => RadarrStatus(),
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
        if (TvdbSeriesLookup.Failure is not null || TvdbEpisodeLookup.Failure is not null || TmdbMovieLookup.Failure is not null)
        {
            return StageStatus.Failing;
        }

        if (TvdbSeriesLookup.IsProcessing || TvdbEpisodeLookup.IsProcessing)
        {
            return StageStatus.Running;
        }

        return TvdbSeriesLookup.PendingCount + TvdbEpisodeLookup.PendingCount + TmdbMovieLookup.PendingCount > 0 ? StageStatus.Waiting : StageStatus.Healthy;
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

    private StageStatus RadarrStatus()
    {
        if (!IsRadarrConfigured)
        {
            return StageStatus.Unknown;
        }

        if (RadarrWebhook.Status is RadarrWebhookStatus.RadarrUnreachable or RadarrWebhookStatus.CallbackUnreachable
            || RadarrFolderCheck.Status == RadarrFolderCheckStatus.Failing)
        {
            return StageStatus.Failing;
        }

        return RadarrWebhook.Status == RadarrWebhookStatus.NotConfigured || RadarrFolderCheck.Status == RadarrFolderCheckStatus.Unknown
            ? StageStatus.Waiting
            : StageStatus.Healthy;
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

public sealed record RadarrWebhookCardInfo(
    RadarrWebhookStatus Status,
    Uri? CallbackUrl,
    IReadOnlyList<Uri> TriedUrls,
    DateTimeOffset? LastAttemptAt,
    DateTimeOffset? NextAttemptUtc);

public sealed record RadarrFolderCheckCardInfo(
    RadarrFolderCheckResult? LastCheck,
    DateTimeOffset? NextCheckUtc)
{
    public RadarrFolderCheckStatus Status => LastCheck?.Status ?? RadarrFolderCheckStatus.Unknown;
}
