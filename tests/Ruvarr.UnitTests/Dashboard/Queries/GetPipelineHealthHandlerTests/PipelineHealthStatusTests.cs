using Ruvarr.Dashboard;
using Ruvarr.Dashboard.Queries.GetPipelineHealth;
using Ruvarr.RadarrFolderCheck;
using Ruvarr.RadarrWebhook;
using Ruvarr.SonarrFolderCheck;
using Ruvarr.SonarrWebhook;

using Shouldly;

namespace Ruvarr.UnitTests.Dashboard.Queries.GetPipelineHealthHandlerTests;

public sealed class PipelineHealthStatusTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);
    private static readonly JobFailureInfo Failure = new(2, "boom", At);

    [Fact]
    public void EveryStageIsHealthy_WhenNothingRunsWaitsOrFails()
    {
        // Arrange
        PipelineHealth health = Healthy() with { IsRadarrConfigured = true };

        // Act & Assert
        Enum.GetValues<PipelineStage>().Select(health.StatusOf).ShouldAllBe(s => s == StageStatus.Healthy);
    }

    [Fact]
    public void EveryStageIsUnknown_WhenSettingsAreNotReady()
    {
        // Arrange
        PipelineHealth health = Healthy() with { IsReady = false };

        // Act & Assert
        Enum.GetValues<PipelineStage>().Select(health.StatusOf).ShouldAllBe(s => s == StageStatus.Unknown);
    }

    [Fact]
    public void Ruv_IsRunning_WhileTheEpisodeSyncDrains()
    {
        // Arrange
        PipelineHealth health = Healthy() with { EpisodeSync = Healthy().EpisodeSync with { IsRunning = true, PendingCount = 3 } };

        // Act & Assert
        health.StatusOf(PipelineStage.Ruv).ShouldBe(StageStatus.Running);
    }

    [Fact]
    public void Ruv_IsFailing_WhenTheEpisodeSyncStalls()
    {
        // Arrange
        PipelineHealth health = Healthy() with
        {
            EpisodeSync = Healthy().EpisodeSync with { Stall = new EpisodeSyncStallInfo(TimeSpan.FromHours(3), StallReason.Unknown, 0) },
        };

        // Act & Assert
        health.StatusOf(PipelineStage.Ruv).ShouldBe(StageStatus.Failing);
    }

    [Fact]
    public void Matching_IsWaiting_WithPendingLookups_AndFailing_WhenALookupFails()
    {
        // Arrange
        PipelineHealth waiting = Healthy() with { TvdbEpisodeLookup = Healthy().TvdbEpisodeLookup with { PendingCount = 4 } };
        PipelineHealth failing = waiting with { TvdbSeriesLookup = Healthy().TvdbSeriesLookup with { Failure = Failure } };

        // Act & Assert
        waiting.StatusOf(PipelineStage.Matching).ShouldBe(StageStatus.Waiting);
        failing.StatusOf(PipelineStage.Matching).ShouldBe(StageStatus.Failing);
    }

    [Fact]
    public void Download_IsWaitingWhileRetrying_AndFailingOnceExhausted()
    {
        // Arrange
        PipelineHealth retrying = Healthy() with { Download = Healthy().Download with { RetryingCount = 1 } };
        PipelineHealth exhausted = Healthy() with { Download = Healthy().Download with { ExhaustedCount = 1 } };

        // Act & Assert
        retrying.StatusOf(PipelineStage.Download).ShouldBe(StageStatus.Waiting);
        exhausted.StatusOf(PipelineStage.Download).ShouldBe(StageStatus.Failing);
    }

    [Fact]
    public void Sonarr_IsUnknown_WhenNotConfigured_AndFailing_WhenTheFolderCheckFails()
    {
        // Arrange
        PipelineHealth notConfigured = Healthy() with { SonarrWebhook = Healthy().SonarrWebhook with { Status = SonarrWebhookStatus.NotConfigured } };
        PipelineHealth folderFailing = Healthy() with
        {
            SonarrFolderCheck = new SonarrFolderCheckCardInfo(new SonarrFolderCheckResult(SonarrFolderCheckStatus.Failing, "/data", At), null),
        };

        // Act & Assert
        notConfigured.StatusOf(PipelineStage.Sonarr).ShouldBe(StageStatus.Unknown);
        folderFailing.StatusOf(PipelineStage.Sonarr).ShouldBe(StageStatus.Failing);
    }

    [Fact]
    public void Radarr_IsWaitingWithoutAWebhookOutcome_FailingWhenUnreachableOrTheFolderCheckFails_AndUnknownWhenNotConfigured()
    {
        // Arrange
        PipelineHealth configured = Healthy() with { IsRadarrConfigured = true };
        PipelineHealth pending = configured with { RadarrWebhook = Healthy().RadarrWebhook with { Status = RadarrWebhookStatus.NotConfigured } };
        PipelineHealth unreachable = configured with { RadarrWebhook = Healthy().RadarrWebhook with { Status = RadarrWebhookStatus.RadarrUnreachable } };
        PipelineHealth callback = configured with { RadarrWebhook = Healthy().RadarrWebhook with { Status = RadarrWebhookStatus.CallbackUnreachable } };
        PipelineHealth folderFailing = configured with
        {
            RadarrFolderCheck = new RadarrFolderCheckCardInfo(new RadarrFolderCheckResult(RadarrFolderCheckStatus.Failing, "/data", At), null),
        };
        PipelineHealth folderUnknown = configured with { RadarrFolderCheck = new RadarrFolderCheckCardInfo(null, null) };
        PipelineHealth notConfigured = Healthy();

        // Act & Assert
        configured.StatusOf(PipelineStage.Radarr).ShouldBe(StageStatus.Healthy);
        pending.StatusOf(PipelineStage.Radarr).ShouldBe(StageStatus.Waiting);
        folderUnknown.StatusOf(PipelineStage.Radarr).ShouldBe(StageStatus.Waiting);
        unreachable.StatusOf(PipelineStage.Radarr).ShouldBe(StageStatus.Failing);
        callback.StatusOf(PipelineStage.Radarr).ShouldBe(StageStatus.Failing);
        folderFailing.StatusOf(PipelineStage.Radarr).ShouldBe(StageStatus.Failing);
        notConfigured.StatusOf(PipelineStage.Radarr).ShouldBe(StageStatus.Unknown);
    }

    [Fact]
    public void Matching_IsFailing_WhenTheTmdbMovieLookupFails_AndWaiting_WhenItHasPendingPrograms()
    {
        // Arrange
        PipelineHealth failing = Healthy() with { TmdbMovieLookup = Healthy().TmdbMovieLookup with { Failure = new JobFailureInfo(3, "boom", null) } };
        PipelineHealth waiting = Healthy() with { TmdbMovieLookup = Healthy().TmdbMovieLookup with { PendingCount = 2 } };

        // Act & Assert
        failing.StatusOf(PipelineStage.Matching).ShouldBe(StageStatus.Failing);
        waiting.StatusOf(PipelineStage.Matching).ShouldBe(StageStatus.Waiting);
    }

    internal static PipelineHealth Healthy() => new(
        IsReady: true,
        new ProgramRefreshHealth(At, 761, At.AddHours(1), null),
        new EpisodeSyncHealth(false, 0, At, TimeSpan.FromMinutes(5), At.AddMinutes(10), null, null),
        new LookupHealth(false, 0, At, At.AddMinutes(1), null),
        new LookupHealth(false, 0, At, At.AddMinutes(1), null),
        new LookupHealth(false, 0, null, At.AddMinutes(1), null),
        new DownloadHealth(false, 0, 0, 0, At, At.AddMinutes(1), null),
        new SonarrWebhookCardInfo(SonarrWebhookStatus.Registered, new Uri("http://172.17.0.5:8080/api/sonarr/webhook"), [], At, At.AddMinutes(10)),
        new SonarrFolderCheckCardInfo(new SonarrFolderCheckResult(SonarrFolderCheckStatus.Passing, "/data/torrents/tv", At), At.AddMinutes(10)),
        IsRadarrConfigured: false,
        new RadarrWebhookCardInfo(RadarrWebhookStatus.Registered, new Uri("http://172.17.0.5:8080/api/radarr/webhook"), [], At, At.AddMinutes(10)),
        new RadarrFolderCheckCardInfo(new RadarrFolderCheckResult(RadarrFolderCheckStatus.Passing, "/data/torrents/movies", At), At.AddMinutes(10)));
}
