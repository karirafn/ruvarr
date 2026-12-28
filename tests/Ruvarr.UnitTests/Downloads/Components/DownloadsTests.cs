using AngleSharp.Dom;

using Bunit;

using Microsoft.AspNetCore.Components.Web;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Activity;
using Ruvarr.Contracts;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Commands.DismissDownloadQueueItem;
using Ruvarr.Downloads.Commands.RetryDownloadQueueItem;
using Ruvarr.Downloads.Events;
using Ruvarr.Downloads.Queries.GetDownloadQueue;
using Ruvarr.Testing.Builders;
using Ruvarr.Testing.Logging;
using Ruvarr.Testing.Time;
using Ruvarr.UnitTests.Activity;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.FFmpeg;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.Components;

public sealed class DownloadsTests : BunitContext
{
    private readonly IRequestHandler<GetDownloadQueueQuery, IReadOnlyList<DownloadQueueItemSummary>> _queryHandler =
        Substitute.For<IRequestHandler<GetDownloadQueueQuery, IReadOnlyList<DownloadQueueItemSummary>>>();

    private readonly IRequestHandler<DismissDownloadQueueItemCommand> _dismissHandler =
        Substitute.For<IRequestHandler<DismissDownloadQueueItemCommand>>();

    private readonly IRequestHandler<RetryDownloadQueueItemCommand> _retryHandler =
        Substitute.For<IRequestHandler<RetryDownloadQueueItemCommand>>();

    private readonly ActivityHarness _h = new();
    private readonly RecordingLogger<Ruvarr.Downloads.Downloads> _logger = new();
    private readonly ManualTimeProvider _time = new(DateTimeOffset.UtcNow);

    public DownloadsTests()
    {
        Services.AddSingleton<ILogger<Ruvarr.Downloads.Downloads>>(_logger);
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(_queryHandler);
        Services.AddSingleton(_dismissHandler);
        Services.AddSingleton(_retryHandler);
        Services.AddSingleton(_h.Monitor);
        Services.AddSingleton<IDomainEventBroadcaster>(_h.Broadcaster);
        Services.AddSingleton<TimeProvider>(_time);
        _dismissHandler.Handle(Arg.Any<DismissDownloadQueueItemCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);
        _retryHandler.Handle(Arg.Any<RetryDownloadQueueItemCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);
    }

    [Fact]
    public void CheckLibraryButton_OpensTheLibraryCheck()
    {
        // Arrange
        ReturnsQueue();

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        IElement link = cut.Find(".downloads-head a");
        link.TextContent.ShouldBe("Check library");
        link.GetAttribute("href").ShouldBe("/library-check");
    }

    [Fact]
    public async Task ShowsDismissAfterRetry_OnFailedAndExhaustedRows()
    {
        // Arrange
        ReturnsQueue(
            Item("EP1", DownloadQueueStatus.Failed, "Episode one"),
            Item("EP2", DownloadQueueStatus.Exhausted, "Episode two"),
            Item("EP3", DownloadQueueStatus.Pending, "Episode three"));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IReadOnlyList<IElement> rows = cut.FindAll("tbody tr");
            rows.Count.ShouldBe(3);
            ButtonClasses(rows[0]).ShouldBe(["downloads-retry-button", "downloads-dismiss-button"]);
            ButtonClasses(rows[1]).ShouldBe(["downloads-retry-button", "downloads-dismiss-button"]);
            ButtonClasses(rows[2]).ShouldBeEmpty();
        });
    }

    [Fact]
    public async Task DismissButton_HasLabelStartingWithVisibleText()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Failed, "Episode one"));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement button = cut.Find("button.downloads-dismiss-button");
            button.TextContent.Trim().ShouldBe("Dismiss");
            button.GetAttribute("aria-label").ShouldBe("Dismiss Episode one from the download queue");
        });
    }

    [Fact]
    public async Task DismissButton_DescribesEpisodeByProgram_WhenTitleIsBlank()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Failed, " "));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.Find("button.downloads-dismiss-button").GetAttribute("aria-label")
                .ShouldBe("Dismiss episode from Show from the download queue"));
    }

    [Fact]
    public async Task ClickingDismiss_SendsCommandForEpisode()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Failed, "Episode one"));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForElementAsync("button.downloads-dismiss-button");

        // Act
        await cut.Find("button.downloads-dismiss-button").ClickAsync(new MouseEventArgs());

        // Assert
        await _dismissHandler.Received(1).Handle(new DismissDownloadQueueItemCommand("EP1"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SuccessfulDismiss_ShowsStatusMessageLinkingToProgram()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Failed, "Episode one"));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForElementAsync("button.downloads-dismiss-button");
        ReturnsQueue();

        // Act
        await cut.Find("button.downloads-dismiss-button").ClickAsync(new MouseEventArgs());

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement status = cut.Find(".downloads-action-status[role='status']");
            status.TextContent.ShouldBe("Dismissed Episode one. To download it again, open Show.");
            status.QuerySelector("a.program-link")!.GetAttribute("href").ShouldBe("/program/42");
            cut.Find(".queue-delete-error[role='alert']").TextContent.ShouldBeEmpty();
            cut.FindAll("tbody tr").ShouldBeEmpty();
        });
    }

    [Fact]
    public async Task FailedDismiss_ShowsErrorDescription_AndNoStatusMessage()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Failed, "Episode one"));
        _dismissHandler.Handle(Arg.Any<DismissDownloadQueueItemCommand>(), Arg.Any<CancellationToken>())
            .Returns(DownloadErrors.ItemNotDismissable);
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForElementAsync("button.downloads-dismiss-button");

        // Act
        await cut.Find("button.downloads-dismiss-button").ClickAsync(new MouseEventArgs());

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.Find(".queue-delete-error[role='alert']").TextContent.ShouldBe("Only Failed or Exhausted items can be dismissed.");
            cut.Find(".downloads-action-status").TextContent.ShouldBeEmpty();
        });
    }

    [Fact]
    public async Task WhileDismissing_LocksBothButtons_AndMarksDismissBusy()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Failed, "Episode one"));
        TaskCompletionSource<RuvarrResult> pending = new();
        _dismissHandler.Handle(Arg.Any<DismissDownloadQueueItemCommand>(), Arg.Any<CancellationToken>())
            .Returns(pending.Task);
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForElementAsync("button.downloads-dismiss-button");

        // Act
        Task click = cut.Find("button.downloads-dismiss-button").ClickAsync(new MouseEventArgs());

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement dismiss = cut.Find("button.downloads-dismiss-button");
            IElement retry = cut.Find("button.downloads-retry-button");
            dismiss.HasAttribute("disabled").ShouldBeTrue();
            dismiss.GetAttribute("aria-busy").ShouldBe("true");
            dismiss.TextContent.Trim().ShouldBe("Dismissing...");
            retry.HasAttribute("disabled").ShouldBeTrue();
            retry.HasAttribute("aria-busy").ShouldBeFalse();
        });

        pending.SetResult(RuvarrResult.Success);
        await click;
    }

    [Fact]
    public async Task HandlerException_UnlocksRow()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Failed, "Episode one"));
        _dismissHandler.Handle(Arg.Any<DismissDownloadQueueItemCommand>(), Arg.Any<CancellationToken>())
            .Returns<RuvarrResult>(_ => throw new InvalidOperationException("boom"));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForElementAsync("button.downloads-dismiss-button");

        // Act
        await Should.ThrowAsync<InvalidOperationException>(
            () => cut.Find("button.downloads-dismiss-button").ClickAsync(new MouseEventArgs()));

        // Assert
        cut.Render();
        cut.Find("button.downloads-dismiss-button").HasAttribute("disabled").ShouldBeFalse();
    }

    [Fact]
    public async Task SuccessfulDismiss_RequestsFocus_SoKeyboardUsersAreNotStranded()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Failed, "Episode one"));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForElementAsync("button.downloads-dismiss-button");
        ReturnsQueue();

        // Act
        await cut.Find("button.downloads-dismiss-button").ClickAsync(new MouseEventArgs());

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.Find("h1").GetAttribute("tabindex").ShouldBe("-1");
            JSInterop.VerifyFocusAsyncInvoke();
        });
    }

    [Fact]
    public async Task StartingRetry_ClearsPreviousDismissMessage()
    {
        // Arrange
        ReturnsQueue(
            Item("EP1", DownloadQueueStatus.Failed, "Episode one"),
            Item("EP2", DownloadQueueStatus.Failed, "Episode two"));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForElementAsync("button.downloads-dismiss-button");
        ReturnsQueue(Item("EP2", DownloadQueueStatus.Failed, "Episode two"));
        await cut.Find("button.downloads-dismiss-button").ClickAsync(new MouseEventArgs());
        await cut.WaitForAssertionAsync(() => cut.Find(".downloads-action-status").TextContent.ShouldNotBeEmpty());

        // Act
        await cut.Find("button.downloads-retry-button").ClickAsync(new MouseEventArgs());

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find(".downloads-action-status").TextContent.ShouldBeEmpty());
    }

    [Fact]
    public async Task ReloadsQueue_WhenDownloadDismissedEventIsBroadcast()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Failed, "Episode one"));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForElementAsync("button.downloads-dismiss-button");
        ReturnsQueue();

        // Act
        _h.Broadcaster.Publish(new DownloadDismissedEvent(null!));
        await PassReloadDelayAsync();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.FindAll("tbody tr").ShouldBeEmpty());
    }

    [Fact]
    public async Task ShowsANewlyQueuedItem_WhenDownloadQueuedEventIsBroadcast()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Pending, "Episode one"));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForAssertionAsync(() => cut.FindAll("tbody tr").Count.ShouldBe(1));
        ReturnsQueue(
            Item("EP1", DownloadQueueStatus.Pending, "Episode one"),
            Item("EP2", DownloadQueueStatus.Pending, "Episode two"));

        // Act
        _h.Broadcaster.Publish(new DownloadQueuedEvent(null!));
        await PassReloadDelayAsync();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.FindAll("tbody tr")[1].TextContent.ShouldContain("Episode two"));
    }

    [Fact]
    public async Task RemovesADiscardedItem_WhenDownloadDiscardedEventIsBroadcast()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Downloading, "Episode one"));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForAssertionAsync(() => cut.FindAll("tbody tr").Count.ShouldBe(1));
        ReturnsQueue();

        // Act
        _h.Broadcaster.Publish(new DownloadDiscardedEvent(null!));
        await PassReloadDelayAsync();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find(".empty-message").TextContent.ShouldBe("No downloads in the queue."));
    }

    [Fact]
    public async Task ReloadsOnce_When42ItemsAreQueuedTogether()
    {
        // Arrange
        ReturnsQueue();
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForElementAsync(".empty-message");

        // Act
        for (int i = 0; i < 42; i++)
        {
            _h.Broadcaster.Publish(new DownloadQueuedEvent(null!));
        }

        await PassReloadDelayAsync();

        // Assert
        await WaitForQueryCallsAsync(2);
        await Task.Delay(TimeSpan.FromMilliseconds(200), Xunit.TestContext.Current.CancellationToken);
        QueryCalls().ShouldBe(2);
    }

    [Fact]
    public async Task ReloadsOnceMore_AfterTheRunningReload_WhenAnEventArrivesDuringIt()
    {
        // Arrange
        int running = 0;
        int mostAtOnce = 0;
        TaskCompletionSource heldReload = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        _queryHandler.Handle(Arg.Any<GetDownloadQueueQuery>(), Arg.Any<CancellationToken>())
            .Returns(_ => TrackedQueryAsync(Interlocked.Increment(ref calls) == 2 ? heldReload.Task : Task.CompletedTask));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForElementAsync(".empty-message");
        _h.Broadcaster.Publish(new DownloadQueuedEvent(null!));
        await PassReloadDelayAsync();
        await WaitForQueryCallsAsync(2);

        // Act
        _h.Broadcaster.Publish(new DownloadDiscardedEvent(null!));
        await Task.Delay(TimeSpan.FromMilliseconds(100), Xunit.TestContext.Current.CancellationToken);
        QueryCalls().ShouldBe(2);
        heldReload.SetResult();
        await PassReloadDelayAsync();

        // Assert
        await WaitForQueryCallsAsync(3);
        await Task.Delay(TimeSpan.FromMilliseconds(200), Xunit.TestContext.Current.CancellationToken);
        QueryCalls().ShouldBe(3);
        mostAtOnce.ShouldBe(1);

        async Task<IReadOnlyList<DownloadQueueItemSummary>> TrackedQueryAsync(Task gate)
        {
            int now = Interlocked.Increment(ref running);
            InterlockedMax(ref mostAtOnce, now);
            await gate;
            Interlocked.Decrement(ref running);
            return [];
        }
    }

    [Fact]
    public async Task ReloadsQueueOnTheNextEvent_AndLogsOneWarning_AfterAReloadFails()
    {
        // Arrange
        _queryHandler.Handle(Arg.Any<GetDownloadQueueQuery>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromResult<IReadOnlyList<DownloadQueueItemSummary>>([Item("EP1", DownloadQueueStatus.Failed, "Episode one")]),
            Task.FromException<IReadOnlyList<DownloadQueueItemSummary>>(new InvalidOperationException("database down")),
            Task.FromResult<IReadOnlyList<DownloadQueueItemSummary>>([Item("EP2", DownloadQueueStatus.Failed, "Episode two")]));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForElementAsync("button.downloads-dismiss-button");

        // Act
        _h.Broadcaster.Publish(new DownloadDismissedEvent(null!));
        await PassReloadDelayAsync();
        await WaitForQueryCallsAsync(2);
        _h.Broadcaster.Publish(new DownloadDismissedEvent(null!));
        await PassReloadDelayAsync();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find("tbody tr").TextContent.ShouldContain("Episode two"));
        _logger.Entries.ShouldBe([(LogLevel.Warning, "Failed to reload the download queue")]);
    }

    [Fact]
    public async Task TitleColumn_IsHeadedTitle()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Pending, "Episode one"));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.FindAll("thead th").Select(th => th.TextContent.Trim()).ShouldContain("Title"));
    }

    [Fact]
    public async Task MovieRow_ReadsTitleAndYear_WithAMovieSubLabel()
    {
        // Arrange
        ReturnsQueue(new DownloadQueueItemSummary(
            "MOV1", 42, "Aleinn heima", "Aleinn heima", DownloadQueueStatus.Pending, null, 0, null, DateTime.UtcNow,
            MovieName: "Home Alone", MovieYear: 1990));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement cell = cut.FindAll("tbody tr td")[1];
            cell.QuerySelector(".downloads-kind").ShouldNotBeNull().TextContent.ShouldBe("Movie");
            cell.TextContent.Trim().ShouldStartWith("Home Alone (1990)");
        });
    }

    [Fact]
    public async Task EpisodeRow_ReadsTheEpisodeTitle_WithoutASubLabel()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Pending, "Episode one"));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement cell = cut.FindAll("tbody tr td")[1];
            cell.TextContent.Trim().ShouldBe("Episode one");
            cell.QuerySelector(".downloads-kind").ShouldBeNull();
        });
    }

    [Fact]
    public async Task TriesCell_ShowsCountOutOfSix_ForFailedItem()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Failed, "Episode one", retryCount: 1));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.Find("td.downloads-tries").TextContent.Trim().ShouldBe("1 of 6"));
    }

    [Fact]
    public async Task TriesCell_ShowsOnlyCount_ForExhaustedItem()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Exhausted, "Episode one", retryCount: 6));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.Find("td.downloads-tries").TextContent.Trim().ShouldBe("6"));
    }

    [Fact]
    public async Task ExhaustedPill_UsesFailingClass()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Exhausted, "Episode one", retryCount: 6));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement pill = cut.Find("tbody .status-pill");
            pill.ClassList.ShouldContain("status-pill--failing");
            pill.TextContent.Trim().ShouldBe("Exhausted");
        });
    }

    [Fact]
    public async Task TriesCell_CarriesTriesLabel_ForCardLayout()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Failed, "Episode one"));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.Find("td.downloads-tries").GetAttribute("data-label").ShouldBe("Tries"));
    }

    [Fact]
    public async Task NextRetryCell_CarriesNextRetryLabel_ForCardLayout()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Failed, "Episode one"));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.Find("td.downloads-next-retry").GetAttribute("data-label").ShouldBe("Next retry"));
    }

    [Fact]
    public async Task DownloadingPill_ShowsThePercent_WhenTheTotalSizeIsKnown()
    {
        // Arrange
        await StartRunningDownloadAsync(totalSize: 1000, bytes: 420);
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Downloading, "Episode one"));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.Find(".status-pill--downloading").TextContent.Trim().ShouldBe("Downloading 42%"));
    }

    [Fact]
    public async Task DownloadingPill_ShowsNoPercent_WhenTheTotalSizeIsUnknown()
    {
        // Arrange
        await StartRunningDownloadAsync(totalSize: null, bytes: 420);
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Downloading, "Episode one"));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.Find(".status-pill--downloading").TextContent.Trim().ShouldBe("Downloading"));
    }

    [Fact]
    public async Task DownloadingPill_UpdatesFromActivityChangedEvent()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Downloading, "Episode one"));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForAssertionAsync(() =>
            cut.Find(".status-pill--downloading").TextContent.Trim().ShouldBe("Downloading"));

        // Act
        await StartRunningDownloadAsync(totalSize: 1000, bytes: 420);

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.Find(".status-pill--downloading").TextContent.Trim().ShouldBe("Downloading 42%"));
    }

    [Fact]
    public async Task DownloadingPill_ReadsFinishingUp_OnceTheFileHasArrived()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Downloading, "Episode one"));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await StartRunningDownloadAsync(totalSize: 1000, bytes: 420);
        await cut.WaitForAssertionAsync(() =>
            cut.Find(".status-pill--downloading").TextContent.Trim().ShouldBe("Downloading 42%"));

        // Act
        _h.FinishDownload();
        _h.Time.Advance(ActivityMonitor.ThrottleInterval);

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.Find(".status-pill--downloading").TextContent.Trim().ShouldBe("Finishing up"));
    }

    [Fact]
    public async Task OtherStatuses_NeverShowAPercent()
    {
        // Arrange
        await StartRunningDownloadAsync(totalSize: 1000, bytes: 420);
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Pending, "Episode one"));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.Find(".status-pill").TextContent.ShouldNotContain("%"));
    }

    private async Task StartRunningDownloadAsync(long? totalSize, long bytes)
    {
        DownloadQueueItem item = new DownloadQueueItemBuilder().Build();
        _h.StartDownload(item, totalSize);
        _h.Downloads.ReportProgress(new FfmpegProgressData(bytes, TimeSpan.Zero));
        _h.Monitor.OnDownloadProgress();
        _h.Time.Advance(ActivityMonitor.VisibleAfter);
        await ActivityHarness.WaitForAsync(() => _h.Monitor.Current.Download as DownloadRunning);
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _h.DisposeAsync();
    }

    // Advances the page's clock only once its reload loop waits on it, so the advance is never spent too early.
    private async Task PassReloadDelayAsync()
    {
        await ActivityHarness.WaitForAsync(() => _time.ScheduledTimerCount > 0 ? (object)true : null);
        _time.Advance(TimeSpan.FromMilliseconds(Ruvarr.Downloads.Downloads.ReloadDelayMs));
    }

    private int QueryCalls() =>
        _queryHandler.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(_queryHandler.Handle));

    private async Task WaitForQueryCallsAsync(int count) =>
        await ActivityHarness.WaitForAsync(() => QueryCalls() >= count ? (object)true : null);

    private static void InterlockedMax(ref int target, int value)
    {
        int current = Volatile.Read(ref target);
        while (value > current)
        {
            int seen = Interlocked.CompareExchange(ref target, value, current);
            if (seen == current)
            {
                return;
            }

            current = seen;
        }
    }

    private void ReturnsQueue(params DownloadQueueItemSummary[] items) =>
        _queryHandler.Handle(Arg.Any<GetDownloadQueueQuery>(), Arg.Any<CancellationToken>())
            .Returns(items);

    private static DownloadQueueItemSummary Item(string episodeRuvId, DownloadQueueStatus status, string title, int retryCount = 1) =>
        new(episodeRuvId, 42, "Show", title, status, null, retryCount, null, DateTime.UtcNow);

    private static List<string> ButtonClasses(IElement row) =>
        [.. row.QuerySelectorAll("button").Select(b => b.ClassList.First(c => c.StartsWith("downloads-", StringComparison.Ordinal)))];
}
