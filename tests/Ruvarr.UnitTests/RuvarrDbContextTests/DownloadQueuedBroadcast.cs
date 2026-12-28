using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
using Ruvarr.Programs.Domain;

using Shouldly;

namespace Ruvarr.UnitTests.RuvarrDbContextTests;

public sealed class DownloadQueuedBroadcast : IAsyncDisposable
{
    private readonly RecordingBroadcaster _broadcaster = new();
    private readonly ServiceProvider _provider;
    private readonly AsyncServiceScope _scope;

    public DownloadQueuedBroadcast()
    {
        ServiceCollection services = new();
        services.AddDbContext<RuvarrDbContext>(options =>
            options.UseSqlite($"Data Source={Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db")}")
                   .UseSnakeCaseNamingConvention());
        services.AddSingleton<IDomainEventBroadcaster>(_broadcaster);
        services.AddDownloads();
        _provider = services.BuildServiceProvider();
        _scope = _provider.CreateAsyncScope();
    }

    private RuvarrDbContext DbContext => _scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();

    [Fact]
    public async Task BroadcastsDownloadQueuedEvent_WhenAnItemCreatedDirectlyIsSaved()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RuvEpisode episode = await SeedEpisodeAsync(cancellationToken);
        DownloadQueueItem item = DownloadQueueItem.Create(episode);
        DbContext.Set<DownloadQueueItem>().Add(item);

        // Act
        await DbContext.SaveChangesAsync(cancellationToken);

        // Assert
        _broadcaster.Published.OfType<DownloadQueuedEvent>().ShouldHaveSingleItem().Item.ShouldBeSameAs(item);
    }

    [Fact]
    public async Task BroadcastsDownloadQueuedEvent_WhenAnEventHandlerCreatesTheItem()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RuvEpisode episode = await SeedEpisodeAsync(cancellationToken);
        episode.RequestDownload();

        // Act
        await DbContext.SaveChangesAsync(cancellationToken);

        // Assert
        DownloadQueueItem queued = await DbContext.Set<DownloadQueueItem>().SingleAsync(cancellationToken);
        _broadcaster.Published.OfType<DownloadQueuedEvent>().ShouldHaveSingleItem().Item.ShouldBeSameAs(queued);
    }

    private async Task<RuvEpisode> SeedEpisodeAsync(CancellationToken cancellationToken)
    {
        await DbContext.Database.EnsureCreatedAsync(cancellationToken);
        RuvProgram program = RuvProgram.Create(1, "RÚV1", "Test", null, multipleEpisodes: true);
        program.TryAddEpisode("EP001", new Uri("https://example.com/ep.mp4"), "Episode", "Description", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        DbContext.Set<RuvProgram>().Add(program);
        await DbContext.SaveChangesAsync(cancellationToken);
        return program.Episodes[0];
    }

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _provider.DisposeAsync();
    }

    private sealed class RecordingBroadcaster : IDomainEventBroadcaster
    {
        private readonly Lock _lock = new();
        private readonly List<object> _published = [];

        public IReadOnlyList<object> Published
        {
            get
            {
                lock (_lock)
                {
                    return [.. _published];
                }
            }
        }

        public void Publish<TEvent>(TEvent @event) where TEvent : class
        {
            lock (_lock)
            {
                _published.Add(@event);
            }
        }

        public IAsyncEnumerable<TEvent> Subscribe<TEvent>(CancellationToken cancellationToken) where TEvent : class =>
            throw new NotSupportedException();
    }
}
