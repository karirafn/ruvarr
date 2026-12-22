using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Activity;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Notifiers;
using Ruvarr.Jobs.Monitoring;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;
using Ruvarr.Testing.Time;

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

        Monitor = new ActivityMonitor(
            Broadcaster,
            Downloads,
            Sync,
            JobOutcomes,
            Settings,
            _services.GetRequiredService<IServiceScopeFactory>(),
            Time,
            NullLogger<ActivityMonitor>.Instance);
        Monitor.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    public ManualTimeProvider Time { get; }

    public RecordingBroadcaster Broadcaster { get; }

    public DownloadProgressNotifier Downloads { get; }

    public ProgramRefreshNotifier Sync { get; }

    public JobOutcomeNotifier JobOutcomes { get; }

    public ISettingsStore Settings { get; } = Substitute.For<ISettingsStore>();

    public ActivityMonitor Monitor { get; }

    public void StartDownload(DownloadQueueItem item, long? totalSize)
    {
        Monitor.OnDownloadStarted(item);
        Downloads.StartDownload(item.Episode.Program.Name, item.Episode.Title, item.Episode.SeasonEpisodeLabel, item.Episode.DownloadName, totalSize);
        Monitor.OnDownloadProgress();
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

        Monitor.OnSyncQueueChanged();
    }

    public void CompleteSync(int ruvId)
    {
        Sync.MarkComplete(ruvId);
        Monitor.OnSyncQueueChanged();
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
