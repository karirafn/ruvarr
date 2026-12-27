using NSubstitute;

using Ruvarr.Activity;
using Ruvarr.Contracts;
using Ruvarr.Dashboard;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
using Ruvarr.Downloads.Notifiers;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Jobs;
using Ruvarr.Jobs.Monitoring;
using Ruvarr.LibraryCheck;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;
using Ruvarr.Testing.Time;

using Shouldly;

namespace Ruvarr.UnitTests.Activity;

public sealed class ActivityMonitorTests : IAsyncDisposable
{
    private readonly ActivityHarness _h = new();
    private readonly ManualTimeProvider _time;
    private readonly ActivityHarness.RecordingBroadcaster _broadcaster;
    private readonly DownloadProgressNotifier _downloads;
    private readonly ProgramRefreshNotifier _sync;
    private readonly JobOutcomeNotifier _jobOutcomes;
    private readonly ActivityMonitor _sut;

    public ActivityMonitorTests()
    {
        _time = _h.Time;
        _broadcaster = _h.Broadcaster;
        _downloads = _h.Downloads;
        _sync = _h.Sync;
        _jobOutcomes = _h.JobOutcomes;
        _sut = _h.Monitor;
    }

    public ValueTask DisposeAsync() => _h.DisposeAsync();

    [Fact]
    public void BurstOfProgressReports_PublishesAtMostOncePerSecond()
    {
        // Arrange
        _h.StartDownload(new DownloadQueueItemBuilder().Build(), totalSize: 100_000_000);
        _time.Advance(TimeSpan.FromSeconds(3));
        int before = _broadcaster.Changes.Count;

        // Act: 50 reports, 60 ms apart, span exactly 3 s.
        for (int i = 1; i <= 50; i++)
        {
            _downloads.ReportProgress(new FfmpegProgressData(i * 1_000_000L, TimeSpan.FromSeconds(i)));
            _sut.OnDownloadProgress();
            _time.Advance(TimeSpan.FromMilliseconds(60));
        }

        _time.Advance(TimeSpan.FromSeconds(1));

        // Assert
        List<(DateTimeOffset At, ActivitySnapshot Snapshot)> burst = [.. _broadcaster.Changes.Skip(before)];
        burst.Count.ShouldBeInRange(3, 4);
        burst.Zip(burst.Skip(1)).ShouldAllBe(pair => pair.Second.At - pair.First.At >= TimeSpan.FromSeconds(1));
        burst[^1].Snapshot.Download.ShouldBeOfType<DownloadRunning>().BytesDownloaded.ShouldBe(50_000_000L);
    }

    [Fact]
    public void DownloadRunningUnderTwoSeconds_IsNotInSnapshot()
    {
        // Arrange
        _h.StartDownload(new DownloadQueueItemBuilder().Build(), totalSize: null);

        // Act
        _time.Advance(TimeSpan.FromMilliseconds(1999));

        // Assert
        _sut.Current.Download.ShouldBeNull();
    }

    [Fact]
    public void DownloadRunningForTwoSeconds_IsPublishedAsRunning()
    {
        // Arrange
        RuvEpisode episode = new RuvEpisodeBuilder()
            .WithProgram(new RuvProgramBuilder().WithName("Kraftaflan").Build())
            .WithTitle("Þáttur 16")
            .Build();
        _h.StartDownload(new DownloadQueueItemBuilder().WithEpisode(episode).Build(), totalSize: 1000);

        // Act
        _time.Advance(TimeSpan.FromSeconds(2));

        // Assert
        DownloadRunning running = _broadcaster.Changes[^1].Snapshot.Download.ShouldBeOfType<DownloadRunning>();
        running.Title.ShouldBe("Kraftaflan Þáttur 16");
        running.TotalSize.ShouldBe(1000);
    }

    [Fact]
    public void DownloadFinishedUnderTwoSeconds_PublishesNothing()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Build();
        _h.StartDownload(item, totalSize: null);
        _time.Advance(TimeSpan.FromSeconds(1));

        // Act
        _h.CompleteDownload(item);
        _time.Advance(TimeSpan.FromSeconds(10));

        // Assert
        _broadcaster.Changes.ShouldAllBe(c => c.Snapshot.Download == null);
    }

    [Fact]
    public void DownloadFinishedAfterTwoSeconds_ShowsDoneForFourSeconds()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Build();
        _h.StartDownload(item, totalSize: null);
        _downloads.ReportProgress(new FfmpegProgressData(612_000_000, TimeSpan.FromMinutes(1)));
        _sut.OnDownloadProgress();
        _time.Advance(TimeSpan.FromSeconds(151));

        // Act
        _h.CompleteDownload(item);
        _time.Advance(TimeSpan.FromSeconds(1));
        ActivitySnapshot during = _sut.Current;
        _time.Advance(TimeSpan.FromSeconds(3));

        // Assert
        DownloadDone done = during.Download.ShouldBeOfType<DownloadDone>();
        done.Size.ShouldBe(612_000_000);
        done.Duration.ShouldBe(TimeSpan.FromSeconds(151));
        _sut.Current.Download.ShouldBeNull();
    }

    [Fact]
    public void EachDownloadStart_GetsANewRunIdentity()
    {
        // Arrange
        DownloadQueueItem first = new DownloadQueueItemBuilder().Build();
        _h.StartDownload(first, totalSize: null);
        _time.Advance(TimeSpan.FromSeconds(2));
        ActivityRunId firstRun = _sut.Current.Download!.RunId;
        _h.CompleteDownload(first);
        _time.Advance(TimeSpan.FromSeconds(5));

        // Act
        _h.StartDownload(first, totalSize: null);
        _time.Advance(TimeSpan.FromSeconds(2));

        // Assert
        _sut.Current.Download.ShouldNotBeNull().RunId.ShouldNotBe(firstRun);
    }

    [Fact]
    public void DownloadFailedImmediately_ShowsFailureWithRetryTime()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Build();
        _sut.OnDownloadStarted(item);
        item.MarkFailed("ffmpeg failed");

        // Act
        _sut.OnDownloadFailed(item);

        // Assert
        DownloadFailed failed = _sut.Current.Download.ShouldBeOfType<DownloadFailed>();
        failed.Status.ShouldBe(DownloadQueueStatus.Failed);
        failed.NextRetryAtUtc.ShouldBe(item.NextRetryAt);
    }

    [Fact]
    public void DownloadExhausted_ShowsTriesUsed()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Exhausted().Build();

        // Act
        _sut.OnDownloadFailed(item);

        // Assert
        DownloadFailed failed = _sut.Current.Download.ShouldBeOfType<DownloadFailed>();
        failed.Status.ShouldBe(DownloadQueueStatus.Exhausted);
        failed.RetryCount.ShouldBe(item.RetryCount);
    }

    [Fact]
    public void ImportFailureAfterDone_TurnsThatRunIntoAFailure()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Build();
        _h.StartDownload(item, totalSize: null);
        _time.Advance(TimeSpan.FromSeconds(3));
        ActivityRunId run = _sut.Current.Download!.RunId;
        _h.CompleteDownload(item);
        _time.Advance(TimeSpan.FromSeconds(10));
        item.MarkFailed("Sonarr import failed");

        // Act
        _sut.OnDownloadFailed(item);

        // Assert
        _sut.Current.Download.ShouldBeOfType<DownloadFailed>().RunId.ShouldBe(run);
    }

    [Fact]
    public void ProgressHandledAfterAFailure_KeepsTheFailure()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Build();
        _h.StartDownload(item, totalSize: null);
        _time.Advance(TimeSpan.FromSeconds(3));
        ActivityRunId run = _sut.Current.Download!.RunId;
        _h.FailDownload(item, "move to completed failed");

        // Act
        _sut.OnDownloadProgress();

        // Assert
        _sut.Current.Download.ShouldBeOfType<DownloadFailed>().RunId.ShouldBe(run);
    }

    [Fact]
    public void RetryStartingAfterFailure_BecomesARunningDownloadAgain()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Build();
        _sut.OnDownloadStarted(item);
        item.MarkFailed("ffmpeg failed");
        _sut.OnDownloadFailed(item);
        ActivityRunId failedRun = _sut.Current.Download!.RunId;

        // Act
        _h.StartDownload(item, totalSize: null);
        _time.Advance(TimeSpan.FromSeconds(2));

        // Assert
        DownloadRunning running = _sut.Current.Download.ShouldBeOfType<DownloadRunning>();
        running.RunId.ShouldNotBe(failedRun);
    }

    [Fact]
    public void SyncRunningForTwoSeconds_ShowsProgressAndIsIdentifiedByBatchStart()
    {
        // Arrange
        _h.EnqueueSync(1, 2, 3, 4);
        DateTimeOffset batchStartedAt = _sync.BatchStartedAt!.Value;
        _time.Advance(TimeSpan.FromSeconds(30));

        // Act
        _h.CompleteSync(1);

        // Assert
        SyncRunning running = _sut.Current.Sync.ShouldBeOfType<SyncRunning>();
        running.RunId.ShouldBe(new ActivityRunId($"sync-{batchStartedAt.UtcTicks}"));
        running.CompletedCount.ShouldBe(1);
        running.TotalCount.ShouldBe(4);
        running.EstimatedRemaining.ShouldBe(TimeSpan.FromSeconds(90));
    }

    [Fact]
    public void SyncQueuedBehindPriorityRefresh_RunningForTwoSeconds_ShowsSyncRunning()
    {
        // Arrange
        _sync.PriorityEnqueue(1, "Program 1");
        _sut.OnSyncQueueChanged();
        _h.EnqueueSync(2, 3);

        // Act
        _time.Advance(TimeSpan.FromSeconds(2));

        // Assert
        SyncRunning running = _broadcaster.Changes[^1].Snapshot.Sync.ShouldBeOfType<SyncRunning>();
        running.TotalCount.ShouldBe(3);
    }

    [Fact]
    public void SyncUnderTwoSeconds_PublishesNothing()
    {
        // Arrange
        _h.EnqueueSync(1);
        _time.Advance(TimeSpan.FromSeconds(1));

        // Act
        _h.CompleteSync(1);
        _time.Advance(TimeSpan.FromSeconds(10));

        // Assert
        _broadcaster.Changes.ShouldAllBe(c => c.Snapshot.Sync == null);
    }

    [Fact]
    public async Task SyncFinishedWithNewEpisodes_ShowsDoneWithTheirCount()
    {
        // Arrange
        await _h.SeedEpisodesAsync(2);
        _h.EnqueueSync(1, 2, 3);
        _time.Advance(TimeSpan.FromSeconds(5));
        _h.CompleteSync(1);
        _h.CompleteSync(2);

        // Act
        _h.CompleteSync(3);

        // Assert
        SyncDone done = await ActivityHarness.WaitForAsync(() => _sut.Current.Sync as SyncDone);
        done.ProgramCount.ShouldBe(3);
        done.NewEpisodeCount.ShouldBe(2);
    }

    [Fact]
    public async Task SyncFinishedWithNoNewEpisodes_LeavesWithoutConfirmation()
    {
        // Arrange
        _h.EnqueueSync(1);
        _time.Advance(TimeSpan.FromSeconds(5));

        // Act
        _h.CompleteSync(1);

        // Assert
        await ActivityHarness.WaitForAsync(() => _broadcaster.Changes[^1].Snapshot.Sync is null ? true : (bool?)null);
        _broadcaster.Changes.ShouldNotContain(c => c.Snapshot.Sync is SyncDone);
    }

    [Fact]
    public void SyncJobFailing_ShowsFailureWithRunCount()
    {
        // Arrange
        _jobOutcomes.RecordFailure(nameof(RuvEpisodesSyncJob), "boom");
        _jobOutcomes.RecordFailure(nameof(RuvEpisodesSyncJob), "boom");

        // Act
        _time.Advance(TimeSpan.FromSeconds(60));

        // Assert
        _broadcaster.Changes[^1].Snapshot.Sync.ShouldBeOfType<SyncFailing>().ConsecutiveFailures.ShouldBe(2);
    }

    [Fact]
    public void NoSyncFinishedInTwiceTheRefreshInterval_ShowsStalled()
    {
        // Act
        _time.Advance(TimeSpan.FromHours(RefreshSchedule.ProgramRefreshIntervalHours * 2) + TimeSpan.FromMinutes(1));

        // Assert
        SyncStalled stalled = _broadcaster.Changes[^1].Snapshot.Sync.ShouldBeOfType<SyncStalled>();
        stalled.Reason.ShouldBe(StallReason.Unknown);
    }

    [Fact]
    public void SettingsNotReady_ShowsNoActivity()
    {
        // Arrange
        _h.Settings.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: string.Empty,
            SonarrApiKey: string.Empty,
            TvdbApiKey: string.Empty,
            TmdbApiKey: string.Empty));
        DownloadQueueItem item = new DownloadQueueItemBuilder().Exhausted().Build();

        // Act
        _sut.OnDownloadFailed(item);

        // Assert
        _sut.Current.ShouldBe(ActivitySnapshot.Idle);
    }

    [Fact]
    public async Task FailureBroadcastAsADomainEvent_ReachesTheMonitor()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Exhausted().Build();

        // Act
        _broadcaster.Publish(new DownloadFailedEvent(item));

        // Assert
        DownloadFailed failed = await ActivityHarness.WaitForAsync(() => _sut.Current.Download as DownloadFailed);
        failed.Status.ShouldBe(DownloadQueueStatus.Exhausted);
    }

    [Fact]
    public void MovieDownload_IsTitledWithNameAndYear_FromQueueStart()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder().WithName("Aleinn heima").WithMovieCandidate().Build();
        program.MatchTmdb(new TmdbMovieBuilder().WithName("Home Alone").WithYear(1990).Build());
        RuvEpisode episode = new RuvEpisodeBuilder().WithProgram(program).WithTitle("Aleinn heima").Build();

        // Act
        _h.StartDownload(new DownloadQueueItemBuilder().WithEpisode(episode).Build(), totalSize: null);
        _time.Advance(TimeSpan.FromSeconds(2));

        // Assert
        _sut.Current.Download.ShouldNotBeNull().Title.ShouldBe("Home Alone (1990)");
    }

    [Fact]
    public void MovieDownload_IsTitledWithNameAndYear_WhenProgressArrivesFirst()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder().WithName("Aleinn heima").WithMovieCandidate().Build();
        program.MatchTmdb(new TmdbMovieBuilder().WithName("Home Alone").WithYear(1990).Build());
        RuvEpisode episode = new RuvEpisodeBuilder().WithProgram(program).WithTitle("Aleinn heima").Build();

        // Act
        _h.Downloads.StartDownload(program.Name, episode.Title, null, episode.DownloadName, totalSize: null);
        _h.Monitor.OnDownloadProgress();
        _time.Advance(TimeSpan.FromSeconds(2));

        // Assert
        _sut.Current.Download.ShouldNotBeNull().Title.ShouldBe("Home Alone (1990)");
    }

    [Fact]
    public void MovieDownload_IsTitledWithNameAndYear_WhenItFailsWithoutARun()
    {
        // Arrange
        RuvProgram program = new RuvProgramBuilder().WithName("Aleinn heima").WithMovieCandidate().Build();
        program.MatchTmdb(new TmdbMovieBuilder().WithName("Home Alone").WithYear(1990).Build());
        RuvEpisode episode = new RuvEpisodeBuilder().WithProgram(program).WithTitle("Aleinn heima").Build();
        DownloadQueueItem item = new DownloadQueueItemBuilder().WithEpisode(episode).Build();
        item.MarkFailed("ffmpeg failed");

        // Act
        _sut.OnDownloadFailed(item);

        // Assert
        _sut.Current.Download.ShouldNotBeNull().Title.ShouldBe("Home Alone (1990)");
    }

    [Fact]
    public void LibraryCheckRunning_ShowsCheckedAndTotalEpisodes()
    {
        // Act
        _sut.OnLibraryCheckChanged(new LibraryCheckState.Running("library-check-1", 84, 203, []));

        // Assert
        _broadcaster.Changes[^1].Snapshot.LibraryCheck.ShouldBe(new LibraryCheckRunning(new ActivityRunId("library-check-1"), 84, 203));
    }

    [Fact]
    public void LibraryCheckFinished_ShowsDoneForFourSeconds()
    {
        // Arrange
        _sut.OnLibraryCheckChanged(new LibraryCheckState.Running("library-check-1", 0, 1, []));

        // Act
        _sut.OnLibraryCheckChanged(new LibraryCheckState.Finished("library-check-1", 1, []));
        _time.Advance(TimeSpan.FromSeconds(1));
        LibraryCheckActivity? shown = _sut.Current.LibraryCheck;
        _time.Advance(ActivityMonitor.DoneWindow);

        // Assert
        shown.ShouldBe(new LibraryCheckDone(new ActivityRunId("library-check-1"), 0));
        _sut.Current.LibraryCheck.ShouldBeNull();
    }

    [Fact]
    public void LibraryCheckStopped_ShowsNothing()
    {
        // Arrange
        _sut.OnLibraryCheckChanged(new LibraryCheckState.Running("library-check-1", 3, 10, []));

        // Act
        _sut.OnLibraryCheckChanged(new LibraryCheckState.Stopped("library-check-1", 3, 10, []));

        // Assert
        _sut.Current.LibraryCheck.ShouldBeNull();
    }

    [Fact]
    public void LibraryCheckFailed_ShowsTheReason()
    {
        // Act
        _sut.OnLibraryCheckChanged(new LibraryCheckState.Failed("library-check-1", "Sonarr could not be reached"));

        // Assert
        _sut.Current.LibraryCheck.ShouldBe(new LibraryCheckFailed(new ActivityRunId("library-check-1"), "Sonarr could not be reached"));
    }

    [Fact]
    public async Task LibraryCheckBroadcast_ReachesTheMonitor()
    {
        // Act
        _broadcaster.Publish(new LibraryCheckChangedEvent(new LibraryCheckState.Running("library-check-1", 1, 2, [])));

        // Assert
        await Poll.UntilAsync(() => _sut.Current.LibraryCheck is not null);
        _sut.Current.LibraryCheck.ShouldBeOfType<LibraryCheckRunning>().CheckedCount.ShouldBe(1);
    }

    [Fact]
    public void DiscardedDownload_LeavesNoRunningDownload()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Build();
        _h.StartDownload(item, totalSize: 1000);
        _time.Advance(TimeSpan.FromSeconds(2));

        // Act
        _sut.OnDownloadDiscarded(item);

        // Assert
        _sut.Current.Download.ShouldBeNull();
    }
}
