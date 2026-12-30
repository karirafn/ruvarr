using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Activity;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Notifiers;
using Ruvarr.Jobs.Monitoring;
using Ruvarr.ProgramRefreshQueue;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Events;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;
using Ruvarr.Testing.Time;
using Ruvarr.TvdbEpisodeLookup.Notifiers;
using Ruvarr.TvdbSeriesLookup.Notifiers;

namespace Ruvarr.UnitTests.Activity;

// A started ActivityMonitor wired to real notifiers, an in-memory database and a manual clock.
internal sealed class ActivityHarness : IAsyncDisposable
{
    private readonly ServiceProvider _services;

    public ActivityHarness()
    {
        // Episodes stamp Created from the wall clock, so the manual clock starts just behind it.
        Time = new ManualTimeProvider(DateTimeOffset.UtcNow.AddMinutes(-5));
        Broadcaster = new RecordingBroadcaster(Time);
        Downloads = new DownloadProgressNotifier(Broadcaster, Time);
        Sync = new ProgramRefreshNotifier(Time);
        JobOutcomes = new JobOutcomeNotifier(Time);
        Settings.Current.Returns(new RuvarrSettings(
            SonarrBaseAddress: "http://localhost",
            SonarrApiKey: "key",
            TvdbApiKey: "key",
            TmdbApiKey: "key"));

        string databaseName = Guid.NewGuid().ToString();
        _services = new ServiceCollection()
            .AddDbContext<RuvarrDbContext>(o => o.UseInMemoryDatabase(databaseName))
            .BuildServiceProvider();
        Database = new SwitchableScopeFactory(_services.GetRequiredService<IServiceScopeFactory>());

        Monitor = new ActivityMonitor(
            Broadcaster,
            Downloads,
            Sync,
            SeriesLookups,
            EpisodeLookups,
            RefreshFailures,
            JobOutcomes,
            Settings,
            Database,
            Time,
            NullLogger<ActivityMonitor>.Instance);
        Monitor.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    public ManualTimeProvider Time { get; }

    public RecordingBroadcaster Broadcaster { get; }

    public DownloadProgressNotifier Downloads { get; }

    public ProgramRefreshNotifier Sync { get; }

    public JobOutcomeNotifier JobOutcomes { get; }

    public TvdbSeriesLookupNotifier SeriesLookups { get; } = new();

    public TvdbEpisodeLookupNotifier EpisodeLookups { get; } = new();

    public ProgramRefreshFailures RefreshFailures { get; } = new();

    public SwitchableScopeFactory Database { get; }

    public ISettingsStore Settings { get; } = Substitute.For<ISettingsStore>();

    public ActivityMonitor Monitor { get; }

    public void StartDownload(DownloadQueueItem item, double? streamSeconds)
    {
        Monitor.OnDownloadStarted(item);
        Downloads.StartDownload(item.Episode.Program.Name, item.Episode.Title, item.Episode.SeasonEpisodeLabel, item.Episode.DownloadName, streamSeconds);
        Monitor.OnDownloadProgress();
    }

    public void FinishDownload()
    {
        Downloads.FinishDownload();
        Monitor.OnDownloadProgress();
    }

    // The processor reuses a whole completed file: the item starts, then goes straight to the import.
    public void StartReusedDownload(DownloadQueueItem item)
    {
        Monitor.OnDownloadStarted(item);
        FinishDownload();
    }

    public void CompleteDownload(DownloadQueueItem item)
    {
        item.MarkDownloaded();
        Downloads.CompleteDownload();
        Monitor.OnDownloadProgress();
        Monitor.OnDownloadCompleted(item);
    }

    public void FailDownload(DownloadQueueItem item, string reason)
    {
        item.MarkFailed(reason);
        Monitor.OnDownloadFailed(item);
    }

    public void EnqueueSync(params int[] ruvIds)
    {
        foreach (int ruvId in ruvIds)
        {
            Sync.Enqueue(ruvId, $"Program {ruvId}");
        }

        Monitor.OnQueueChanged();
    }

    public void CompleteSync(int ruvId)
    {
        Sync.MarkComplete(ruvId);
        Monitor.OnQueueChanged();
    }

    public void CompleteSeriesLookup(int ruvId)
    {
        SeriesLookups.MarkComplete(ruvId);
        Monitor.OnQueueChanged();
    }

    public void CompleteEpisodeLookup(int ruvId)
    {
        EpisodeLookups.MarkComplete(ruvId);
        Monitor.OnQueueChanged();
    }

    // Requests a refresh of a stored program the way RuvarrDbContext dispatches it after a save.
    public async Task RefreshAsync(int ruvId, bool userRequested = true)
    {
        RuvProgram program = await QueryAsync(db => db.Set<RuvProgram>().Include(x => x.Series).SingleAsync(x => x.RuvId == ruvId));
        program.ClearDomainEvents();
        program.RequestRefresh(userRequested);
        ProgramRefreshRequestedEvent @event = program.DomainEvents.OfType<ProgramRefreshRequestedEvent>().Single();
        ProgramRefreshRequestedEventHandler handler = new(
            Sync, SeriesLookups, EpisodeLookups, Broadcaster, Monitor, RefreshFailures, Database,
            NullLogger<ProgramRefreshRequestedEventHandler>.Instance);
        await handler.Handle(@event, TestContext.Current.CancellationToken);
    }

    public async Task<RuvProgram> SeedProgramAsync(int ruvId, string name, bool matched, params string[] episodeIds)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(ruvId).WithName(name).WithMultipleEpisodes(episodeIds.Length > 1).Build();
        if (matched)
        {
            program.MatchTvdb(new TvdbSeriesBuilder().WithId(ruvId * 10).Build());
        }

        foreach (string episodeId in episodeIds)
        {
            program.TryAddEpisode(episodeId, new Uri($"http://ruv.is/{episodeId}"), $"Þáttur {episodeId}", string.Empty, DateTime.UtcNow, TimeSpan.FromMinutes(30));
        }

        await ChangeAsync(db => db.Set<RuvProgram>().Add(program));
        return program;
    }

    public async Task ChangeAsync(Action<RuvarrDbContext> change)
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        change(dbContext);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    public async Task ChangeProgramAsync(int ruvId, Action<RuvProgram> change)
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        RuvProgram program = await dbContext.Set<RuvProgram>()
            .Include(x => x.Series)
            .Include(x => x.Episodes).ThenInclude(x => x.TvdbEpisodes)
            .SingleAsync(x => x.RuvId == ruvId, TestContext.Current.CancellationToken);
        change(program);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<T> QueryAsync<T>(Func<RuvarrDbContext, Task<T>> query)
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<RuvarrDbContext>());
    }

    public async Task SeedEpisodesAsync(int count)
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

    public static async Task<T> WaitForAsync<T>(Func<T?> probe)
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

    public async ValueTask DisposeAsync()
    {
        await Monitor.StopAsync(CancellationToken.None);
        await Monitor.DisposeAsync();
        await _services.DisposeAsync();
    }

    // The database boundary: while Failing, every scope the monitor or the handler opens throws.
    internal sealed class SwitchableScopeFactory(IServiceScopeFactory inner) : IServiceScopeFactory
    {
        public bool Failing { get; set; }

        public IServiceScope CreateScope() =>
            Failing ? throw new InvalidOperationException("The database is unavailable") : inner.CreateScope();
    }

    internal sealed class RecordingBroadcaster(TimeProvider time) : IDomainEventBroadcaster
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
