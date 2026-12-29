using Microsoft.Extensions.Logging.Abstractions;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Events;
using Ruvarr.TvdbEpisodeLookup.Notifiers;
using Ruvarr.TvdbSeriesLookup.Notifiers;
using Ruvarr.UnitTests.Activity;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.ProgramRefreshRequestedEventHandlerTests;

public sealed class Handle : IAsyncDisposable
{
    private readonly ActivityHarness _h = new();
    private readonly ProgramRefreshNotifier _programRefreshNotifier;
    private readonly TvdbSeriesLookupNotifier _tvdbSeriesLookupNotifier;
    private readonly TvdbEpisodeLookupNotifier _tvdbEpisodeLookupNotifier;
    private readonly ActivityHarness.RecordingBroadcaster _broadcaster;

    public Handle()
    {
        _programRefreshNotifier = _h.Sync;
        _tvdbSeriesLookupNotifier = _h.SeriesLookups;
        _tvdbEpisodeLookupNotifier = _h.EpisodeLookups;
        _broadcaster = _h.Broadcaster;
    }

    public ValueTask DisposeAsync() => _h.DisposeAsync();

    private ProgramRefreshRequestedEventHandler CreateSut() => new(
        _programRefreshNotifier, _tvdbSeriesLookupNotifier, _tvdbEpisodeLookupNotifier, _broadcaster,
        _h.Monitor, _h.RefreshFailures, _h.Database, NullLogger<ProgramRefreshRequestedEventHandler>.Instance);

    [Fact]
    public async Task PriorityEnqueuesProgramRefresh()
    {
        // Arrange
        ProgramRefreshRequestedEventHandler sut = CreateSut();
        _programRefreshNotifier.Enqueue(10, "Existing");
        ProgramRefreshRequestedEvent @event = new(1, "Target", HasSeries: false, HasMultipleEpisodes: false);

        // Act
        await sut.Handle(@event, TestContext.Current.CancellationToken);

        // Assert
        IReadOnlyList<ProgramRefreshQueueItemSummary> items = _programRefreshNotifier.Items;
        items.Count.ShouldBe(2);
        items[0].RuvId.ShouldBe(1);
    }

    [Fact]
    public async Task PublishesProgramRefreshQueueChangedEvent()
    {
        // Arrange
        ProgramRefreshRequestedEventHandler sut = CreateSut();
        ProgramRefreshRequestedEvent @event = new(1, "Test", HasSeries: false, HasMultipleEpisodes: false);

        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(5));
        QueueChangedEvent<ProgramRefreshQueueItemSummary>? received = null;
        IAsyncEnumerable<QueueChangedEvent<ProgramRefreshQueueItemSummary>> subscription =
            _broadcaster.Subscribe<QueueChangedEvent<ProgramRefreshQueueItemSummary>>(cts.Token);
        Task watchTask = Task.Run(async () =>
        {
            await foreach (QueueChangedEvent<ProgramRefreshQueueItemSummary> e in subscription)
            {
                received = e;
                await cts.CancelAsync();
            }
        }, cts.Token);

        // Act
        await sut.Handle(@event, TestContext.Current.CancellationToken);

        // Assert
        await Task.WhenAny(watchTask, Task.Delay(2000, TestContext.Current.CancellationToken));
        received.ShouldNotBeNull();
    }

    [Fact]
    public async Task PriorityEnqueuesSeriesLookupWhenProgramHasNoSeries()
    {
        // Arrange
        ProgramRefreshRequestedEventHandler sut = CreateSut();
        ProgramRefreshRequestedEvent @event = new(1, "Test", HasSeries: false, HasMultipleEpisodes: true);

        // Act
        await sut.Handle(@event, TestContext.Current.CancellationToken);

        // Assert
        _tvdbSeriesLookupNotifier.Items.ShouldHaveSingleItem();
        _tvdbSeriesLookupNotifier.Items[0].RuvId.ShouldBe(1);
    }

    [Fact]
    public async Task DoesNotEnqueueSeriesLookupWhenProgramIsLeftUnmatched()
    {
        // Arrange
        ProgramRefreshRequestedEventHandler sut = CreateSut();
        ProgramRefreshRequestedEvent @event = new(1, "Test", HasSeries: false, HasMultipleEpisodes: true, IsLeftUnmatched: true);

        // Act
        await sut.Handle(@event, TestContext.Current.CancellationToken);

        // Assert
        _tvdbSeriesLookupNotifier.Items.ShouldBeEmpty();
        _programRefreshNotifier.Items.ShouldHaveSingleItem().RuvId.ShouldBe(1);
    }

    [Fact]
    public async Task DoesNotEnqueueSeriesLookupWhenProgramHasSingleEpisode()
    {
        // Arrange
        ProgramRefreshRequestedEventHandler sut = CreateSut();
        ProgramRefreshRequestedEvent @event = new(1, "Test", HasSeries: false, HasMultipleEpisodes: false);

        // Act
        await sut.Handle(@event, TestContext.Current.CancellationToken);

        // Assert
        _tvdbSeriesLookupNotifier.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task DoesNotEnqueueSeriesLookupWhenProgramHasSeries()
    {
        // Arrange
        ProgramRefreshRequestedEventHandler sut = CreateSut();
        ProgramRefreshRequestedEvent @event = new(1, "Test", HasSeries: true, HasMultipleEpisodes: true);

        // Act
        await sut.Handle(@event, TestContext.Current.CancellationToken);

        // Assert
        _tvdbSeriesLookupNotifier.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task PriorityEnqueuesEpisodeLookupWhenProgramHasSeriesAndMultipleEpisodes()
    {
        // Arrange
        ProgramRefreshRequestedEventHandler sut = CreateSut();
        _tvdbEpisodeLookupNotifier.Enqueue(10, "Existing");
        ProgramRefreshRequestedEvent @event = new(1, "Target", HasSeries: true, HasMultipleEpisodes: true);

        // Act
        await sut.Handle(@event, TestContext.Current.CancellationToken);

        // Assert
        IReadOnlyList<TvdbEpisodeLookupQueueItemSummary> items = _tvdbEpisodeLookupNotifier.Items;
        items.Count.ShouldBe(2);
        items[0].RuvId.ShouldBe(1);
    }

    [Fact]
    public async Task DoesNotEnqueueEpisodeLookupWhenProgramHasNoSeries()
    {
        // Arrange
        ProgramRefreshRequestedEventHandler sut = CreateSut();
        ProgramRefreshRequestedEvent @event = new(1, "Test", HasSeries: false, HasMultipleEpisodes: true);

        // Act
        await sut.Handle(@event, TestContext.Current.CancellationToken);

        // Assert
        _tvdbEpisodeLookupNotifier.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task DoesNotEnqueueEpisodeLookupWhenProgramHasSingleEpisode()
    {
        // Arrange
        ProgramRefreshRequestedEventHandler sut = CreateSut();
        ProgramRefreshRequestedEvent @event = new(1, "Test", HasSeries: true, HasMultipleEpisodes: false);

        // Act
        await sut.Handle(@event, TestContext.Current.CancellationToken);

        // Assert
        _tvdbEpisodeLookupNotifier.Items.ShouldBeEmpty();
    }
}