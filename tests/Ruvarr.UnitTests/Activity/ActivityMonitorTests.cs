using NSubstitute;

using Ruvarr.Abstractions;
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
using Ruvarr.ProgramRefreshQueue;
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
        _h.StartDownload(new DownloadQueueItemBuilder().Build(), streamSeconds: 100);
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
        _h.StartDownload(new DownloadQueueItemBuilder().Build(), streamSeconds: null);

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
        _h.StartDownload(new DownloadQueueItemBuilder().WithEpisode(episode).Build(), streamSeconds: 100);
        _downloads.ReportProgress(new FfmpegProgressData(420, TimeSpan.FromSeconds(42)));
        _sut.OnDownloadProgress();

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
        _h.StartDownload(item, streamSeconds: null);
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
        _h.StartDownload(item, streamSeconds: null);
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
        _h.StartDownload(first, streamSeconds: null);
        _time.Advance(TimeSpan.FromSeconds(2));
        ActivityRunId firstRun = _sut.Current.Download!.RunId;
        _h.CompleteDownload(first);
        _time.Advance(TimeSpan.FromSeconds(5));

        // Act
        _h.StartDownload(first, streamSeconds: null);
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
        _h.StartDownload(item, streamSeconds: null);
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
        _h.StartDownload(item, streamSeconds: null);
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
        _h.StartDownload(item, streamSeconds: null);
        _time.Advance(TimeSpan.FromSeconds(2));

        // Assert
        DownloadRunning running = _sut.Current.Download.ShouldBeOfType<DownloadRunning>();
        running.RunId.ShouldNotBe(failedRun);
    }

    [Fact]
    public void DownloadThatRunsPastItsStreamDuration_StopsAtNinetyNinePercent()
    {
        // Arrange
        _h.StartDownload(new DownloadQueueItemBuilder().Build(), streamSeconds: 10);
        _downloads.ReportProgress(new FfmpegProgressData(1500, TimeSpan.FromSeconds(15)));
        _sut.OnDownloadProgress();

        // Act
        _time.Advance(TimeSpan.FromSeconds(2));

        // Assert
        _sut.Current.Download.ShouldBeOfType<DownloadRunning>().Percent.ShouldBe(99);
        _sut.Current.DownloadProgress.ShouldBe(new PercentDownloaded(99));
    }

    [Fact]
    public void DownloadOfUnknownSize_HasNoProgress()
    {
        // Arrange
        _h.StartDownload(new DownloadQueueItemBuilder().Build(), streamSeconds: null);

        // Act
        _time.Advance(TimeSpan.FromSeconds(2));

        // Assert
        _sut.Current.DownloadProgress.ShouldBeNull();
    }

    [Fact]
    public void DownloadWhoseFileHasArrived_IsPublishedAsFinishing()
    {
        // Arrange
        RuvEpisode episode = new RuvEpisodeBuilder()
            .WithProgram(new RuvProgramBuilder().WithName("Kraftaflan").Build())
            .WithTitle("Þáttur 16")
            .Build();
        _h.StartDownload(new DownloadQueueItemBuilder().WithEpisode(episode).Build(), streamSeconds: 100);
        _time.Advance(TimeSpan.FromSeconds(2));
        ActivityRunId run = _sut.Current.Download!.RunId;

        // Act
        _h.FinishDownload();
        _time.Advance(TimeSpan.FromSeconds(1));

        // Assert
        DownloadFinishing finishing = _broadcaster.Changes[^1].Snapshot.Download.ShouldBeOfType<DownloadFinishing>();
        finishing.RunId.ShouldBe(run);
        finishing.Title.ShouldBe("Kraftaflan Þáttur 16");
        _sut.Current.DownloadProgress.ShouldBe(new FinishingUp());
    }

    [Fact]
    public void FinishingDownload_StaysFinishing_AfterItsProgressIsCompletedBeforeTheImport()
    {
        // Arrange
        _h.StartDownload(new DownloadQueueItemBuilder().Build(), streamSeconds: 100);
        _time.Advance(TimeSpan.FromSeconds(2));
        _h.FinishDownload();

        // Act
        _downloads.CompleteDownload();
        _sut.OnDownloadProgress();

        // Assert
        _sut.Current.Download.ShouldBeOfType<DownloadFinishing>();
    }

    [Fact]
    public void FinishingDownloadUnderTwoSeconds_IsNotInSnapshot()
    {
        // Arrange
        _h.StartDownload(new DownloadQueueItemBuilder().Build(), streamSeconds: 100);
        _h.FinishDownload();

        // Act
        _time.Advance(TimeSpan.FromMilliseconds(1999));

        // Assert
        _sut.Current.Download.ShouldBeNull();
    }

    [Fact]
    public void ReusedFile_IsFinishingFromTheStart()
    {
        // Arrange
        _h.StartReusedDownload(new DownloadQueueItemBuilder().Build());

        // Act
        _time.Advance(TimeSpan.FromSeconds(2));

        // Assert
        _sut.Current.Download.ShouldBeOfType<DownloadFinishing>();
    }

    [Fact]
    public void FinishingDownload_ShowsDoneWithTheDownloadedSize_WhenTheItemCompletes()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Build();
        _h.StartDownload(item, streamSeconds: 100);
        _downloads.ReportProgress(new FfmpegProgressData(900, TimeSpan.FromSeconds(90)));
        _sut.OnDownloadProgress();
        _time.Advance(TimeSpan.FromSeconds(3));
        _h.FinishDownload();

        // Act
        _h.CompleteDownload(item);

        // Assert
        _sut.Current.Download.ShouldBeOfType<DownloadDone>().Size.ShouldBe(900);
    }

    [Fact]
    public void ProgressHandledAfterTheItemCompleted_KeepsItDone()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Build();
        _h.StartDownload(item, streamSeconds: 100);
        _time.Advance(TimeSpan.FromSeconds(3));
        _h.FinishDownload();
        _h.CompleteDownload(item);

        // Act
        _sut.OnDownloadProgress();

        // Assert
        _sut.Current.Download.ShouldBeOfType<DownloadDone>();
    }

    [Fact]
    public void ImportFailureWhileFinishing_ShowsTheFailure()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Build();
        _h.StartDownload(item, streamSeconds: 100);
        _time.Advance(TimeSpan.FromSeconds(3));
        ActivityRunId run = _sut.Current.Download!.RunId;
        _h.FinishDownload();
        _downloads.CompleteDownload();
        _sut.OnDownloadProgress();

        // Act
        _h.FailDownload(item, "Sonarr import failed");

        // Assert
        _sut.Current.Download.ShouldBeOfType<DownloadFailed>().RunId.ShouldBe(run);
    }

    [Fact]
    public void NextDownload_AfterAnImportFailureWhileFinishing_StartsRunning()
    {
        // Arrange: the importer fails the item without telling the notifier, so its finishing flag stays set.
        DownloadQueueItem failed = new DownloadQueueItemBuilder().Build();
        _h.StartDownload(failed, streamSeconds: 100);
        _time.Advance(TimeSpan.FromSeconds(3));
        _h.FinishDownload();
        _downloads.CompleteDownload();
        _sut.OnDownloadProgress();
        _h.FailDownload(failed, "Sonarr import failed");

        // Act
        _h.StartDownload(new DownloadQueueItemBuilder().Build(), streamSeconds: 100);
        _time.Advance(TimeSpan.FromSeconds(2));

        // Assert
        _sut.Current.Download.ShouldBeOfType<DownloadRunning>();
    }

    [Fact]
    public void ProgressOfAFinishedDownload_HandledAfterTheNextOneStarted_IsClearedByItsStart()
    {
        // Arrange: the previous download's last progress event trails the next item's start.
        DownloadQueueItem previous = new DownloadQueueItemBuilder().Build();
        _h.StartDownload(previous, streamSeconds: 100);
        _h.FinishDownload();
        _h.CompleteDownload(previous);
        DownloadQueueItem next = new DownloadQueueItemBuilder().Build();
        _sut.OnDownloadStarted(next);
        _sut.OnDownloadProgress();

        // Act
        _downloads.StartDownload("Show", "Episode", null, "Show Episode", 100);
        _sut.OnDownloadProgress();
        _time.Advance(TimeSpan.FromSeconds(2));

        // Assert
        _sut.Current.Download.ShouldBeOfType<DownloadRunning>();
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
        _sut.OnQueueChanged();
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
        _h.StartDownload(new DownloadQueueItemBuilder().WithEpisode(episode).Build(), streamSeconds: null);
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
        _h.Downloads.StartDownload(program.Name, episode.Title, null, episode.DownloadName, streamSeconds: null);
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
        _h.StartDownload(item, streamSeconds: 100);
        _time.Advance(TimeSpan.FromSeconds(2));

        // Act
        _sut.OnDownloadDiscarded(item);

        // Assert
        _sut.Current.Download.ShouldBeNull();
    }

    [Fact]
    public async Task UserRefresh_ShowsRunningAtOnceWhileCheckingRuv()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: true, "a", "b");

        // Act
        await _h.RefreshAsync(1);

        // Assert
        RefreshRunningOne running = _broadcaster.Changes[^1].Snapshot.Refresh.ShouldBeOfType<RefreshRunningOne>();
        running.Program.ShouldBe(new RefreshOfOne(1, "Kraftaflan"));
        running.Step.ShouldBe(RefreshStep.Ruv);
        running.RunId.Value.ShouldStartWith("refresh-");
    }

    [Fact]
    public async Task UserRefresh_ChecksTvdbOnceTheRuvSyncIsDone()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: true, "a", "b");
        await _h.RefreshAsync(1);

        // Act
        _h.CompleteSync(1);

        // Assert
        _sut.Current.Refresh.ShouldBeOfType<RefreshRunningOne>().Step.ShouldBe(RefreshStep.Tvdb);
    }

    [Fact]
    public async Task RefreshRequestedByAJob_ShowsNoRefresh()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: true, "a", "b");

        // Act
        await _h.RefreshAsync(1, userRequested: false);

        // Assert
        _sut.Current.Refresh.ShouldBeNull();
        _sync.Items.ShouldHaveSingleItem();
    }

    [Fact]
    public void PriorityEnqueueOutsideARefresh_ShowsNoRefresh()
    {
        // Act
        _sync.PriorityEnqueue(1, "Kraftaflan");
        _sut.OnQueueChanged();
        _time.Advance(TimeSpan.FromSeconds(5));

        // Assert
        _broadcaster.Changes.ShouldAllBe(c => c.Snapshot.Refresh == null);
    }

    [Fact]
    public async Task RefreshEnds_OnlyOnceTheProgramIsInNoQueue()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: true, "a", "b");
        await _h.RefreshAsync(1);
        _h.CompleteSync(1);

        // Act
        _h.CompleteEpisodeLookup(1);

        // Assert
        RefreshDone done = await ActivityHarness.WaitForAsync(() => _sut.Current.Refresh as RefreshDone);
        done.Target.ShouldBe(new RefreshOfOne(1, "Kraftaflan"));
        done.Changes.ShouldBe(RefreshChanges.None);
    }

    [Fact]
    public async Task EpisodeLookupQueuedByTheRefreshItself_KeepsTheRunGoing()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: false, "a", "b");
        await _h.RefreshAsync(1);
        _h.CompleteSync(1);

        // Act: a series match queues the episode lookup before the series lookup completes.
        _h.EpisodeLookups.Enqueue(1, "Kraftaflan");
        _h.CompleteSeriesLookup(1);

        // Assert
        _sut.Current.Refresh.ShouldBeOfType<RefreshRunningOne>().Step.ShouldBe(RefreshStep.Tvdb);
        _h.CompleteEpisodeLookup(1);
        (await ActivityHarness.WaitForAsync(() => _sut.Current.Refresh as RefreshDone)).Target.ProgramCount.ShouldBe(1);
    }

    [Fact]
    public async Task SingleEpisodeProgram_EndsAfterTheRuvSync()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Bíómynd", matched: false, "a");
        await _h.RefreshAsync(1);

        // Act
        _h.CompleteSync(1);

        // Assert
        (await ActivityHarness.WaitForAsync(() => _sut.Current.Refresh as RefreshDone)).Target.ProgramCount.ShouldBe(1);
    }

    [Fact]
    public async Task OverlappingRefreshes_FormOneRunCountingDonePrograms()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: false, "a");
        await _h.SeedProgramAsync(2, "Landinn", matched: false, "b");
        await _h.RefreshAsync(1);
        await _h.RefreshAsync(2);

        // Act
        _h.CompleteSync(1);

        // Assert
        RefreshRunningSeveral running = _sut.Current.Refresh.ShouldBeOfType<RefreshRunningSeveral>();
        running.DoneCount.ShouldBe(1);
        running.TotalCount.ShouldBe(2);
    }

    [Fact]
    public async Task RefreshingAProgramAlreadyInTheRun_AddsNothing()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: false, "a");
        await _h.RefreshAsync(1);
        _sync.TryLeaseNext();
        _sync.MarkProcessing(1);

        // Act
        await _h.RefreshAsync(1);
        _h.CompleteSync(1);

        // Assert: the follow-up pass keeps the program queued, and the run still has one program.
        _sut.Current.Refresh.ShouldBeOfType<RefreshRunningOne>();
        _h.CompleteSync(1);
        RefreshDone done = await ActivityHarness.WaitForAsync(() => _sut.Current.Refresh as RefreshDone);
        done.Target.ShouldBe(new RefreshOfOne(1, "Kraftaflan"));
    }

    [Fact]
    public async Task FinishedRefresh_CountsEachKindOfChange()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: false, "kept", "linked", "cleared", "gone");
        await _h.ChangeProgramAsync(1, p =>
        {
            p.Episodes.Single(e => e.RuvId == "cleared").Match(501, 1, 1, SonarrEpisodeStatuses.Unavailable, MatchOrigin.Automatic);
        });
        await _h.RefreshAsync(1);

        // Act
        await _h.ChangeProgramAsync(1, p =>
        {
            p.MatchTvdb(new TvdbSeriesBuilder().WithId(10).Build());
            p.RemoveEpisode(p.Episodes.Single(e => e.RuvId == "gone"));
            p.TryAddEpisode("new", new Uri("http://ruv.is/new"), "Þáttur nýr", string.Empty, DateTime.UtcNow, TimeSpan.FromMinutes(30));
            p.Episodes.Single(e => e.RuvId == "linked").Match(502, 1, 2, SonarrEpisodeStatuses.Unavailable, MatchOrigin.Automatic);
            p.Episodes.Single(e => e.RuvId == "cleared").Unmatch();
        });
        _h.CompleteSync(1);
        _h.CompleteSeriesLookup(1);

        // Assert
        RefreshDone done = await ActivityHarness.WaitForAsync(() => _sut.Current.Refresh as RefreshDone);
        done.Changes.ShouldBe(new RefreshChanges(SeriesFound: 1, NewEpisodes: 1, NewMatches: 1, MatchesCleared: 1, EpisodesRemoved: 1));
    }

    [Fact]
    public async Task FinishedRefreshOfSeveralPrograms_SumsTheirChanges()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: false, "a");
        await _h.SeedProgramAsync(2, "Landinn", matched: false, "b");
        await _h.RefreshAsync(1);
        await _h.RefreshAsync(2);

        // Act
        foreach (int ruvId in new[] { 1, 2 })
        {
            await _h.ChangeProgramAsync(ruvId, p =>
                p.TryAddEpisode($"new-{ruvId}", new Uri("http://ruv.is/new"), "Þáttur nýr", string.Empty, DateTime.UtcNow, TimeSpan.FromMinutes(30)));
        }

        _h.CompleteSync(1);
        _h.CompleteSync(2);

        // Assert
        RefreshDone done = await ActivityHarness.WaitForAsync(() => _sut.Current.Refresh as RefreshDone);
        done.Target.ShouldBe(new RefreshOfSeveral(2));
        done.Changes!.Value.NewEpisodes.ShouldBe(2);
    }

    [Fact]
    public async Task ProgramDeletedByTheRefresh_IsNoLongerOnRuv()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: false, "a");
        await _h.RefreshAsync(1);

        // Act
        await _h.ChangeAsync(db => db.Set<RuvProgram>().Remove(db.Set<RuvProgram>().Single(p => p.RuvId == 1)));
        _h.CompleteSync(1);

        // Assert
        RefreshGone gone = await ActivityHarness.WaitForAsync(() => _sut.Current.Refresh as RefreshGone);
        gone.Name.ShouldBe("Kraftaflan");
    }

    [Fact]
    public async Task FailedReadBeforeTheRefresh_StillRunsItAndShowsNoCounts()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: false, "a");
        _h.Database.Failing = true;

        // Act
        await _h.RefreshAsync(1);
        _h.Database.Failing = false;
        _sync.Items.ShouldHaveSingleItem();
        _h.CompleteSync(1);

        // Assert
        RefreshDone done = await ActivityHarness.WaitForAsync(() => _sut.Current.Refresh as RefreshDone);
        done.Changes.ShouldBeNull();
    }

    [Fact]
    public async Task FailedReadAfterTheRefresh_ShowsNoCounts()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: false, "a");
        await _h.RefreshAsync(1);

        // Act
        _h.Database.Failing = true;
        _h.CompleteSync(1);

        // Assert
        RefreshDone done = await ActivityHarness.WaitForAsync(() => _sut.Current.Refresh as RefreshDone);
        done.Changes.ShouldBeNull();
    }

    [Fact]
    public async Task FinishedRefresh_ShowsDoneForTheDoneWindow()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: false, "a");
        await _h.RefreshAsync(1);
        _h.CompleteSync(1);
        (await ActivityHarness.WaitForAsync(() => _sut.Current.Refresh as RefreshDone)).Target.ProgramCount.ShouldBe(1);

        // Act
        _time.Advance(ActivityMonitor.DoneWindow);

        // Assert
        _sut.Current.Refresh.ShouldBeNull();
    }

    [Fact]
    public async Task FailedStep_ShowsAFailureThatStaysAfterTheDoneWindow()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: true, "a", "b");
        await _h.RefreshAsync(1);
        _h.CompleteSync(1);

        // Act
        _h.RefreshFailures.Record(1, RefreshStep.Tvdb);
        _h.CompleteEpisodeLookup(1);

        // Assert
        RefreshFailed failed = await ActivityHarness.WaitForAsync(() => _sut.Current.Refresh as RefreshFailed);
        failed.FailedCount.ShouldBe(1);
        failed.FailedSteps.ShouldBe(new RefreshStepFailures(Ruv: false, Tvdb: true));
        failed.Changes.ShouldBe(RefreshChanges.None);
        _time.Advance(TimeSpan.FromMinutes(5));
        _sut.Current.Refresh.ShouldBeOfType<RefreshFailed>();
    }

    [Fact]
    public async Task FailureOfAnotherProgram_IsNotPartOfTheRun()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: false, "a");
        await _h.RefreshAsync(1);

        // Act
        _h.RefreshFailures.Record(2, RefreshStep.Ruv);
        _h.CompleteSync(1);

        // Assert
        (await ActivityHarness.WaitForAsync(() => _sut.Current.Refresh as RefreshDone)).Target.ProgramCount.ShouldBe(1);
    }

    [Fact]
    public async Task NextRefresh_ReplacesAFailure()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: false, "a");
        await _h.RefreshAsync(1);
        _h.RefreshFailures.Record(1, RefreshStep.Ruv);
        _h.CompleteSync(1);
        RefreshFailed failed = await ActivityHarness.WaitForAsync(() => _sut.Current.Refresh as RefreshFailed);
        _time.Advance(TimeSpan.FromSeconds(30));

        // Act
        await _h.RefreshAsync(1);

        // Assert
        RefreshRunningOne running = _sut.Current.Refresh.ShouldBeOfType<RefreshRunningOne>();
        running.RunId.ShouldNotBe(failed.RunId);
    }

    [Fact]
    public async Task RunningRefresh_KeepsTheTickActive()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: false, "a");
        await _h.RefreshAsync(1);

        // The handler's own queue events reach the monitor on its event loops; let them drain.
        await Task.Delay(200, TestContext.Current.CancellationToken);

        // Act: the queue empties without a queue event reaching the monitor.
        _sync.MarkComplete(1);
        _sut.Current.Refresh.ShouldBeOfType<RefreshRunningOne>();
        _time.Advance(TimeSpan.FromSeconds(1));

        // Assert
        (await ActivityHarness.WaitForAsync(() => _sut.Current.Refresh as RefreshDone)).Target.ProgramCount.ShouldBe(1);
    }

    [Fact]
    public async Task RefreshChanges_AreStillThrottledToOneBroadcastPerSecond()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: true, "a", "b");
        await _h.RefreshAsync(1);
        int before = _broadcaster.Changes.Count;

        // Act
        _time.Advance(TimeSpan.FromMilliseconds(100));
        _h.CompleteSync(1);

        // Assert
        _broadcaster.Changes.Count.ShouldBe(before);
        _time.Advance(TimeSpan.FromMilliseconds(900));
        _broadcaster.Changes[^1].Snapshot.Refresh.ShouldBeOfType<RefreshRunningOne>().Step.ShouldBe(RefreshStep.Tvdb);
    }

    [Fact]
    public async Task RefreshAndEpisodeSync_ShowSideBySide()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: false, "a");
        _h.EnqueueSync(5, 6);
        _time.Advance(TimeSpan.FromSeconds(2));

        // Act
        await _h.RefreshAsync(1);

        // Assert
        ActivitySnapshot snapshot = _sut.Current;
        snapshot.Sync.ShouldBeOfType<SyncRunning>();
        snapshot.Refresh.ShouldBeOfType<RefreshRunningOne>();
    }

    [Fact]
    public async Task RefreshMessagesBroadcastAsDomainEvents_ReachTheMonitor()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: false, "a", "b");
        await _h.RefreshAsync(1);
        _sync.MarkComplete(1);
        _broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());
        await ActivityHarness.WaitForAsync(() => _sut.Current.Refresh is RefreshRunningOne { Step: RefreshStep.Tvdb } ? true : (bool?)null);

        // Act
        _h.SeriesLookups.MarkComplete(1);
        _broadcaster.Publish(new QueueChangedEvent<TvdbSeriesLookupQueueItemSummary>());

        // Assert
        (await ActivityHarness.WaitForAsync(() => _sut.Current.Refresh as RefreshDone)).Target.ProgramCount.ShouldBe(1);
    }

    [Fact]
    public async Task UserRefresh_ListsTheProgramAsRefreshing_UntilItsTvdbLookupIsDone()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: true, "a", "b");
        await _h.RefreshAsync(1);

        // Act
        _h.CompleteSync(1);

        // Assert
        _sut.Current.Refreshing.Contains(1).ShouldBeTrue();
        _h.CompleteEpisodeLookup(1);
        _sut.Current.Refreshing.Contains(1).ShouldBeFalse();
    }

    [Fact]
    public async Task SeriesMatchDuringTheRefresh_KeepsTheProgramRefreshingUntilItsEpisodeLookupIsDone()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: false, "a", "b");
        await _h.RefreshAsync(1);
        _h.CompleteSync(1);

        // Act: the series match queues the episode lookup before the series lookup completes.
        _h.EpisodeLookups.Enqueue(1, "Kraftaflan");
        _h.CompleteSeriesLookup(1);

        // Assert
        _sut.Current.Refreshing.Contains(1).ShouldBeTrue();
        _h.CompleteEpisodeLookup(1);
        _sut.Current.Refreshing.Contains(1).ShouldBeFalse();
    }

    [Fact]
    public async Task RefreshOfSeveralPrograms_ListsOnlyTheUnfinishedOnes()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: false, "a");
        await _h.SeedProgramAsync(2, "Landinn", matched: false, "b");
        await _h.RefreshAsync(1);
        await _h.RefreshAsync(2);

        // Act
        _h.CompleteSync(1);

        // Assert
        _sut.Current.Refreshing.Contains(1).ShouldBeFalse();
        _sut.Current.Refreshing.Contains(2).ShouldBeTrue();
    }

    [Fact]
    public async Task RefreshRequestedByAJob_ListsNoRefreshingProgram()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: true, "a", "b");

        // Act
        await _h.RefreshAsync(1, userRequested: false);

        // Assert
        _sut.Current.Refreshing.ShouldBe(RefreshingPrograms.None);
    }

    [Fact]
    public async Task UserRefresh_WhileSettingsAreNotReady_ListsNoRefreshingProgram()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: true, "a", "b");
        _h.Settings.Current.Returns(RuvarrSettings.Empty);

        // Act
        await _h.RefreshAsync(1);

        // Assert
        _sut.Current.Refreshing.ShouldBe(RefreshingPrograms.None);
    }

    [Fact]
    public async Task RunningRefresh_WithNothingChanged_PublishesNoFurtherSnapshotOnTicks()
    {
        // Arrange
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: true, "a", "b");
        await _h.SeedProgramAsync(2, "Landinn", matched: true, "c", "d");
        await _h.RefreshAsync(1);
        await _h.RefreshAsync(2);
        _time.Advance(TimeSpan.FromSeconds(2));
        int before = _broadcaster.Changes.Count;

        // Act
        _time.Advance(TimeSpan.FromSeconds(3));

        // Assert
        _broadcaster.Changes.Count.ShouldBe(before);
    }
}
