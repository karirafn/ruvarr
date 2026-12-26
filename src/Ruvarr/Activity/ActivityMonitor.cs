using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Dashboard;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
using Ruvarr.Downloads.Notifiers;
using Ruvarr.Jobs;
using Ruvarr.Jobs.Monitoring;
using Ruvarr.LibraryCheck;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;

namespace Ruvarr.Activity;

// The single source of "what is running now" for the UI (ADR 0017). Notifiers publish on every
// ffmpeg tick; this folds them into a snapshot and broadcasts ActivityChangedEvent at most once
// per ThrottleInterval, so circuits never see raw progress traffic.
internal sealed class ActivityMonitor(
    IDomainEventBroadcaster broadcaster,
    DownloadProgressNotifier downloadNotifier,
    ProgramRefreshNotifier syncNotifier,
    JobOutcomeNotifier jobOutcomes,
    ISettingsStore settingsStore,
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<ActivityMonitor> logger) : IHostedService, IAsyncDisposable
{
    internal static readonly TimeSpan ThrottleInterval = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan VisibleAfter = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan DoneWindow = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ActiveTick = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan IdleTick = TimeSpan.FromSeconds(60);

    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly List<Task> _loops = [];
    private CancellationToken _stoppingToken;

    private DownloadRun? _download;
    private SyncRun? _sync;
    private LibraryCheckState _libraryCheck = LibraryCheckState.NotRun;
    private DateTimeOffset? _libraryCheckEndedAt;

    private ActivitySnapshot _published = ActivitySnapshot.Idle;
    private DateTimeOffset? _lastPublishedAt;
    private bool _flushPending;
    private ITimer? _flushTimer;
    private ITimer? _tickTimer;
    private TimeSpan _tickPeriod;

    public ActivitySnapshot Current
    {
        get
        {
            lock (_lock)
            {
                return BuildSnapshot(timeProvider.GetUtcNow());
            }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _flushTimer = timeProvider.CreateTimer(_ => Flush(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _tickPeriod = IdleTick;
            _tickTimer = timeProvider.CreateTimer(_ => Refresh(), null, _tickPeriod, _tickPeriod);
        }

        CancellationToken token = _stopping.Token;
        _stoppingToken = token;
        _loops.Add(WatchAsync(broadcaster.Subscribe<DownloadStartedEvent>(token), e => OnDownloadStarted(e.Item), token));
        _loops.Add(WatchAsync(broadcaster.Subscribe<DownloadProgressUpdatedEvent>(token), _ => OnDownloadProgress(), token));
        _loops.Add(WatchAsync(broadcaster.Subscribe<DownloadCompletedEvent>(token), e => OnDownloadCompleted(e.Item), token));
        _loops.Add(WatchAsync(broadcaster.Subscribe<DownloadFailedEvent>(token), e => OnDownloadFailed(e.Item), token));
        _loops.Add(WatchAsync(broadcaster.Subscribe<DownloadDiscardedEvent>(token), e => OnDownloadDiscarded(e.Item), token));
        _loops.Add(WatchAsync(broadcaster.Subscribe<DownloadRetryScheduledEvent>(token), _ => Refresh(), token));
        _loops.Add(WatchAsync(broadcaster.Subscribe<QueueChangedEvent<ProgramRefreshQueueItemSummary>>(token), _ => OnSyncQueueChanged(), token));
        _loops.Add(WatchAsync(broadcaster.Subscribe<LibraryCheckChangedEvent>(token), e => OnLibraryCheckChanged(e.State), token));

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync();
        await Task.WhenAll(_loops).WaitAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        _stopping.Dispose();
        if (_flushTimer is not null)
        {
            await _flushTimer.DisposeAsync();
        }

        if (_tickTimer is not null)
        {
            await _tickTimer.DisposeAsync();
        }
    }

    internal void OnDownloadStarted(DownloadQueueItem item)
    {
        lock (_lock)
        {
            string episodeKey = item.Episode.RuvId;

            // The notifier's own progress event can overtake this one; adopt the run it opened.
            if (_download is { Phase: DownloadPhase.Running, EpisodeKey: null })
            {
                _download.EpisodeKey = episodeKey;
            }
            else
            {
                _download = DownloadRun.Start(episodeKey, item.Episode.DownloadName, timeProvider.GetUtcNow());
            }
        }

        MarkDirty();
    }

    internal void OnDownloadProgress()
    {
        lock (_lock)
        {
            // Only a start ends a failure: progress events arrive on their own reader thread and
            // can trail the failure.
            if (downloadNotifier.IsDownloading && _download is not { Phase: DownloadPhase.Failed })
            {
                if (_download is not { Phase: DownloadPhase.Running })
                {
                    _download = DownloadRun.Start(episodeKey: null, downloadNotifier.DownloadName ?? string.Empty, timeProvider.GetUtcNow());
                }

                _download.BytesDownloaded = downloadNotifier.BytesDownloaded;
                _download.TotalSize = downloadNotifier.TotalSize;
                _download.RateBytesPerSecond = downloadNotifier.RateBytesPerSecond;
                _download.EstimatedRemaining = downloadNotifier.EstimatedRemaining;
            }
        }

        MarkDirty();
    }

    internal void OnDownloadCompleted(DownloadQueueItem item)
    {
        lock (_lock)
        {
            if (_download is { Phase: DownloadPhase.Running } run && run.Matches(item.Episode.RuvId))
            {
                run.Phase = DownloadPhase.Done;
                run.EndedAt = timeProvider.GetUtcNow();
            }
        }

        MarkDirty();
    }

    internal void OnDownloadFailed(DownloadQueueItem item)
    {
        lock (_lock)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            string episodeKey = item.Episode.RuvId;

            // A failure ends the run whatever the notifier reports.
            if (_download is null || !_download.Matches(episodeKey))
            {
                _download = DownloadRun.Start(episodeKey, item.Episode.DownloadName, now);
            }

            _download.Phase = DownloadPhase.Failed;
            _download.EndedAt ??= now;
            _download.FailedStatus = item.Status;
            _download.NextRetryAtUtc = item.NextRetryAt;
            _download.RetryCount = item.RetryCount;
        }

        MarkDirty();
    }

    // A discarded download is neither done nor failed: it leaves nothing to show.
    internal void OnDownloadDiscarded(DownloadQueueItem item)
    {
        lock (_lock)
        {
            if (_download is not null && _download.Matches(item.Episode.RuvId))
            {
                _download = null;
            }
        }

        MarkDirty();
    }

    internal void OnLibraryCheckChanged(LibraryCheckState state)
    {
        lock (_lock)
        {
            if (state is LibraryCheckState.Running)
            {
                _libraryCheckEndedAt = null;
            }
            else if (_libraryCheck is LibraryCheckState.Running || state.RunId != _libraryCheck.RunId)
            {
                _libraryCheckEndedAt = timeProvider.GetUtcNow();
            }

            _libraryCheck = state;
        }

        MarkDirty();
    }

    internal void OnSyncQueueChanged()
    {
        SyncRun? finished;
        lock (_lock)
        {
            finished = ReconcileSync(timeProvider.GetUtcNow());
        }

        if (finished is not null)
        {
            _ = CountNewEpisodesAsync(finished);
        }

        MarkDirty();
    }

    // Returns a run that has just finished visibly and now needs its new-episode count.
    private SyncRun? ReconcileSync(DateTimeOffset now)
    {
        DateTimeOffset? batchStartedAt = syncNotifier.BatchStartedAt;
        SyncRun? finished = null;

        if (_sync is { Phase: SyncPhase.Running } running && running.BatchStartedAt != batchStartedAt)
        {
            _sync = null;
            running.EndedAt = now;
            running.ProgramCount = syncNotifier.LastRunTotal ?? running.CompletedCount;
            if (now - running.BatchStartedAt >= VisibleAfter)
            {
                running.Phase = SyncPhase.Counting;
                _sync = running;
                finished = running;
            }
        }

        if (batchStartedAt is not null)
        {
            if (_sync is not { Phase: SyncPhase.Running })
            {
                _sync = new SyncRun(batchStartedAt.Value);
            }

            _sync.CompletedCount = syncNotifier.CompletedCount;
            _sync.TotalCount = syncNotifier.CompletedCount + syncNotifier.Items.Count;
        }

        return finished;
    }

    // Ticks also re-read the sync queue, so a missed queue event cannot leave a run open.
    private void Refresh() => OnSyncQueueChanged();

    private async Task CountNewEpisodesAsync(SyncRun run)
    {
        int count = 0;
        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
            DateTime since = run.BatchStartedAt.UtcDateTime;
            count = await dbContext.Set<RuvEpisode>().CountAsync(x => x.Created >= since, _stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
#pragma warning disable CA1031 // A failed count only loses the confirmation toast; the sync itself succeeded.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            logger.LogWarning(ex, "Counting new episodes for the finished episode sync failed");
        }

        lock (_lock)
        {
            if (!ReferenceEquals(_sync, run))
            {
                return;
            }

            if (count == 0)
            {
                _sync = null;
            }
            else
            {
                run.NewEpisodeCount = count;
                run.Phase = SyncPhase.Done;
                run.EndedAt = timeProvider.GetUtcNow();
            }
        }

        MarkDirty();
    }

    private void MarkDirty()
    {
        lock (_lock)
        {
            if (_flushPending)
            {
                return;
            }

            DateTimeOffset now = timeProvider.GetUtcNow();
            if (_lastPublishedAt is { } last && now - last < ThrottleInterval)
            {
                _flushPending = true;
                _flushTimer?.Change(last + ThrottleInterval - now, Timeout.InfiniteTimeSpan);
                return;
            }

            PublishIfChanged(now);
        }
    }

    private void Flush()
    {
        lock (_lock)
        {
            _flushPending = false;
            PublishIfChanged(timeProvider.GetUtcNow());
        }
    }

    private void PublishIfChanged(DateTimeOffset now)
    {
        ExpireFinishedRuns(now);
        AdjustTick(now);

        ActivitySnapshot snapshot = BuildSnapshot(now);
        if (snapshot == _published)
        {
            return;
        }

        _published = snapshot;
        _lastPublishedAt = now;
        broadcaster.Publish(new ActivityChangedEvent(snapshot));
    }

    // A finished download run is kept after its done window: a Sonarr import failing later turns
    // that same run into a failure.
    private void ExpireFinishedRuns(DateTimeOffset now)
    {
        if (_sync is { Phase: SyncPhase.Done, EndedAt: { } syncEnded } && now - syncEnded >= DoneWindow)
        {
            _sync = null;
        }
    }

    private void AdjustTick(DateTimeOffset now)
    {
        bool active = _download is { Phase: DownloadPhase.Running }
            || (_download is { Phase: DownloadPhase.Done, EndedAt: { } downloadEnded } && now - downloadEnded < DoneWindow)
            || _sync is not null
            || _libraryCheck is LibraryCheckState.Running
            || (_libraryCheck is LibraryCheckState.Finished && now - _libraryCheckEndedAt < DoneWindow);
        TimeSpan period = active ? ActiveTick : IdleTick;
        if (_tickTimer is null || period == _tickPeriod)
        {
            return;
        }

        _tickPeriod = period;
        _tickTimer.Change(period, period);
    }

    private ActivitySnapshot BuildSnapshot(DateTimeOffset now)
    {
        if (!settingsStore.Current.IsReady)
        {
            return ActivitySnapshot.Idle;
        }

        return new ActivitySnapshot(BuildDownload(now), BuildSync(now), BuildLibraryCheck(now));
    }

    private DownloadActivity? BuildDownload(DateTimeOffset now)
    {
        DownloadRun? run = _download;
        return run?.Phase switch
        {
            DownloadPhase.Running when now - run.StartedAt >= VisibleAfter => new DownloadRunning(
                run.RunId, run.Title, run.BytesDownloaded, run.TotalSize,
                run.RateBytesPerSecond, run.EstimatedRemaining),
            DownloadPhase.Done when run.EndedAt - run.StartedAt >= VisibleAfter && now - run.EndedAt < DoneWindow => new DownloadDone(
                run.RunId, run.Title, run.BytesDownloaded, run.EndedAt!.Value - run.StartedAt),
            DownloadPhase.Failed => new DownloadFailed(
                run.RunId, run.Title, run.FailedStatus, run.NextRetryAtUtc, run.RetryCount),
            _ => null,
        };
    }

    // A failing or stalled sync takes the one sync slot, so a run in progress shows only once the
    // fault clears; hiding the fault toast hides that slot until then.
    private SyncActivity? BuildSync(DateTimeOffset now)
    {
        JobOutcome? syncOutcome = jobOutcomes.GetOutcome(nameof(RuvEpisodesSyncJob));
        if (syncOutcome is { ConsecutiveFailures: > 0 })
        {
            return new SyncFailing(
                new ActivityRunId($"sync-failing-{syncOutcome.LastSuccessAt?.UtcTicks ?? 0}"),
                syncOutcome.ConsecutiveFailures);
        }

        DateTimeOffset? lastCompletedAt = syncNotifier.LastCompletedAt;
        EpisodeSyncStall? stall = EpisodeSyncStall.Compute(
            now, lastCompletedAt, syncNotifier.StartedAt, jobOutcomes.GetOutcome(nameof(RuvProgramRefreshJob)));
        if (stall is not null)
        {
            return new SyncStalled(
                new ActivityRunId($"sync-stall-{(lastCompletedAt ?? syncNotifier.StartedAt).UtcTicks}"),
                stall.StalledFor,
                stall.Reason,
                stall.UpstreamRefreshFailureCount);
        }

        SyncRun? run = _sync;
        return run?.Phase switch
        {
            SyncPhase.Running when now - run.BatchStartedAt >= VisibleAfter => new SyncRunning(
                run.RunId, run.CompletedCount, run.TotalCount, run.EstimateRemaining(now)),
            SyncPhase.Done when now - run.EndedAt < DoneWindow => new SyncDone(
                run.RunId, run.ProgramCount, run.NewEpisodeCount),
            _ => null,
        };
    }

    // The user starts and stops a check, so a stop needs no toast; a finished check shows for the done window.
    private LibraryCheckActivity? BuildLibraryCheck(DateTimeOffset now)
    {
        ActivityRunId runId = new(_libraryCheck.RunId);
        return _libraryCheck switch
        {
            LibraryCheckState.Running running => new LibraryCheckRunning(runId, running.CheckedCount, running.TotalCount),
            LibraryCheckState.Finished finished when now - _libraryCheckEndedAt < DoneWindow => new LibraryCheckDone(runId, finished.Rows.Count),
            LibraryCheckState.Failed failed => new LibraryCheckFailed(runId, failed.Reason),
            _ => null,
        };
    }

    private Task WatchAsync<TEvent>(IAsyncEnumerable<TEvent> events, Action<TEvent> handle, CancellationToken cancellationToken)
        where TEvent : class =>
        events.HandleEachAsync(
            e =>
            {
                handle(e);
                return Task.CompletedTask;
            },
            logger,
            cancellationToken);

    private enum DownloadPhase
    {
        Running,
        Done,
        Failed,
    }

    private enum SyncPhase
    {
        Running,
        Counting,
        Done,
    }

    private sealed class DownloadRun
    {
        private DownloadRun(ActivityRunId runId, string? episodeKey, string title, DateTimeOffset startedAt)
        {
            RunId = runId;
            EpisodeKey = episodeKey;
            Title = title;
            StartedAt = startedAt;
        }

        public ActivityRunId RunId { get; }

        public string? EpisodeKey { get; set; }

        public string Title { get; }

        public DateTimeOffset StartedAt { get; }

        public DownloadPhase Phase { get; set; } = DownloadPhase.Running;

        public DateTimeOffset? EndedAt { get; set; }

        public long BytesDownloaded { get; set; }

        public long? TotalSize { get; set; }

        public double? RateBytesPerSecond { get; set; }

        public TimeSpan? EstimatedRemaining { get; set; }

        public DownloadQueueStatus FailedStatus { get; set; }

        public DateTime? NextRetryAtUtc { get; set; }

        public int RetryCount { get; set; }

        public static DownloadRun Start(string? episodeKey, string title, DateTimeOffset now) =>
            new(new ActivityRunId($"download-{Guid.NewGuid():N}"), episodeKey, title, now);

        public bool Matches(string episodeKey) => EpisodeKey is null || EpisodeKey == episodeKey;
    }

    private sealed class SyncRun(DateTimeOffset batchStartedAt)
    {
        public ActivityRunId RunId { get; } = new($"sync-{batchStartedAt.UtcTicks}");

        public DateTimeOffset BatchStartedAt { get; } = batchStartedAt;

        public SyncPhase Phase { get; set; } = SyncPhase.Running;

        public int CompletedCount { get; set; }

        public int TotalCount { get; set; }

        public int ProgramCount { get; set; }

        public int NewEpisodeCount { get; set; }

        public DateTimeOffset? EndedAt { get; set; }

        public TimeSpan? EstimateRemaining(DateTimeOffset now)
        {
            if (CompletedCount == 0)
            {
                return null;
            }

            return (now - BatchStartedAt) / CompletedCount * (TotalCount - CompletedCount);
        }
    }
}
