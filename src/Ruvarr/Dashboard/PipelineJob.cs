using Quartz;

using Ruvarr.Jobs;
using Ruvarr.TvdbEpisodeLookup.Jobs;
using Ruvarr.TvdbSeriesLookup.Jobs;

namespace Ruvarr.Dashboard;

public enum PipelineStage
{
    Ruv,
    Matching,
    Download,
    Sonarr,
}

public enum PipelineJob
{
    ProgramRefresh,
    EpisodeSync,
    TvdbSeriesLookup,
    TvdbEpisodeLookup,
    Download,
}

internal static class PipelineJobExtensions
{
    internal static IReadOnlyList<PipelineJob> All { get; } = Enum.GetValues<PipelineJob>();

    // JobOutcomeNotifier and Quartz both key a job by nameof(<JobType>), the identity registration gives it.
    internal static JobKey JobKey(this PipelineJob job) => new(job switch
    {
        PipelineJob.ProgramRefresh => nameof(RuvProgramRefreshJob),
        PipelineJob.EpisodeSync => nameof(RuvEpisodesSyncJob),
        PipelineJob.TvdbSeriesLookup => nameof(TvdbSeriesLookupJob),
        PipelineJob.TvdbEpisodeLookup => nameof(TvdbEpisodeLookupJob),
        PipelineJob.Download => nameof(DownloadQueueProcessor),
        _ => throw new ArgumentOutOfRangeException(nameof(job), job, null),
    });

    internal static string DisplayName(this PipelineJob job) => job switch
    {
        PipelineJob.ProgramRefresh => "Program refresh",
        PipelineJob.EpisodeSync => "Episode sync",
        PipelineJob.TvdbSeriesLookup => "TVDB series lookup",
        PipelineJob.TvdbEpisodeLookup => "TVDB episode lookup",
        PipelineJob.Download => "Download",
        _ => throw new ArgumentOutOfRangeException(nameof(job), job, null),
    };

    internal static string DisplayName(this PipelineStage stage) => stage switch
    {
        PipelineStage.Ruv => "RÚV",
        PipelineStage.Matching => "Matching",
        PipelineStage.Download => "Download",
        PipelineStage.Sonarr => "Sonarr",
        _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, null),
    };

    internal static PipelineStage Stage(this PipelineJob job) => job switch
    {
        PipelineJob.ProgramRefresh or PipelineJob.EpisodeSync => PipelineStage.Ruv,
        PipelineJob.TvdbSeriesLookup or PipelineJob.TvdbEpisodeLookup => PipelineStage.Matching,
        PipelineJob.Download => PipelineStage.Download,
        _ => throw new ArgumentOutOfRangeException(nameof(job), job, null),
    };
}
