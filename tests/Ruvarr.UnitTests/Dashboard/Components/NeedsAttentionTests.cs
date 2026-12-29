using AngleSharp.Dom;

using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Dashboard;
using Ruvarr.Dashboard.Components;
using Ruvarr.Dashboard.Queries.GetNeedsAttention;
using Ruvarr.Downloads.Commands.RetryDownloadQueueItem;
using Ruvarr.Programs.Events;
using Ruvarr.Testing.Builders;
using Ruvarr.SonarrFolderCheck;
using Ruvarr.SonarrWebhook;

using Shouldly;

namespace Ruvarr.UnitTests.Dashboard.Components;

public sealed class NeedsAttentionTests : DashboardSectionTestBase
{
    [Fact]
    public void ShowsASkeleton_WhileLoading()
    {
        // Arrange
        NeverReturns<GetNeedsAttentionQuery, NeedsAttentionList>();

        // Act
        IRenderedComponent<NeedsAttention> cut = Render<NeedsAttention>();

        // Assert
        cut.Find(".needs--loading").GetAttribute("role").ShouldBe("status");
        cut.FindAll(".skeleton").Count.ShouldBe(2);
    }

    [Fact]
    public void RendersNothingAndReportsAllClear_WhenNothingNeedsAttention()
    {
        // Arrange
        Returns<GetNeedsAttentionQuery, NeedsAttentionList>(new NeedsAttentionList([]));
        bool? allClear = null;

        // Act
        IRenderedComponent<NeedsAttention> cut = Render<NeedsAttention>(p => p.Add(x => x.OnAllClearChanged, value => allClear = value));

        // Assert
        cut.WaitForAssertion(() => allClear.ShouldBe(true), Wait);
        cut.Markup.Trim().ShouldBeEmpty();
    }

    [Fact]
    public void ShowsAMatchLink_ForAProgramWhoseEpisodesWontMatch()
    {
        // Arrange
        Returns<GetNeedsAttentionQuery, NeedsAttentionList>(new NeedsAttentionList([new UnmatchedEpisodesItem(42, "Konráð og Baldur", 17, null)]));

        // Act
        IRenderedComponent<NeedsAttention> cut = Render<NeedsAttention>();

        // Assert
        IElement row = cut.WaitForElement(".need", Wait);
        row.ClassList.ShouldContain("need--waiting");
        row.QuerySelector(".need__title")!.TextContent.ShouldBe("Konráð og Baldur");
        row.QuerySelector(".need__why")!.TextContent.ShouldBe("17 episodes won't match");
        IElement match = row.QuerySelector("a.need__action")!;
        match.TextContent.ShouldBe("Match");
        match.GetAttribute("href").ShouldBe("/program/42");
        cut.Find("#needs-heading .dashboard-count").TextContent.ShouldBe("1");
    }

    private static DateOnly TodayUtc => DateOnly.FromDateTime(DateTime.UtcNow);

    [Fact]
    public void ShowsFirstExpires_ForAProgramWithSeveralUnmatchedEpisodes()
    {
        // Arrange
        Returns<GetNeedsAttentionQuery, NeedsAttentionList>(new NeedsAttentionList([new UnmatchedEpisodesItem(42, "Konráð og Baldur", 17, TodayUtc.AddDays(5))]));

        // Act
        IRenderedComponent<NeedsAttention> cut = Render<NeedsAttention>();

        // Assert
        cut.WaitForElement(".need__why", Wait).TextContent.ShouldBe("17 episodes won't match · first expires in 5 days");
    }

    [Fact]
    public void ShowsExpires_ForAProgramWithOneUnmatchedEpisode()
    {
        // Arrange
        Returns<GetNeedsAttentionQuery, NeedsAttentionList>(new NeedsAttentionList([new UnmatchedEpisodesItem(42, "Sögur úr Andabæ", 1, TodayUtc.AddDays(61))]));

        // Act
        IRenderedComponent<NeedsAttention> cut = Render<NeedsAttention>();

        // Assert
        cut.WaitForElement(".need__why", Wait).TextContent.ShouldBe("1 episode won't match · expires in 61 days");
    }

    [Fact]
    public void ShowsExpiry_OnExhaustedAndRetryingDownloads()
    {
        // Arrange
        Returns<GetNeedsAttentionQuery, NeedsAttentionList>(new NeedsAttentionList(
        [
            new DownloadExhaustedItem("ep-16", "Kraftaflan S01E16", 5, TodayUtc.AddDays(1)),
            new DownloadRetryingItem("ep-43", "Blæja III S03E43", null, TodayUtc.AddDays(-2)),
        ]));

        // Act
        IRenderedComponent<NeedsAttention> cut = Render<NeedsAttention>();

        // Assert
        cut.WaitForElements(".need__why", Wait).Select(e => e.TextContent).ToList().ShouldBe(
        [
            "Download gave up after 5 tries · expires tomorrow",
            "Download failed · retrying soon · expires today",
        ]);
    }

    [Fact]
    public void RetriesAnExhaustedDownload_AndReloads()
    {
        // Arrange
        IRequestHandler<GetNeedsAttentionQuery, NeedsAttentionList> query = Returns<GetNeedsAttentionQuery, NeedsAttentionList>(
            new NeedsAttentionList([new DownloadExhaustedItem("ep-16", "Kraftaflan S01E16", 5, null)]));
        IRequestHandler<RetryDownloadQueueItemCommand> retry = Substitute.For<IRequestHandler<RetryDownloadQueueItemCommand>>();
        retry.Handle(Arg.Any<RetryDownloadQueueItemCommand>(), Arg.Any<CancellationToken>()).Returns(RuvarrResult.Success);
        Services.AddSingleton(retry);
        IRenderedComponent<NeedsAttention> cut = Render<NeedsAttention>();
        IElement row = cut.WaitForElement(".need", Wait);
        row.ClassList.ShouldContain("need--failing");
        row.QuerySelector(".need__why")!.TextContent.ShouldBe("Download gave up after 5 tries");

        // Act
        cut.Find("button.need__action").Click();

        // Assert
        cut.WaitForAssertion(() =>
        {
            retry.Received(1).Handle(new RetryDownloadQueueItemCommand("ep-16"), Arg.Any<CancellationToken>());
            query.Received(2).Handle(Arg.Any<GetNeedsAttentionQuery>(), Arg.Any<CancellationToken>());
        }, Wait);
    }

    [Fact]
    public void ShowsWhenAFailedDownloadRetries_WithNoButton()
    {
        // Arrange
        DateTime retryAt = new(2026, 12, 17, 14, 20, 0, DateTimeKind.Utc);
        Returns<GetNeedsAttentionQuery, NeedsAttentionList>(new NeedsAttentionList([new DownloadRetryingItem("ep-43", "Blæja III S03E43", retryAt, null)]));

        // Act
        IRenderedComponent<NeedsAttention> cut = Render<NeedsAttention>();

        // Assert
        IElement row = cut.WaitForElement(".need", Wait);
        row.ClassList.ShouldContain("need--waiting");
        row.QuerySelector(".need__why")!.TextContent.ShouldBe($"Download failed · retrying at {DashboardFormat.FormatClock(retryAt, TimeProvider.System.LocalTimeZone)}");
        row.QuerySelector(".need__action").ShouldBeNull();
    }

    [Fact]
    public void NamesAFailingJobWithItsLastError_AndOpensItsStage()
    {
        // Arrange
        Returns<GetNeedsAttentionQuery, NeedsAttentionList>(new NeedsAttentionList([
            new JobFailingItem(PipelineJob.EpisodeSync, new JobFailureInfo(3, "RÚV API timed out", null)),
        ]));
        PipelineStage? shown = null;
        IRenderedComponent<NeedsAttention> cut = Render<NeedsAttention>(p => p.Add(x => x.OnShowStage, stage => shown = stage));
        IElement row = cut.WaitForElement(".need", Wait);

        // Act
        cut.Find("button.need__action").Click();

        // Assert
        row.ClassList.ShouldContain("need--failing");
        row.QuerySelector(".need__title")!.TextContent.ShouldBe("Episode sync failing");
        row.QuerySelector(".need__why")!.TextContent.Trim().ShouldBe("3 runs in a row · RÚV API timed out");
        shown.ShouldBe(PipelineStage.Ruv);
    }

    [Fact]
    public void SaysHowLongTheSyncHasStalled()
    {
        // Arrange
        Returns<GetNeedsAttentionQuery, NeedsAttentionList>(new NeedsAttentionList([
            new EpisodeSyncStalledItem(TimeSpan.FromHours(3), StallReason.Unknown, 0),
        ]));

        // Act
        IRenderedComponent<NeedsAttention> cut = Render<NeedsAttention>();

        // Assert
        cut.WaitForElement(".need__why", Wait).TextContent.Trim().ShouldBe("No completion for 3h 00m");
    }

    [Fact]
    public void LinksToSettings_WhenSonarrIsUnreachable()
    {
        // Arrange
        Returns<GetNeedsAttentionQuery, NeedsAttentionList>(new NeedsAttentionList([
            new SonarrWebhookFailingItem(SonarrWebhookStatus.SonarrUnreachable, []),
        ]));

        // Act
        IRenderedComponent<NeedsAttention> cut = Render<NeedsAttention>();

        // Assert
        IElement row = cut.WaitForElement(".need", Wait);
        row.QuerySelector(".need__why")!.TextContent.ShouldBe("Could not connect to Sonarr. Check the Sonarr URL and API key in Settings.");
        row.QuerySelector("a.need__action")!.GetAttribute("href").ShouldBe("/settings");
    }

    [Fact]
    public void NamesTheTriedUrl_WhenSonarrCannotReachRuvarr()
    {
        // Arrange
        Returns<GetNeedsAttentionQuery, NeedsAttentionList>(new NeedsAttentionList([
            new SonarrWebhookFailingItem(SonarrWebhookStatus.CallbackUnreachable, [new Uri("http://172.17.0.5:8080/api/sonarr/webhook")]),
        ]));

        // Act
        IRenderedComponent<NeedsAttention> cut = Render<NeedsAttention>();

        // Assert
        cut.WaitForElement(".need__code", Wait).TextContent.ShouldBe("http://172.17.0.5:8080/api/sonarr/webhook");
    }

    [Fact]
    public void ExplainsAFailingFolderCheck_WithTheFolder()
    {
        // Arrange
        Returns<GetNeedsAttentionQuery, NeedsAttentionList>(new NeedsAttentionList([
            new SonarrFolderCheckFailingItem(new SonarrFolderCheckResult(SonarrFolderCheckStatus.Failing, "/data/torrents/tv", DateTimeOffset.UtcNow)),
        ]));

        // Act
        IRenderedComponent<NeedsAttention> cut = Render<NeedsAttention>();

        // Assert
        cut.WaitForElement(".need__title", Wait).TextContent.ShouldBe("Sonarr can't see Ruvarr's download folder");
        cut.Find(".need__code").TextContent.ShouldBe("/data/torrents/tv");
    }

    [Fact]
    public void ReloadsWhenAnEpisodeIsUnmatched()
    {
        // Arrange
        IRequestHandler<GetNeedsAttentionQuery, NeedsAttentionList> handler = Substitute.For<IRequestHandler<GetNeedsAttentionQuery, NeedsAttentionList>>();
        handler.Handle(Arg.Any<GetNeedsAttentionQuery>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromResult(new NeedsAttentionList([new UnmatchedEpisodesItem(1, "Before", 2, null)])),
            Task.FromResult(new NeedsAttentionList([new UnmatchedEpisodesItem(2, "After", 2, null)])));
        Services.AddSingleton(handler);
        IRenderedComponent<NeedsAttention> cut = Render<NeedsAttention>();
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Before"), Wait);

        // Act
        Publish(new EpisodeUnmatchedEvent(new RuvEpisodeBuilder().Build()));

        // Assert
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("After"), Wait);
    }

    [Fact]
    public void ReloadsWhenAProgramsMatchIsRemoved()
    {
        // Arrange
        IRequestHandler<GetNeedsAttentionQuery, NeedsAttentionList> handler = Substitute.For<IRequestHandler<GetNeedsAttentionQuery, NeedsAttentionList>>();
        handler.Handle(Arg.Any<GetNeedsAttentionQuery>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromResult(new NeedsAttentionList([new UnmatchedEpisodesItem(1, "Before", 2, null)])),
            Task.FromResult(new NeedsAttentionList([new UnmatchedEpisodesItem(2, "After", 2, null)])));
        Services.AddSingleton(handler);
        IRenderedComponent<NeedsAttention> cut = Render<NeedsAttention>();
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Before"), Wait);

        // Act
        Publish(new ProgramUnmatchedEvent(1, "Before"));

        // Assert
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("After"), Wait);
    }
}
