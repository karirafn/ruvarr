using System.Reflection;

using AngleSharp.Dom;

using Bunit;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

using Ruvarr.Abstractions;
using Ruvarr.Activity;
using Ruvarr.Components.Layout;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Jobs;
using Ruvarr.LibraryCheck;
using Ruvarr.ProgramRefreshQueue;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;
using Ruvarr.UnitTests.Activity;

using Shouldly;

namespace Ruvarr.UnitTests.Components.Layout;

public sealed class ToastHostTests : BunitContext
{
    // Snapshots reach the host on the broadcaster's reader thread, which a loaded test run can delay.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private readonly ActivityHarness _h = new();

    public ToastHostTests()
    {
        Services.AddSingleton(_h.Monitor);
        Services.AddSingleton<IDomainEventBroadcaster>(_h.Broadcaster);
        Services.AddSingleton<TimeProvider>(_h.Time);
        Services.AddScoped<ToastDismissals>();
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _h.DisposeAsync();
    }

    [Fact]
    public void RendersInteractivelyWithoutPrerendering()
    {
        // Act
        RenderModeAttribute? attribute = typeof(ToastHost).GetCustomAttribute<RenderModeAttribute>();

        // Assert
        attribute.ShouldNotBeNull();
        attribute.Mode.ShouldBeOfType<InteractiveServerRenderMode>().Prerender.ShouldBeFalse();
    }

    [Fact]
    public void DownloadUnderTwoSeconds_ShowsNoToast()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();

        // Act
        _h.StartDownload(new DownloadQueueItemBuilder().Build(), streamSeconds: null);
        _h.Time.Advance(TimeSpan.FromSeconds(1));

        // Assert
        cut.FindAll(".toast").ShouldBeEmpty();
    }

    [Fact]
    public void DownloadOfKnownSize_ShowsPercentRateAndTimeLeft()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        _h.StartDownload(Item("Kraftaflan", "S01E16"), streamSeconds: 100);

        // Act
        Report(40_000_000);
        _h.Time.Advance(TimeSpan.FromSeconds(1));
        Report(42_000_000);
        _h.Time.Advance(TimeSpan.FromSeconds(2));

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () =>
        {
            IElement toast = cut.Find(".toast");
            toast.QuerySelector(".toast__title")!.TextContent.ShouldBe("Kraftaflan S01E16");
            toast.QuerySelector(".toast__meta")!.TextContent.ShouldBe("42% · 1.9 MB/s · <1 min left");
            IElement bar = toast.QuerySelector("[role=progressbar]")!;
            bar.GetAttribute("aria-valuenow").ShouldBe("42");
            bar.GetAttribute("aria-valuetext").ShouldBe("42%, <1 min left");
            toast.QuerySelector("a.toast__link")!.GetAttribute("href").ShouldBe("/downloads");
        });
    }

    [Fact]
    public void DownloadWithMoreBytesThanItsEstimate_StopsAtNinetyNinePercent()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        _h.StartDownload(Item("Kraftaflan", "S01E16"), streamSeconds: 100);

        // Act
        Report(120_000_000);
        _h.Time.Advance(TimeSpan.FromSeconds(3));

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () =>
        {
            IElement toast = cut.Find(".toast");
            toast.QuerySelector(".toast__meta")!.TextContent.ShouldStartWith("99%");
            toast.QuerySelector("[role=progressbar]")!.GetAttribute("aria-valuenow").ShouldBe("99");
        });
    }

    [Fact]
    public void FinishingDownload_ShowsFinishingUpWithAFullBar()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        _h.StartDownload(Item("Kraftaflan", "S01E16"), streamSeconds: 100);
        Report(60_000_000);
        _h.Time.Advance(TimeSpan.FromSeconds(3));

        // Act
        _h.FinishDownload();
        _h.Time.Advance(TimeSpan.FromSeconds(1));

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () =>
        {
            IElement toast = cut.Find(".toast--running");
            toast.QuerySelector(".toast__title")!.TextContent.ShouldBe("Kraftaflan S01E16");
            toast.QuerySelector(".toast__meta")!.TextContent.ShouldBe("Finishing up");
            IElement bar = toast.QuerySelector("[role=progressbar]")!;
            bar.GetAttribute("aria-valuenow").ShouldBe("100");
            bar.GetAttribute("aria-valuetext").ShouldBe("Finishing up");
            toast.QuerySelector("a.toast__link")!.GetAttribute("href").ShouldBe("/downloads");
            cut.Find("[role=status]").TextContent.ShouldBe("Finishing up Kraftaflan S01E16");
        });
    }

    [Fact]
    public void FinishingToast_IsHiddenWithItsRun()
    {
        // Act
        Toast toast = Toast.From(new DownloadFinishing(new ActivityRunId("download-1"), "Kraftaflan S01E16"), TimeZoneInfo.Utc);

        // Assert
        toast.Key.ShouldBe("download-1:finishing");
        toast.DismissKey.ShouldBe("download-1");
    }

    [Fact]
    public void DownloadOfUnknownSize_ShowsBytesWithAnIndeterminateBar()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        _h.StartDownload(Item("Kraftaflan", "S01E16"), streamSeconds: null);

        // Act
        Report(118 * 1024 * 1024);
        _h.Time.Advance(TimeSpan.FromSeconds(3));

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () =>
        {
            IElement toast = cut.Find(".toast");
            toast.QuerySelector(".toast__meta")!.TextContent.ShouldBe("118.0 MB");
            IElement bar = toast.QuerySelector("[role=progressbar]")!;
            bar.HasAttribute("aria-valuenow").ShouldBeFalse();
            bar.GetAttribute("aria-valuetext").ShouldBe("118.0 MB downloaded");
            toast.QuerySelector(".toast__fill--indeterminate").ShouldNotBeNull();
        });
    }

    [Fact]
    public void LibraryCheckRunning_ShowsEpisodesCheckedAndLinksToTheCheck()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();

        // Act
        _h.Monitor.OnLibraryCheckChanged(new LibraryCheckState.Running("library-check-1", 84, 200, []));

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () =>
        {
            IElement toast = cut.Find(".toast");
            toast.QuerySelector(".toast__title")!.TextContent.ShouldBe("Checking library");
            toast.QuerySelector(".toast__meta")!.TextContent.ShouldBe("84 of 200 episodes");
            toast.QuerySelector("[role=progressbar]")!.GetAttribute("aria-valuenow").ShouldBe("42");
            toast.QuerySelector("a.toast__link")!.GetAttribute("href").ShouldBe("/library-check");
        });
    }

    [Fact]
    public void LibraryCheckFailed_ShowsTheReason()
    {
        // Arrange
        NavigateTo("/downloads");
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();

        // Act
        _h.Monitor.OnLibraryCheckChanged(new LibraryCheckState.Failed("library-check-1", "Sonarr could not be reached"));

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () =>
        {
            IElement toast = cut.Find(".toast");
            toast.QuerySelector(".toast__title")!.TextContent.ShouldBe("Library check failed");
            toast.QuerySelector(".toast__meta")!.TextContent.ShouldBe("Sonarr could not be reached · open Library check");
        });
    }

    [Fact]
    public void SyncRunning_ShowsProgramsDoneOfTotalAndTimeLeft()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        _h.EnqueueSync(1, 2, 3, 4);
        _h.Time.Advance(TimeSpan.FromSeconds(60));

        // Act
        _h.CompleteSync(1);
        _h.Time.Advance(TimeSpan.FromSeconds(1));

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () =>
        {
            IElement toast = cut.Find(".toast");
            toast.QuerySelector(".toast__title")!.TextContent.ShouldBe("Syncing RÚV episodes");
            toast.QuerySelector(".toast__meta")!.TextContent.ShouldBe("1 of 4 programs · 4 min left");
            toast.QuerySelector("[role=progressbar]")!.GetAttribute("aria-valuenow").ShouldBe("25");
            toast.QuerySelector("a.toast__link")!.GetAttribute("href").ShouldBe("/");
        });
    }

    [Fact]
    public void DownloadDone_ShowsGreenSentToSonarrThenLeavesAfterFourSeconds()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        DownloadQueueItem item = Item("Kraftaflan", "S01E16");
        _h.StartDownload(item, streamSeconds: null);
        Report(612L * 1024 * 1024);
        _h.Time.Advance(TimeSpan.FromSeconds(151));

        // Act
        _h.CompleteDownload(item);

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () =>
        {
            IElement toast = cut.Find(".toast--done");
            toast.QuerySelector(".toast__title")!.TextContent.ShouldBe("Kraftaflan S01E16 sent to Sonarr");
            toast.QuerySelector(".toast__meta")!.TextContent.ShouldBe("Downloaded 612.0 MB in 2 min 31 s");
        });
        _h.Time.Advance(TimeSpan.FromSeconds(5));
        AssertLeavesOnceTheFadeEnds(cut);
    }

    [Fact]
    public async Task HoveringADoneToast_PausesItsTimer()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        DownloadQueueItem item = Item("Kraftaflan", "S01E16");
        _h.StartDownload(item, streamSeconds: null);
        _h.Time.Advance(TimeSpan.FromSeconds(5));
        _h.CompleteDownload(item);
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () => cut.Find(".toast--done"));

        // Act
        await cut.InvokeAsync(() => cut.Find(".toast").MouseEnterAsync(new()));
        _h.Time.Advance(TimeSpan.FromSeconds(30));

        // Assert
        cut.FindAll(".toast--done").Count.ShouldBe(1);
        await cut.InvokeAsync(() => cut.Find(".toast").MouseLeaveAsync(new()));
        _h.Time.Advance(TimeSpan.FromSeconds(5));
        AssertLeavesOnceTheFadeEnds(cut);
    }

    [Fact]
    public async Task FocusingADoneToast_PausesItsTimer()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        DownloadQueueItem item = Item("Kraftaflan", "S01E16");
        _h.StartDownload(item, streamSeconds: null);
        _h.Time.Advance(TimeSpan.FromSeconds(5));
        _h.CompleteDownload(item);
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () => cut.Find(".toast--done"));

        // Act
        await cut.InvokeAsync(() => cut.Find(".toast").FocusInAsync(new()));
        _h.Time.Advance(TimeSpan.FromSeconds(30));

        // Assert
        cut.FindAll(".toast--done").Count.ShouldBe(1);
    }

    [Fact]
    public async Task SyncDone_ShowsProgramAndNewEpisodeCounts()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        await _h.SeedEpisodesAsync(12);
        _h.EnqueueSync(1, 2, 3);
        _h.Time.Advance(TimeSpan.FromSeconds(5));
        _h.CompleteSync(1);
        _h.CompleteSync(2);

        // Act
        _h.CompleteSync(3);
        await ActivityHarness.WaitForAsync(() => _h.Monitor.Current.Sync as SyncDone);
        _h.Time.Advance(TimeSpan.FromSeconds(1));

        // Assert
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () =>
        {
            IElement toast = cut.Find(".toast--done");
            toast.QuerySelector(".toast__title")!.TextContent.ShouldBe("Synced 3 programs");
            toast.QuerySelector(".toast__meta")!.TextContent.ShouldBe("12 new episodes");
        });
    }

    [Fact]
    public void DownloadFailed_ShowsRedToastWithRetryTimeAndLinkToDownloads()
    {
        // Arrange
        NavigateTo("/downloads");
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        DownloadQueueItem item = Item("Kraftaflan", "S01E16");
        _h.Monitor.OnDownloadStarted(item);

        // Act
        _h.FailDownload(item, "ffmpeg failed");

        // Assert
        string retryAt = DateTime.SpecifyKind(item.NextRetryAt!.Value, DateTimeKind.Utc).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        cut.WaitForAssertion(timeout: Wait, assertion: () =>
        {
            IElement toast = cut.Find(".toast--failed");
            toast.QuerySelector(".toast__title")!.TextContent.ShouldBe("Kraftaflan S01E16 failed");
            toast.QuerySelector(".toast__meta")!.TextContent.ShouldBe($"Retrying at {retryAt} · open Downloads");
            toast.QuerySelector("a.toast__link")!.GetAttribute("href").ShouldBe("/downloads");
            toast.QuerySelector("[role=progressbar]").ShouldBeNull();
        });
    }

    [Fact]
    public void DownloadExhausted_ShowsTriesUsed()
    {
        // Arrange
        NavigateTo("/downloads");
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        DownloadQueueItem item = new DownloadQueueItemBuilder().WithEpisode(Episode("Kraftaflan", "S01E16")).Exhausted().Build();

        // Act
        _h.Monitor.OnDownloadFailed(item);

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () => cut.Find(".toast--failed .toast__meta").TextContent
            .ShouldBe($"Gave up after {item.RetryCount} tries · open Downloads"));
    }

    [Fact]
    public void FailedToast_StaysUntilTheRetryStartsThenRunsAgain()
    {
        // Arrange
        NavigateTo("/downloads");
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        DownloadQueueItem item = Item("Kraftaflan", "S01E16");
        _h.Monitor.OnDownloadStarted(item);
        _h.FailDownload(item, "ffmpeg failed");
        _h.Time.Advance(TimeSpan.FromMinutes(10));
        cut.WaitForAssertion(timeout: Wait, assertion: () => cut.Find(".toast--failed"));

        // Act
        _h.StartDownload(item, streamSeconds: null);
        _h.Time.Advance(TimeSpan.FromSeconds(3));

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () =>
        {
            cut.FindAll(".toast--failed").ShouldBeEmpty();
            cut.Find(".toast--running .toast__title").TextContent.ShouldBe("Kraftaflan S01E16");
        });
    }

    [Fact]
    public void SyncFailing_ShowsRunsInARowAndLinksToDashboard()
    {
        // Arrange
        NavigateTo("/downloads");
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        _h.JobOutcomes.RecordFailure(nameof(RuvEpisodesSyncJob), "boom");
        _h.JobOutcomes.RecordFailure(nameof(RuvEpisodesSyncJob), "boom");
        _h.JobOutcomes.RecordFailure(nameof(RuvEpisodesSyncJob), "boom");

        // Act
        _h.Time.Advance(TimeSpan.FromSeconds(60));

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () =>
        {
            IElement toast = cut.Find(".toast--failed");
            toast.QuerySelector(".toast__title")!.TextContent.ShouldBe("Episode sync failing");
            toast.QuerySelector(".toast__meta")!.TextContent.ShouldBe("3 runs in a row · open Dashboard");
            toast.QuerySelector("a.toast__link")!.GetAttribute("href").ShouldBe("/");
        });
    }

    [Fact]
    public void SyncStalled_ShowsTimeSinceTheLastFinishedSync()
    {
        // Arrange
        NavigateTo("/downloads");
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();

        // Act
        _h.Time.Advance(TimeSpan.FromHours(3));

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () =>
        {
            IElement toast = cut.Find(".toast--failed");
            toast.QuerySelector(".toast__title")!.TextContent.ShouldBe("Episode sync stalled");
            toast.QuerySelector(".toast__meta")!.TextContent.ShouldBe("No sync finished in 3 h 0 min · open Dashboard");
        });
    }

    [Fact]
    public void SyncStalledWhileProgramRefreshFails_NamesTheUpstreamFailure()
    {
        // Arrange
        NavigateTo("/downloads");
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        _h.JobOutcomes.RecordFailure(nameof(RuvProgramRefreshJob), "boom");
        _h.JobOutcomes.RecordFailure(nameof(RuvProgramRefreshJob), "boom");

        // Act
        _h.Time.Advance(TimeSpan.FromHours(3));

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () => cut.Find(".toast--failed .toast__meta").TextContent
            .ShouldBe("Program refresh failing 2 runs in a row · open Dashboard"));
    }

    [Fact]
    public async Task HidingARunningToast_HidesThatRunButNotItsFailure()
    {
        // Arrange
        NavigateTo("/downloads");
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        DownloadQueueItem item = Item("Kraftaflan", "S01E16");
        _h.StartDownload(item, streamSeconds: null);
        _h.Time.Advance(TimeSpan.FromSeconds(3));
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () => cut.Find(".toast--running"));

        // Act
        await cut.InvokeAsync(() => cut.Find(".toast__x").ClickAsync(new()));

        // Assert
        cut.FindAll(".toast").ShouldBeEmpty();
        _h.FailDownload(item, "ffmpeg failed");
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () => cut.Find(".toast--failed"));
    }

    [Fact]
    public async Task HiddenRun_StaysHiddenForANewHostInTheSameCircuit()
    {
        // Arrange
        IRenderedComponent<ToastHost> first = Render<ToastHost>();
        _h.StartDownload(Item("Kraftaflan", "S01E16"), streamSeconds: null);
        _h.Time.Advance(TimeSpan.FromSeconds(3));
        await first.WaitForAssertionAsync(timeout: Wait, assertion: () => first.Find(".toast--running"));
        await first.InvokeAsync(() => first.Find(".toast__x").ClickAsync(new()));

        // Act
        IRenderedComponent<ToastHost> second = Render<ToastHost>();

        // Assert
        second.FindAll(".toast").ShouldBeEmpty();
    }

    [Fact]
    public async Task NextRunAfterAHiddenOne_ShowsAgain()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        DownloadQueueItem first = Item("Kraftaflan", "S01E16");
        _h.StartDownload(first, streamSeconds: null);
        _h.Time.Advance(TimeSpan.FromSeconds(3));
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () => cut.Find(".toast--running"));
        await cut.InvokeAsync(() => cut.Find(".toast__x").ClickAsync(new()));
        _h.CompleteDownload(first);
        _h.Time.Advance(TimeSpan.FromSeconds(10));

        // Act
        _h.StartDownload(Item("Kraftaflan", "S01E17"), streamSeconds: null);
        _h.Time.Advance(TimeSpan.FromSeconds(3));

        // Assert
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () => cut.Find(".toast--running .toast__title").TextContent.ShouldBe("Kraftaflan S01E17"));
    }

    [Fact]
    public async Task LiveRegion_AnnouncesTheStartButNotProgressTicks()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        _h.StartDownload(Item("Kraftaflan", "S01E16"), streamSeconds: 100);
        _h.Time.Advance(TimeSpan.FromSeconds(3));
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () => cut.Find("[role=status]").TextContent.ShouldBe("Downloading Kraftaflan S01E16"));
        int renders = cut.RenderCount;

        // Act
        Report(50_000_000);
        _h.Time.Advance(TimeSpan.FromSeconds(2));

        // Assert
        await cut.WaitForStateAsync(() => cut.RenderCount > renders, Wait);
        IElement status = cut.Find("[role=status]");
        status.GetAttribute("aria-live").ShouldBe("polite");
        status.TextContent.ShouldBe("Downloading Kraftaflan S01E16");
        cut.Find(".toast").QuerySelector("[aria-live]").ShouldBeNull();
    }

    [Fact]
    public void LiveRegion_AnnouncesTheFailure()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        DownloadQueueItem item = new DownloadQueueItemBuilder().WithEpisode(Episode("Kraftaflan", "S01E16")).Exhausted().Build();

        // Act
        _h.Monitor.OnDownloadFailed(item);

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () => cut.Find("[role=status]").TextContent
            .ShouldBe($"Kraftaflan S01E16 failed. Gave up after {item.RetryCount} tries"));
    }

    [Fact]
    public async Task LiveRegion_ClearsWhenTheAnnouncedToastLeaves()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        _h.EnqueueSync(1);
        _h.Time.Advance(TimeSpan.FromSeconds(3));
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () => cut.Find("[role=status]").TextContent.ShouldBe("Syncing RÚV episodes"));

        // Act
        _h.CompleteSync(1);
        await ActivityHarness.WaitForAsync(() => _h.Monitor.Current.Sync is null ? string.Empty : null);
        _h.Time.Advance(TimeSpan.FromSeconds(1));

        // Assert
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () =>
        {
            cut.FindAll(".toast").ShouldBeEmpty();
            cut.Find("[role=status]").TextContent.ShouldBeEmpty();
        });
    }

    private void NavigateTo(string path) => Services.GetRequiredService<NavigationManager>().NavigateTo(path);

    [Theory]
    [InlineData("/")]
    [InlineData("/?x=1")]
    [InlineData("/#top")]
    public void FailureToast_IsNotRenderedOnTheDashboard(string path)
    {
        // Arrange
        NavigateTo(path);
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        DownloadQueueItem item = new DownloadQueueItemBuilder().WithEpisode(Episode("Kraftaflan", "S01E16")).Exhausted().Build();

        // Act
        _h.Monitor.OnDownloadFailed(item);

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () => cut.Find("[role=status]").TextContent.ShouldNotBeEmpty());
        cut.FindAll(".toast--failed").ShouldBeEmpty();
    }

    [Fact]
    public void FailureToast_AppearsOnAnotherPageAndHidesAgainOnReturningToTheDashboard()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        _h.Monitor.OnDownloadFailed(new DownloadQueueItemBuilder().WithEpisode(Episode("Kraftaflan", "S01E16")).Exhausted().Build());
        cut.WaitForAssertion(timeout: Wait, assertion: () => cut.Find("[role=status]").TextContent.ShouldNotBeEmpty());

        // Act & Assert
        NavigateTo("/downloads");
        cut.WaitForAssertion(timeout: Wait, assertion: () => cut.FindAll(".toast--failed").Count.ShouldBe(1));
        NavigateTo("/");
        cut.WaitForAssertion(timeout: Wait, assertion: () => cut.FindAll(".toast--failed").ShouldBeEmpty());
    }

    [Fact]
    public void RunningToast_IsRenderedOnTheDashboard()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();

        // Act
        _h.StartDownload(Item("Kraftaflan", "S01E16"), streamSeconds: null);
        _h.Time.Advance(TimeSpan.FromSeconds(3));

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () => cut.FindAll(".toast--running").Count.ShouldBe(1));
    }

    [Fact]
    public void FailureAnnouncedOnTheDashboard_IsNotAnnouncedAgainOnAnotherPage()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        _h.Monitor.OnDownloadFailed(new DownloadQueueItemBuilder().WithEpisode(Episode("Kraftaflan", "S01E16")).Exhausted().Build());
        cut.WaitForAssertion(timeout: Wait, assertion: () => cut.Find("[role=status]").TextContent.ShouldNotBeEmpty());
        string announcement = cut.Find("[role=status]").TextContent;

        // Act
        NavigateTo("/downloads");

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () => cut.FindAll(".toast--failed").Count.ShouldBe(1));
        cut.Find("[role=status]").TextContent.ShouldBe(announcement);
    }

    [Fact]
    public void FailureLeftOutOnTheDashboard_IsNotDismissed()
    {
        // Arrange
        NavigateTo("/");
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        _h.Monitor.OnDownloadFailed(new DownloadQueueItemBuilder().WithEpisode(Episode("Kraftaflan", "S01E16")).Exhausted().Build());
        cut.WaitForAssertion(timeout: Wait, assertion: () => cut.Find("[role=status]").TextContent.ShouldNotBeEmpty());

        // Act
        cut.FindAll(".toast--failed").ShouldBeEmpty();
        NavigateTo("/downloads");

        // Assert
        cut.WaitForAssertion(timeout: Wait, assertion: () => cut.FindAll(".toast--failed").Count.ShouldBe(1));
    }

    // The host re-arms its timer from the renderer's thread, so the clock keeps moving until the fade ends.
    private void AssertLeavesOnceTheFadeEnds(IRenderedComponent<ToastHost> cut) => cut.WaitForAssertion(timeout: Wait, assertion: () =>
    {
        _h.Time.Advance(TimeSpan.FromMilliseconds(250));
        cut.FindAll(".toast").ShouldBeEmpty();
    });

    // One second of the stream is written per megabyte, so a 100 s stream totals 100 MB.
    private void Report(long bytes)
    {
        _h.Downloads.ReportProgress(new FfmpegProgressData(bytes, TimeSpan.FromSeconds(bytes / 1_000_000.0)));
        _h.Monitor.OnDownloadProgress();
    }

    private static DownloadQueueItem Item(string programName, string title) =>
        new DownloadQueueItemBuilder().WithEpisode(Episode(programName, title)).Build();

    // Unmatched episodes fall back to their title, so the title stands in for SxxEyy here.
    private static RuvEpisode Episode(string programName, string title) => new RuvEpisodeBuilder()
        .WithProgram(new RuvProgramBuilder().WithName(programName).Build())
        .WithTitle(title)
        .Build();

    [Fact]
    public async Task RefreshOfOneProgram_ShowsAtOnceWhileCheckingRuvThenTvdb()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        await _h.SeedProgramAsync(1001, "Kraftaflan", matched: true, "a", "b");

        // Act
        await _h.RefreshAsync(1001);

        // Assert
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () =>
        {
            IElement toast = cut.Find(".toast--running");
            toast.QuerySelector(".toast__title")!.TextContent.ShouldBe("Refreshing Kraftaflan");
            toast.QuerySelector(".toast__meta")!.TextContent.ShouldBe("Checking RÚV");
            toast.QuerySelector(".toast__fill--indeterminate").ShouldNotBeNull();
            toast.QuerySelector("a.toast__link")!.GetAttribute("href").ShouldBe("/program/1001");
        });
        _h.Time.Advance(TimeSpan.FromSeconds(1));
        _h.CompleteSync(1001);
        _h.Time.Advance(TimeSpan.FromSeconds(1));
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () =>
            cut.Find(".toast--running .toast__meta").TextContent.ShouldBe("Checking TVDB"));
    }

    [Fact]
    public async Task RefreshOfSeveralPrograms_ShowsProgramsDoneOfTotal()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        await _h.SeedProgramAsync(1, "Kraftaflan", matched: false, "a");
        await _h.SeedProgramAsync(2, "Landinn", matched: false, "b");
        await _h.RefreshAsync(1);
        await _h.RefreshAsync(2);

        // Act
        _h.CompleteSync(1);
        _h.Time.Advance(TimeSpan.FromSeconds(1));

        // Assert
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () =>
        {
            IElement toast = cut.Find(".toast--running");
            toast.QuerySelector(".toast__title")!.TextContent.ShouldBe("Refreshing 2 programs");
            toast.QuerySelector(".toast__meta")!.TextContent.ShouldBe("1 of 2 programs");
            toast.QuerySelector("[role=progressbar]")!.GetAttribute("aria-valuenow").ShouldBe("50");
            toast.QuerySelector("a.toast__link")!.GetAttribute("href").ShouldBe("/programs");
        });
    }

    [Fact]
    public async Task FinishedRefresh_ShowsItsChangesThenLeaves()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        await _h.SeedProgramAsync(1001, "Kraftaflan", matched: false, "a", "b");
        await _h.RefreshAsync(1001);
        await _h.ChangeProgramAsync(1001, p =>
            p.TryAddEpisode("c", new Uri("http://ruv.is/c"), "Þáttur c", string.Empty, DateTime.UtcNow, TimeSpan.FromMinutes(30)));

        // Act
        _h.CompleteSync(1001);
        _h.CompleteSeriesLookup(1001);
        await ActivityHarness.WaitForAsync(() => _h.Monitor.Current.Refresh as RefreshDone);
        _h.Time.Advance(TimeSpan.FromSeconds(1));

        // Assert
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () =>
        {
            IElement toast = cut.Find(".toast--done");
            toast.QuerySelector(".toast__title")!.TextContent.ShouldBe("Refreshed Kraftaflan");
            toast.QuerySelector(".toast__meta")!.TextContent.ShouldBe("1 new episode");
            toast.QuerySelector("a.toast__link")!.GetAttribute("href").ShouldBe("/program/1001");
            cut.Find("[role=status]").TextContent.ShouldBe("Refreshed Kraftaflan. 1 new episode");
        });
        _h.Time.Advance(ActivityMonitor.DoneWindow + TimeSpan.FromSeconds(1));
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () => cut.FindAll(".toast").ShouldBeEmpty());
    }

    [Fact]
    public async Task RefreshOfAProgramRuvNoLongerHas_SaysSoAndLinksToPrograms()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        await _h.SeedProgramAsync(1001, "Kraftaflan", matched: false, "a");
        await _h.RefreshAsync(1001);
        await _h.ChangeAsync(db => db.Set<RuvProgram>().Remove(db.Set<RuvProgram>().Single(p => p.RuvId == 1001)));

        // Act
        _h.CompleteSync(1001);
        await ActivityHarness.WaitForAsync(() => _h.Monitor.Current.Refresh as RefreshGone);
        _h.Time.Advance(TimeSpan.FromSeconds(1));

        // Assert
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () =>
        {
            IElement toast = cut.Find(".toast--done");
            toast.QuerySelector(".toast__meta")!.TextContent.ShouldBe("No longer on RÚV");
            toast.QuerySelector("a.toast__link")!.GetAttribute("href").ShouldBe("/programs");
        });
    }

    [Fact]
    public async Task FailedRefresh_ShowsTheFailedCheckUntilHidden()
    {
        // Arrange
        NavigateTo("/programs");
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        await _h.SeedProgramAsync(1001, "Kraftaflan", matched: true, "a", "b");
        await _h.RefreshAsync(1001);
        _h.CompleteSync(1001);

        // Act
        _h.RefreshFailures.Record(1001, RefreshStep.Tvdb);
        _h.CompleteEpisodeLookup(1001);
        await ActivityHarness.WaitForAsync(() => _h.Monitor.Current.Refresh as RefreshFailed);
        _h.Time.Advance(TimeSpan.FromMinutes(1));

        // Assert
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () =>
        {
            IElement toast = cut.Find(".toast--failed");
            toast.QuerySelector(".toast__title")!.TextContent.ShouldBe("Refreshing Kraftaflan failed");
            toast.QuerySelector(".toast__meta")!.TextContent.ShouldBe("The TVDB check failed");
            toast.QuerySelector("[role=progressbar]").ShouldBeNull();
        });
        await cut.Find(".toast--failed .toast__x").ClickAsync(new MouseEventArgs());
        cut.FindAll(".toast").ShouldBeEmpty();
    }

    [Fact]
    public async Task RefreshAndEpisodeSync_ShowTwoToasts()
    {
        // Arrange
        IRenderedComponent<ToastHost> cut = Render<ToastHost>();
        await _h.SeedProgramAsync(1001, "Kraftaflan", matched: false, "a");
        _h.EnqueueSync(5, 6);
        _h.Time.Advance(TimeSpan.FromSeconds(2));

        // Act
        await _h.RefreshAsync(1001);
        _h.Time.Advance(TimeSpan.FromSeconds(1));

        // Assert
        await cut.WaitForAssertionAsync(timeout: Wait, assertion: () =>
            cut.FindAll(".toast--running .toast__title").Select(t => t.TextContent).ShouldBe(["Syncing RÚV episodes", "Refreshing Kraftaflan"], ignoreOrder: true));
    }

    [Theory]
    [InlineData(0, 0, 0, 0, 0, "No changes")]
    [InlineData(1, 0, 0, 0, 0, "1 TVDB series found")]
    [InlineData(0, 1, 1, 1, 1, "1 new episode · 1 new match · 1 match cleared · 1 episode removed")]
    [InlineData(2, 3, 4, 5, 6, "2 TVDB series found · 3 new episodes · 4 new matches · 5 matches cleared · 6 episodes removed")]
    [InlineData(0, 0, 0, 4, 0, "4 matches cleared")]
    public void DoneRefreshToast_JoinsTheNonZeroCountsInOrder(int seriesFound, int newEpisodes, int newMatches, int matchesCleared, int episodesRemoved, string meta)
    {
        // Arrange
        RefreshChanges changes = new(seriesFound, newEpisodes, newMatches, matchesCleared, episodesRemoved);

        // Act
        Toast toast = Toast.From(new RefreshDone(new ActivityRunId("refresh-1"), new RefreshOfSeveral(3), changes));

        // Assert
        toast.Title.ShouldBe("Refreshed 3 programs");
        toast.Meta.ShouldBe(meta);
        toast.Tone.ShouldBe(ToastTone.Done);
        toast.Href.ShouldBe("/programs");
    }

    [Fact]
    public void DoneRefreshToastWithoutCounts_SaysFinished()
    {
        // Act
        Toast toast = Toast.From(new RefreshDone(new ActivityRunId("refresh-1"), new RefreshOfOne(1001, "Kraftaflan"), Changes: null));

        // Assert
        toast.Meta.ShouldBe("Finished");
    }

    [Theory]
    [InlineData(true, false, true, 0, "The RÚV check failed")]
    [InlineData(false, true, true, 2, "The TVDB check failed · 2 new episodes")]
    [InlineData(true, true, false, 0, "The RÚV and TVDB checks failed")]
    public void FailedRefreshToast_NamesTheFailedChecksThenTheCounts(bool ruvFailed, bool tvdbFailed, bool countsKnown, int newEpisodes, string meta)
    {
        // Arrange
        RefreshChanges? changes = countsKnown ? RefreshChanges.None with { NewEpisodes = newEpisodes } : null;

        // Act
        Toast toast = Toast.From(new RefreshFailed(
            new ActivityRunId("refresh-1"), new RefreshOfSeveral(5), 2, new RefreshStepFailures(ruvFailed, tvdbFailed), changes));

        // Assert
        toast.Title.ShouldBe("Refreshing 2 of 5 programs failed");
        toast.Meta.ShouldBe(meta);
        toast.Tone.ShouldBe(ToastTone.Failed);
        toast.Icon.ShouldBe(ToastIcon.Warning);
        toast.DismissKey.ShouldBe("refresh-1:failed");
    }
}
