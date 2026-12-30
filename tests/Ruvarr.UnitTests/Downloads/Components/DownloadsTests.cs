using AngleSharp.Dom;

using Bunit;

using Microsoft.AspNetCore.Components.Web;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Activity;
using Ruvarr.Contracts;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Components;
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
    public async Task ListsFailed_ThenThePanel_ThenUpNext_ThenWaitingForSonarr_ThenWaitingForRadarr()
    {
        // Arrange
        ReturnsQueue(
            Item("EX1", DownloadQueueStatus.Exhausted, "Exhausted one"),
            Item("F1", DownloadQueueStatus.Failed, "Failed one"),
            Item("D1", DownloadQueueStatus.Downloading, "Downloading one"),
            Item("P1", DownloadQueueStatus.Pending, "Pending one"),
            Item("W1", DownloadQueueStatus.Pending, "Waiting episode") with { CanRun = false },
            Movie("W2", "Home Alone", 1990) with { CanRun = false });

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.FindAll("h2, section.panel").Select(Describe).ShouldBe(
            [
                "Failed 2",
                "Downloading now",
                "Up next 1",
                "Waiting for Sonarr 1",
                "Waiting for Radarr 1",
            ]));
        cut.FindAll(".failed-row .what__ep").Select(x => x.TextContent).ShouldBe(["Exhausted one", "Failed one"]);

        static string Describe(IElement element) =>
            element.TagName == "SECTION" ? element.GetAttribute("aria-label")! : string.Join(' ', element.TextContent.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task UpNext_NumbersItemsInPickOrder()
    {
        // Arrange
        ReturnsQueue(
            Item("P1", DownloadQueueStatus.Pending, "First"),
            Item("P2", DownloadQueueStatus.Pending, "Second", programRuvId: 43));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.FindAll("ol .queue-row").Select(x => (x.QuerySelector(".queue-row__pos")!.TextContent, x.QuerySelector(".what__ep")!.TextContent))
                .ShouldBe([("1", "First"), ("2", "Second")]));
    }

    [Fact]
    public async Task WaitingSection_IsUnnumbered_AndLinksToSettings()
    {
        // Arrange
        ReturnsQueue(Movie("W1", "Home Alone", 1990) with { CanRun = false });

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement lead = cut.Find(".downloads-section__lead");
            lead.TextContent.ShouldBe("Radarr is not set up, so these are not in line. Open Settings");
            lead.QuerySelector("a")!.GetAttribute("href").ShouldBe("/settings");
            cut.FindAll(".queue-row__pos").ShouldBeEmpty();
        });
    }

    [Fact]
    public async Task IdlePanel_NamesTheNextItemThatCanRun_NeverAWaitingOne()
    {
        // Arrange
        ReturnsQueue(
            Item("P1", DownloadQueueStatus.Pending, "Valentínusardagur") with { SeasonEpisodeLabel = "S03E09" },
            Movie("W1", "Home Alone", 1990) with { CanRun = false });

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement panel = cut.Find("section.panel--idle");
            panel.QuerySelector(".panel__idle-title")!.TextContent.ShouldBe("Nothing is downloading");
            panel.QuerySelector(".panel__idle-next")!.TextContent.ShouldBe("Next in line: Show S03E09Valentínusardagur");
            panel.QuerySelector("[role='progressbar']").ShouldBeNull();
        });
    }

    [Fact]
    public async Task IdlePanel_IsLeftOut_WhenOnlyWaitingItemsAreQueued()
    {
        // Arrange
        ReturnsQueue(Movie("W1", "Home Alone", 1990) with { CanRun = false });

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.FindAll("section.panel").ShouldBeEmpty();
            cut.Find(".downloads-empty__title").TextContent.ShouldBe("Nothing is in line");
        });
    }

    [Fact]
    public async Task EmptyQueue_ExplainsHowItemsArrive_AndOffersBrowsePrograms()
    {
        // Arrange
        ReturnsQueue();

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement empty = cut.Find(".downloads-empty");
            empty.QuerySelector(".downloads-empty__title")!.TextContent.ShouldBe("The queue is empty");
            empty.TextContent.ShouldContain("Ruvarr adds an episode when Sonarr reports it missing, and a movie when Radarr does.");
            IElement browse = empty.QuerySelector("a")!;
            browse.TextContent.ShouldBe("Browse programs");
            browse.GetAttribute("href").ShouldBe("/programs");
        });
    }

    [Fact]
    public async Task UpNextRow_ShowsArtwork_SeasonEpisodeLabel_Length_AndExpiry()
    {
        // Arrange
        ReturnsQueue(Item("P1", DownloadQueueStatus.Pending, "3. kafli") with
        {
            SeasonEpisodeLabel = "S01E03",
            ImageUrl = new Uri("https://ruv.is/art.jpg"),
            Duration = TimeSpan.FromMinutes(74),
            ExpiryDate = Today().AddDays(1),
        });

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement row = cut.Find("ol .queue-row");
            row.QuerySelector(".queue-row__thumb img")!.GetAttribute("src").ShouldBe("https://ruv.is/art.jpg");
            row.QuerySelector(".what__name")!.GetAttribute("href").ShouldBe("/program/42");
            row.QuerySelector(".what__se")!.TextContent.ShouldBe("S01E03");
            row.QuerySelector(".queue-row__length")!.TextContent.ShouldBe("1 h 14 min");
            IElement expiry = row.QuerySelector(".queue-row__expiry")!;
            expiry.TextContent.ShouldBe("Expires tomorrow");
            expiry.ClassList.ShouldContain("queue-row__expiry--soon");
        });
    }

    [Fact]
    public async Task UpNextRow_ShowsNoExpiry_WhenRuvGivesNoDate()
    {
        // Arrange
        ReturnsQueue(Item("P1", DownloadQueueStatus.Pending, "Episode one"));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find("ol .queue-row__expiry").TextContent.ShouldBeEmpty());
    }

    [Fact]
    public async Task LengthBlocks_ShareOneScale_AcrossUpNextAndWaiting()
    {
        // Arrange
        ReturnsQueue(
            Item("P1", DownloadQueueStatus.Pending, "Short") with { Duration = TimeSpan.FromMinutes(30) },
            Item("P2", DownloadQueueStatus.Pending, "Shorter", programRuvId: 43) with { Duration = TimeSpan.FromMinutes(15) },
            Movie("W1", "Home Alone", 1990) with { CanRun = false, Duration = TimeSpan.FromMinutes(120) });

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.FindAll(".queue-row__blocks").Select(x => x.GetAttribute("style")).ShouldBe(
                ["--share: 0.25", "--share: 0.125", "--share: 1"]));
    }

    [Fact]
    public async Task MovieRow_ReadsTitleAndYear_WithAMovieTag()
    {
        // Arrange
        ReturnsQueue(Movie("MOV1", "Home Alone", 1990));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement episode = cut.Find("ol .what__ep");
            episode.TextContent.ShouldBe("Home Alone (1990)Movie");
            episode.QuerySelector(".what__tag")!.TextContent.ShouldBe("Movie");
        });
    }

    [Fact]
    public async Task EpisodeRow_ReadsTheEpisodeTitle_WithoutATag()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Pending, "Episode one"));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement episode = cut.Find("ol .what__ep");
            episode.TextContent.ShouldBe("Episode one");
            episode.QuerySelector(".what__tag").ShouldBeNull();
        });
    }

    [Fact]
    public async Task ShowsRetryThenDismiss_OnFailedAndExhaustedRowsOnly()
    {
        // Arrange
        ReturnsQueue(
            Item("EP1", DownloadQueueStatus.Exhausted, "Episode one"),
            Item("EP2", DownloadQueueStatus.Failed, "Episode two"),
            Item("EP3", DownloadQueueStatus.Pending, "Episode three"));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IReadOnlyList<IElement> rows = cut.FindAll(".failed-row");
            rows.Count.ShouldBe(2);
            ButtonClasses(rows[0]).ShouldBe(["downloads-retry-button", "downloads-dismiss-button"]);
            ButtonClasses(rows[1]).ShouldBe(["downloads-retry-button", "downloads-dismiss-button"]);
            cut.Find("ol .queue-row").QuerySelectorAll("button").ShouldBeEmpty();
        });
    }

    [Fact]
    public async Task RetryAndDismiss_AreIconButtonsWithTooltips_AndAccessibleNames()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Failed, "Episode one"));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement retry = cut.Find("button.downloads-retry-button");
            retry.ClassList.ShouldContain("icon-button");
            retry.GetAttribute("title").ShouldBe("Retry now");
            retry.GetAttribute("aria-label").ShouldBe("Retry download of Episode one now");
            retry.QuerySelector("svg").ShouldNotBeNull();
            IElement dismiss = cut.Find("button.downloads-dismiss-button");
            dismiss.ClassList.ShouldContain("icon-button");
            dismiss.GetAttribute("title").ShouldBe("Dismiss");
            dismiss.GetAttribute("aria-label").ShouldBe("Dismiss Episode one from the download queue");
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

    [Theory]
    [InlineData(DownloadQueueStatus.Failed, "Failed, retries automatically")]
    [InlineData(DownloadQueueStatus.Exhausted, "Exhausted, no more automatic retries")]
    public async Task StatusIcon_HasAnAccessibleName_AndATooltip(DownloadQueueStatus status, string name)
    {
        // Arrange
        ReturnsQueue(Item("EP1", status, "Episode one"));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement holder = cut.Find(".failed-row__status");
            holder.GetAttribute("title").ShouldBe(name);
            IElement icon = holder.QuerySelector("svg")!;
            icon.GetAttribute("role").ShouldBe("img");
            icon.GetAttribute("aria-label").ShouldBe(name);
        });
    }

    [Fact]
    public async Task FailedRow_ShowsTriesOutOfSix_AndWhenItRetries()
    {
        // Arrange
        DateTime next = _time.GetUtcNow().UtcDateTime.AddMinutes(40.5);
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Failed, "Episode one", retryCount: 1) with
        {
            FailureReason = "FFmpeg download failed",
            NextRetryAt = next,
        });

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.Find(".failed-row__reason").TextContent.ShouldBe("FFmpeg download failed");
            cut.Find(".failed-row__tries").TextContent.ShouldBe("1 of 6 tries");
            IElement retries = cut.Find(".failed-row__next");
            retries.TextContent.ShouldBe("Retries in ~40m");
            retries.GetAttribute("title").ShouldBe(next.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        });
    }

    [Fact]
    public async Task ExhaustedRow_ShowsOnlyTheCount_AndNoMoreRetries()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Exhausted, "Episode one", retryCount: 6));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.Find(".failed-row__tries").TextContent.ShouldBe("6 tries");
            cut.Find(".failed-row__next").TextContent.ShouldBe("No more retries");
        });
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
    public async Task ClickingRetry_SendsCommandForEpisode()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Failed, "Episode one"));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForElementAsync("button.downloads-retry-button");

        // Act
        await cut.Find("button.downloads-retry-button").ClickAsync(new MouseEventArgs());

        // Assert
        await _retryHandler.Received(1).Handle(new RetryDownloadQueueItemCommand("EP1"), Arg.Any<CancellationToken>());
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
            IElement status = cut.Find(".downloads-feedback__status[role='status']");
            status.TextContent.ShouldBe("Dismissed Episode one. To download it again, open Show.");
            status.QuerySelector("a")!.GetAttribute("href").ShouldBe("/program/42");
            cut.Find(".downloads-feedback__error[role='alert']").TextContent.ShouldBeEmpty();
            cut.FindAll(".failed-row").ShouldBeEmpty();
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
            cut.Find(".downloads-feedback__error[role='alert']").TextContent.Trim().ShouldBe("Only Failed or Exhausted items can be dismissed.");
            cut.Find(".downloads-feedback__status").TextContent.ShouldBeEmpty();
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
            dismiss.QuerySelector(".button-spinner").ShouldNotBeNull();
            dismiss.GetAttribute("aria-label").ShouldBe("Dismiss Episode one from the download queue");
            retry.HasAttribute("disabled").ShouldBeTrue();
            retry.HasAttribute("aria-busy").ShouldBeFalse();
            retry.QuerySelector(".button-spinner").ShouldBeNull();
        });

        pending.SetResult(RuvarrResult.Success);
        await click;
    }

    [Fact]
    public async Task WhileRetrying_LocksBothButtons_AndMarksRetryBusy()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Failed, "Episode one"));
        TaskCompletionSource<RuvarrResult> pending = new();
        _retryHandler.Handle(Arg.Any<RetryDownloadQueueItemCommand>(), Arg.Any<CancellationToken>())
            .Returns(pending.Task);
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForElementAsync("button.downloads-retry-button");

        // Act
        Task click = cut.Find("button.downloads-retry-button").ClickAsync(new MouseEventArgs());

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement retry = cut.Find("button.downloads-retry-button");
            retry.HasAttribute("disabled").ShouldBeTrue();
            retry.GetAttribute("aria-busy").ShouldBe("true");
            retry.QuerySelector(".button-spinner").ShouldNotBeNull();
            cut.Find("button.downloads-dismiss-button").HasAttribute("disabled").ShouldBeTrue();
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
        await cut.WaitForAssertionAsync(() => cut.Find(".downloads-feedback__status").TextContent.ShouldNotBeEmpty());

        // Act
        await cut.Find("button.downloads-retry-button").ClickAsync(new MouseEventArgs());

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find(".downloads-feedback__status").TextContent.ShouldBeEmpty());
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
        _h.Broadcaster.Publish(new DownloadDismissedEvent(null!, DownloadKind.Episode));
        await PassReloadDelayAsync();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.FindAll(".failed-row").ShouldBeEmpty());
    }

    [Fact]
    public async Task ShowsANewlyQueuedItem_WhenDownloadQueuedEventIsBroadcast()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Pending, "Episode one"));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForAssertionAsync(() => cut.FindAll("ol .queue-row").Count.ShouldBe(1));
        ReturnsQueue(
            Item("EP1", DownloadQueueStatus.Pending, "Episode one"),
            Item("EP2", DownloadQueueStatus.Pending, "Episode two", programRuvId: 43));

        // Act
        _h.Broadcaster.Publish(new DownloadQueuedEvent(null!));
        await PassReloadDelayAsync();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.FindAll("ol .queue-row")[1].TextContent.ShouldContain("Episode two"));
    }

    [Fact]
    public async Task RemovesADiscardedItem_WhenDownloadDiscardedEventIsBroadcast()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Downloading, "Episode one"));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForElementAsync("section.panel");
        ReturnsQueue();

        // Act
        _h.Broadcaster.Publish(new DownloadDiscardedEvent(null!));
        await PassReloadDelayAsync();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find(".downloads-empty__title").TextContent.ShouldBe("The queue is empty"));
    }

    [Fact]
    public async Task ReloadsOnce_When42ItemsAreQueuedTogether()
    {
        // Arrange
        ReturnsQueue();
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForElementAsync(".downloads-empty");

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
        await cut.WaitForElementAsync(".downloads-empty");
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
        _h.Broadcaster.Publish(new DownloadDismissedEvent(null!, DownloadKind.Episode));
        await PassReloadDelayAsync();
        await WaitForQueryCallsAsync(2);
        _h.Broadcaster.Publish(new DownloadDismissedEvent(null!, DownloadKind.Episode));
        await PassReloadDelayAsync();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find(".failed-row").TextContent.ShouldContain("Episode two"));
        _logger.Entries.ShouldBe([(LogLevel.Warning, "Failed to reload the download queue")]);
    }

    [Fact]
    public async Task Panel_ShowsTheRunningDownload_WithItsPercent_WhenTheTotalSizeIsKnown()
    {
        // Arrange
        await StartRunningDownloadAsync(streamSeconds: 100, bytes: 420);
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Downloading, "Valentínusardagur") with { SeasonEpisodeLabel = "S03E09" });

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement panel = cut.Find("section.panel");
            panel.QuerySelector(".what__name")!.TextContent.ShouldBe("Show");
            panel.QuerySelector(".what__ep")!.TextContent.ShouldBe("S03E09Valentínusardagur");
            panel.QuerySelector(".panel__state")!.TextContent.ShouldBe("42%");
            panel.QuerySelector(".panel__size")!.TextContent.ShouldBe("420 B of 1000 B");
            IElement bar = panel.QuerySelector("[role='progressbar']")!;
            bar.GetAttribute("aria-label").ShouldBe("Show S03E09");
            bar.GetAttribute("aria-valuenow").ShouldBe("42");
            bar.GetAttribute("aria-valuetext").ShouldBe("42%");
        });
    }

    [Fact]
    public async Task Panel_MovesWithoutAValue_WhenTheTotalSizeIsUnknown()
    {
        // Arrange
        await StartRunningDownloadAsync(streamSeconds: null, bytes: 420);
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Downloading, "Episode one"));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement bar = cut.Find("section.panel [role='progressbar']");
            bar.HasAttribute("aria-valuenow").ShouldBeFalse();
            bar.GetAttribute("aria-valuetext").ShouldBe("420 B downloaded");
            bar.QuerySelector(".panel__fill")!.ClassList.ShouldContain("panel__fill--unknown");
            cut.Find(".panel__state").TextContent.ShouldBe("Downloading");
        });
    }

    [Fact]
    public async Task Panel_MovesWithoutAValue_BeforeTheFirstFigures()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Downloading, "Episode one"));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement bar = cut.Find("section.panel [role='progressbar']");
            bar.HasAttribute("aria-valuenow").ShouldBeFalse();
            bar.QuerySelector(".panel__fill")!.ClassList.ShouldContain("panel__fill--unknown");
        });
    }

    [Fact]
    public async Task Panel_UpdatesFromActivityChangedEvent()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Downloading, "Episode one"));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await cut.WaitForAssertionAsync(() => cut.Find(".panel__state").TextContent.ShouldBe("Downloading"));

        // Act
        await StartRunningDownloadAsync(streamSeconds: 100, bytes: 420);

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find(".panel__state").TextContent.ShouldBe("42%"));
    }

    [Fact]
    public async Task Panel_ReadsFinishingUp_WithAFullBar_OnceTheFileHasArrived()
    {
        // Arrange
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Downloading, "Episode one"));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        await StartRunningDownloadAsync(streamSeconds: 100, bytes: 420);
        await cut.WaitForAssertionAsync(() => cut.Find(".panel__state").TextContent.ShouldBe("42%"));

        // Act
        _h.FinishDownload();
        _h.Time.Advance(ActivityMonitor.ThrottleInterval);

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.Find(".panel__state").TextContent.ShouldBe("Finishing up");
            IElement bar = cut.Find("section.panel [role='progressbar']");
            bar.HasAttribute("aria-valuenow").ShouldBeFalse();
            bar.GetAttribute("aria-valuetext").ShouldBe("Finishing up");
            bar.QuerySelector(".panel__fill")!.ClassList.ShouldContain("panel__fill--finishing");
        });
    }

    [Fact]
    public async Task UpNextRows_NeverShowAPercent()
    {
        // Arrange
        await StartRunningDownloadAsync(streamSeconds: 100, bytes: 420);
        ReturnsQueue(Item("EP1", DownloadQueueStatus.Pending, "Episode one"));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.Find("ol .queue-row").TextContent.ShouldNotContain("%");
            cut.Find("section.panel--idle").TextContent.ShouldNotContain("%");
        });
    }

    private async Task StartRunningDownloadAsync(double? streamSeconds, long bytes)
    {
        DownloadQueueItem item = new DownloadQueueItemBuilder().Build();
        _h.StartDownload(item, streamSeconds);
        _h.Downloads.ReportProgress(new FfmpegProgressData(bytes, TimeSpan.FromSeconds(42)));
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

    private static DownloadQueueItemSummary Pending(string episodeRuvId, int programRuvId, string title = "Episode") =>
        Item(episodeRuvId, DownloadQueueStatus.Pending, title, programRuvId: programRuvId);

    [Fact]
    public async Task NeighbouringEpisodesOfOneProgram_ShowAsOneGroupRow()
    {
        // Arrange
        ReturnsQueue(
            Pending("A", 1) with { Duration = TimeSpan.FromMinutes(60), SeasonEpisodeLabel = "S01E03", ExpiryDate = Today().AddDays(4) },
            Pending("B", 1) with { Duration = TimeSpan.FromMinutes(60), SeasonEpisodeLabel = "S01E04", ExpiryDate = Today().AddDays(4) },
            Pending("C", 2) with { Duration = TimeSpan.FromMinutes(30) });

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement group = cut.Find(".group-row");
            group.QuerySelector(".group-row__pos")!.TextContent.ShouldBe("1–2");
            group.QuerySelector(".what__ep")!.TextContent.ShouldBe("2 episodes, starting with S01E03");
            group.QuerySelector(".group-row__length")!.TextContent.ShouldBe("2 h");
            group.QuerySelector(".group-row__blocks")!.GetAttribute("style").ShouldBe("--share: 1");
            group.QuerySelectorAll(".group-row__blocks i").Select(x => x.GetAttribute("style")).ShouldBe(["--minutes: 60", "--minutes: 60"]);
            group.QuerySelector(".group-row__expiry")!.TextContent.ShouldBe("Expires in 4 days");
            cut.FindAll("ol .queue-row").Count.ShouldBe(1);
            cut.Find("ol .queue-row .queue-row__blocks").GetAttribute("style").ShouldBe("--share: 0.25");
        });
    }

    [Fact]
    public async Task GroupRow_ShowsFirstExpiry_WhenDatesDiffer()
    {
        // Arrange
        ReturnsQueue(
            Pending("A", 1) with { ExpiryDate = Today().AddDays(10) },
            Pending("B", 1) with { ExpiryDate = Today().AddDays(7) });

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.Find(".group-row__expiry").TextContent.ShouldBe("First expires in 7 days"));
    }

    [Fact]
    public async Task GroupRow_ShowsNoExpiry_WhenNoEpisodeHasADate()
    {
        // Arrange
        ReturnsQueue(Pending("A", 1), Pending("B", 1));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find(".group-row__expiry").TextContent.ShouldBeEmpty());
    }

    [Fact]
    public async Task AProgramSplitByAnotherProgram_HasTwoRows()
    {
        // Arrange
        ReturnsQueue(Pending("A", 1), Pending("B", 2), Pending("C", 1));

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.FindAll(".group-row").ShouldBeEmpty();
            cut.FindAll("ol .queue-row").Count.ShouldBe(3);
        });
    }

    [Fact]
    public async Task Movies_FailedAndWaitingItems_NeverFold()
    {
        // Arrange
        ReturnsQueue(
            Movie("M1", "Home Alone", 1990),
            Movie("M2", "Home Alone 2", 1992),
            Item("F1", DownloadQueueStatus.Failed, "Failed one"),
            Item("F2", DownloadQueueStatus.Exhausted, "Exhausted one"),
            Item("W1", DownloadQueueStatus.Pending, "Waiting one") with { CanRun = false },
            Item("W2", DownloadQueueStatus.Pending, "Waiting two") with { CanRun = false });

        // Act
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.FindAll(".group-row").ShouldBeEmpty();
            cut.FindAll("ol .queue-row").Count.ShouldBe(2);
            cut.FindAll(".failed-row").Count.ShouldBe(2);
        });
    }

    [Fact]
    public async Task OpeningAGroup_ListsEachEpisodeInPickOrder()
    {
        // Arrange
        ReturnsQueue(
            Pending("X", 2),
            Pending("A", 1, "First") with { SeasonEpisodeLabel = "S01E03", Duration = TimeSpan.FromMinutes(7), ExpiryDate = Today().AddDays(7) },
            Pending("B", 1, "Second") with { Duration = TimeSpan.FromMinutes(7) });
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        IElement toggle = await cut.WaitForElementAsync(".group-row__toggle");
        toggle.GetAttribute("aria-expanded").ShouldBe("false");
        toggle.GetAttribute("aria-label").ShouldBe("Episodes of Show, 2");
        cut.Find("ol.group-row__episodes").HasAttribute("hidden").ShouldBeTrue();

        // Act
        await cut.InvokeAsync(() => toggle.Click());

        // Assert
        IElement list = cut.Find("ol.group-row__episodes");
        list.HasAttribute("hidden").ShouldBeFalse();
        cut.Find(".group-row__toggle").GetAttribute("aria-controls").ShouldBe(list.Id);
        cut.Find(".group-row__toggle").GetAttribute("aria-expanded").ShouldBe("true");
        list.QuerySelectorAll("li").Select(x => string.Join('|', x.Children.Select(c => c.TextContent))).ShouldBe(
        [
            "2|S01E03First|7 min|Expires in 7 days",
            "3|Second|7 min|",
        ]);
        cut.Find(".group-row .what__name").GetAttribute("href").ShouldBe("/program/1");
    }

    [Fact]
    public async Task OpenGroup_StaysOpen_WhenItsFirstEpisodeStartsDownloading()
    {
        // Arrange
        ReturnsQueue(Pending("A", 1), Pending("B", 1), Pending("C", 1));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        IElement toggle = await cut.WaitForElementAsync(".group-row__toggle");
        await cut.InvokeAsync(() => toggle.Click());
        DownloadGroupRow before = cut.FindComponent<DownloadGroupRow>().Instance;
        ReturnsQueue(Item("A", DownloadQueueStatus.Downloading, "Episode", programRuvId: 1), Pending("B", 1), Pending("C", 1));

        // Act
        _h.Broadcaster.Publish(new DownloadStartedEvent(null!));
        await PassReloadDelayAsync();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.Find(".group-row__toggle").GetAttribute("aria-expanded").ShouldBe("true");
            cut.FindComponent<DownloadGroupRow>().Instance.ShouldBeSameAs(before);
            cut.Find(".group-row__pos").TextContent.ShouldBe("1–2");
        });
    }

    [Fact]
    public async Task GroupLeftWithOneEpisode_BecomesAPlainRow_AndStaysClosedWhenItGrowsAgain()
    {
        // Arrange
        ReturnsQueue(Pending("A", 1), Pending("B", 1));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        IElement opener = await cut.WaitForElementAsync(".group-row__toggle");
        await cut.InvokeAsync(() => opener.Click());
        ReturnsQueue(Pending("B", 1));
        _h.Broadcaster.Publish(new DownloadDiscardedEvent(null!));
        await PassReloadDelayAsync();
        await cut.WaitForAssertionAsync(() =>
        {
            cut.FindAll(".group-row").ShouldBeEmpty();
            cut.FindAll("ol .queue-row").Count.ShouldBe(1);
        });
        ReturnsQueue(Pending("B", 1), Pending("C", 1));

        // Act
        _h.Broadcaster.Publish(new DownloadQueuedEvent(null!));
        await PassReloadDelayAsync();

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.Find(".group-row__toggle").GetAttribute("aria-expanded").ShouldBe("false"));
    }

    [Fact]
    public async Task GroupSplitInTwo_ShowsTwoRows_BothStillOpen()
    {
        // Arrange
        ReturnsQueue(Pending("A", 1), Pending("B", 1), Pending("C", 1), Pending("D", 1));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        IElement opener = await cut.WaitForElementAsync(".group-row__toggle");
        await cut.InvokeAsync(() => opener.Click());
        ReturnsQueue(Pending("A", 1), Pending("B", 1), Pending("X", 2), Pending("C", 1), Pending("D", 1));

        // Act
        _h.Broadcaster.Publish(new DownloadQueuedEvent(null!));
        await PassReloadDelayAsync();

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.FindAll(".group-row__toggle").Select(x => x.GetAttribute("aria-expanded")).ShouldBe(["true", "true"]));
    }

    [Fact]
    public async Task GroupWhoseFirstEpisodeIsLeftAsAPlainRow_RendersBothRows()
    {
        // Arrange
        ReturnsQueue(Pending("A", 1), Pending("B", 1), Pending("C", 1));
        IRenderedComponent<Ruvarr.Downloads.Downloads> cut = Render<Ruvarr.Downloads.Downloads>();
        IElement opener = await cut.WaitForElementAsync(".group-row__toggle");
        await cut.InvokeAsync(() => opener.Click());
        ReturnsQueue(Pending("A", 1), Pending("X", 2), Pending("B", 1), Pending("C", 1));

        // Act
        _h.Broadcaster.Publish(new DownloadQueuedEvent(null!));
        await PassReloadDelayAsync();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.FindAll("ol.downloads-list > li > .queue-row .queue-row__pos").Select(x => x.TextContent).ShouldBe(["1", "2"]);
            cut.Find(".group-row__pos").TextContent.ShouldBe("3–4");
            cut.Find(".group-row__toggle").GetAttribute("aria-expanded").ShouldBe("true");
        });
    }

    private void ReturnsQueue(params DownloadQueueItemSummary[] items) =>
        _queryHandler.Handle(Arg.Any<GetDownloadQueueQuery>(), Arg.Any<CancellationToken>())
            .Returns(items);

    private static DownloadQueueItemSummary Item(string episodeRuvId, DownloadQueueStatus status, string title, int retryCount = 1, int programRuvId = 42) =>
        new(episodeRuvId, programRuvId, "Show", title, status, null, retryCount, null, DateTime.UtcNow);

    private static DownloadQueueItemSummary Movie(string episodeRuvId, string name, int year) =>
        new(episodeRuvId, 42, "Aleinn heima", "Aleinn heima", DownloadQueueStatus.Pending, null, 0, null, DateTime.UtcNow,
            MovieName: name, MovieYear: year);

    private DateOnly Today() => DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);

    private static List<string> ButtonClasses(IElement row) =>
        [.. row.QuerySelectorAll("button").Select(b => b.ClassList.First(c => c.StartsWith("downloads-", StringComparison.Ordinal)))];
}
