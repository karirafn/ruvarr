using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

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
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;
using Ruvarr.Testing.Time;

using Shouldly;

namespace Ruvarr.UnitTests.Activity;

public sealed class ActivityMonitorTests : IAsyncLifetime
{
    // Episodes stamp Created from the wall clock, so the manual clock starts just behind it.
    private readonly ManualTimeProvider _time = new(DateTimeOffset.UtcNow.AddMinutes(-5));
    private readonly RecordingBroadcaster _broadcaster;
    private readonly DownloadProgressNotifier _downloads;
    private readonly ProgramRefreshNotifier _sync;
    private readonly JobOutcomeNotifier _jobOutcomes;
    private readonly ISettingsStore _settings = Substitute.For<ISettingsStore>();
    private readonly ServiceProvider _services;
    private readonly ActivityMonitor _sut;

    public ActivityMonitorTests()
    {
        _broadcaster = new RecordingBroadcaster(_time);
        _downloads = new DownloadProgressNotifier(_broadcaster, _time);
        _sync = new ProgramRefreshNotifier(_time);
        _jobOutcomes = new JobOutcomeNotifier(_time);
        _settings.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://localhost",
            SonarrApiKey: "key",
            TvdbApiKey: "key",
            TmdbApiKey: "key"));

        string databaseName = Guid.NewGuid().ToString();
        _services = new ServiceCollection()
            .AddDbContext<RuvarrDbContext>(o => o.UseInMemoryDatabase(databaseName))
            .BuildServiceProvider();

        _sut = new ActivityMonitor(
            _broadcaster,
            _downloads,
            _sync,
            _jobOutcomes,
            _settings,
            _services.GetRequiredService<IServiceScopeFactory>(),
            _time,
            NullLogger<ActivityMonitor>.Instance);
    }

    public async ValueTask InitializeAsync() => await _sut.StartAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _sut.StopAsync(CancellationToken.None);
        await _sut.DisposeAsync();
        await _services.DisposeAsync();
    }

    [Fact]
    public void BurstOfProgressReports_PublishesAtMostOncePerSecond()
    {
        // Arrange
        StartDownload(new DownloadQueueItemBuilder().Build(), totalSize: 100_000_000);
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
        StartDownload(new DownloadQueueItemBuilder().Build(), totalSize: null);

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
        StartDownload(new DownloadQueueItemBuilder().WithEpisode(episode).Build(), totalSize: 1000);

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
        StartDownload(item, totalSize: null);
        _time.Advance(TimeSpan.FromSeconds(1));

        // Act
        CompleteDownload(item);
        _time.Advance(TimeSpan.FromSeconds(10));

        // Assert
        _broadcaster.Changes.ShouldAllBe(c => c.Snapshot.Download == null);
    }

    [Fact]
    public void DownloadFinishedAfterTwoSeconds_ShowsDoneForFourSeconds()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Build();
        StartDownload(item, totalSize: null);
        _downloads.ReportProgress(new FfmpegProgressData(612_000_000, TimeSpan.FromMinutes(1)));
        _sut.OnDownloadProgress();
        _time.Advance(TimeSpan.FromSeconds(151));

        // Act
        CompleteDownload(item);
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
        StartDownload(first, totalSize: null);
        _time.Advance(TimeSpan.FromSeconds(2));
        ActivityRunId firstRun = _sut.Current.Download!.RunId;
        CompleteDownload(first);
        _time.Advance(TimeSpan.FromSeconds(5));

        // Act
        StartDownload(first, totalSize: null);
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
        StartDownload(item, totalSize: null);
        _time.Advance(TimeSpan.FromSeconds(3));
        ActivityRunId run = _sut.Current.Download!.RunId;
        CompleteDownload(item);
        _time.Advance(TimeSpan.FromSeconds(10));
        item.MarkFailed("Sonarr import failed");

        // Act
        _sut.OnDownloadFailed(item);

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
        StartDownload(item, totalSize: null);
        _time.Advance(TimeSpan.FromSeconds(2));

        // Assert
        DownloadRunning running = _sut.Current.Download.ShouldBeOfType<DownloadRunning>();
        running.RunId.ShouldNotBe(failedRun);
    }

    [Fact]
    public void SyncRunningForTwoSeconds_ShowsProgressAndIsIdentifiedByBatchStart()
    {
        // Arrange
        EnqueueSync(1, 2, 3, 4);
        DateTimeOffset batchStartedAt = _sync.BatchStartedAt!.Value;
        _time.Advance(TimeSpan.FromSeconds(30));

        // Act
        CompleteSync(1);

        // Assert
        SyncRunning running = _sut.Current.Sync.ShouldBeOfType<SyncRunning>();
        running.RunId.ShouldBe(new ActivityRunId($"sync-{batchStartedAt.UtcTicks}"));
        running.CompletedCount.ShouldBe(1);
        running.TotalCount.ShouldBe(4);
        running.EstimatedRemaining.ShouldBe(TimeSpan.FromSeconds(90));
    }

    [Fact]
    public void SyncUnderTwoSeconds_PublishesNothing()
    {
        // Arrange
        EnqueueSync(1);
        _time.Advance(TimeSpan.FromSeconds(1));

        // Act
        CompleteSync(1);
        _time.Advance(TimeSpan.FromSeconds(10));

        // Assert
        _broadcaster.Changes.ShouldAllBe(c => c.Snapshot.Sync == null);
    }

    [Fact]
    public async Task SyncFinishedWithNewEpisodes_ShowsDoneWithTheirCount()
    {
        // Arrange
        await SeedEpisodesAsync(2);
        EnqueueSync(1, 2, 3);
        _time.Advance(TimeSpan.FromSeconds(5));
        CompleteSync(1);
        CompleteSync(2);

        // Act
        CompleteSync(3);

        // Assert
        SyncDone done = await WaitForAsync(() => _sut.Current.Sync as SyncDone);
        done.ProgramCount.ShouldBe(3);
        done.NewEpisodeCount.ShouldBe(2);
    }

    [Fact]
    public async Task SyncFinishedWithNoNewEpisodes_LeavesWithoutConfirmation()
    {
        // Arrange
        EnqueueSync(1);
        _time.Advance(TimeSpan.FromSeconds(5));

        // Act
        CompleteSync(1);

        // Assert
        await WaitForAsync(() => _broadcaster.Changes[^1].Snapshot.Sync is null ? true : (bool?)null);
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
        _settings.Current.Returns(new RuvarrSettings(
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
        DownloadFailed failed = await WaitForAsync(() => _sut.Current.Download as DownloadFailed);
        failed.Status.ShouldBe(DownloadQueueStatus.Exhausted);
    }

    private void StartDownload(DownloadQueueItem item, long? totalSize)
    {
        _sut.OnDownloadStarted(item);
        _downloads.StartDownload(item.Episode.Program.Name, item.Episode.Title, item.Episode.SeasonEpisodeLabel, totalSize);
        _sut.OnDownloadProgress();
    }

    private void CompleteDownload(DownloadQueueItem item)
    {
        item.MarkDownloaded();
        _downloads.CompleteDownload();
        _sut.OnDownloadProgress();
        _sut.OnDownloadCompleted(item);
    }

    private void EnqueueSync(params int[] ruvIds)
    {
        foreach (int ruvId in ruvIds)
        {
            _sync.Enqueue(ruvId, $"Program {ruvId}");
        }

        _sut.OnSyncQueueChanged();
    }

    private void CompleteSync(int ruvId)
    {
        _sync.MarkComplete(ruvId);
        _sut.OnSyncQueueChanged();
    }

    private async Task SeedEpisodesAsync(int count)
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        RuvProgram program = new RuvProgramBuilder().Build();
        for (int i = 0; i < count; i++)
        {
            dbContext.Set<RuvEpisode>().Add(new RuvEpisodeBuilder().WithProgram(program).Build());
        }

        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<T> WaitForAsync<T>(Func<T?> probe)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        while (true)
        {
            if (probe() is { } value)
            {
                return value;
            }

            await Task.Delay(10, timeout.Token);
        }
    }

    private sealed class RecordingBroadcaster(TimeProvider time) : IDomainEventBroadcaster
    {
        private readonly DomainEventBroadcaster _inner = new();
        private readonly Lock _lock = new();
        private readonly List<(DateTimeOffset, ActivitySnapshot)> _changes = [];

        public IReadOnlyList<(DateTimeOffset At, ActivitySnapshot Snapshot)> Changes
        {
            get
            {
                lock (_lock)
                {
                    return [.. _changes];
                }
            }
        }

        public void Publish<TEvent>(TEvent @event) where TEvent : class
        {
            if (@event is ActivityChangedEvent changed)
            {
                lock (_lock)
                {
                    _changes.Add((time.GetUtcNow(), changed.Snapshot));
                }
            }

            _inner.Publish(@event);
        }

        public IAsyncEnumerable<TEvent> Subscribe<TEvent>(CancellationToken cancellationToken) where TEvent : class =>
            _inner.Subscribe<TEvent>(cancellationToken);
    }
}
