using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Activity;
using Ruvarr.Dashboard.Queries.GetNeedsAttention;
using Ruvarr.Dashboard.Queries.GetPipelineHealth;
using Ruvarr.Dashboard.Queries.GetShowsFeed;
using Ruvarr.Downloads.Events;
using Ruvarr.Testing.Builders;
using Ruvarr.UnitTests.Dashboard.Queries.GetPipelineHealthHandlerTests;

using Shouldly;

namespace Ruvarr.UnitTests.Dashboard.Components;

public sealed class DashboardTests : DashboardSectionTestBase
{
    private readonly IRequestHandler<GetNeedsAttentionQuery, NeedsAttentionList> _needs;
    private readonly IRequestHandler<GetShowsFeedQuery, ShowsFeed> _feed;
    private readonly IRequestHandler<GetPipelineHealthQuery, PipelineHealth> _health;

    public DashboardTests()
    {
        _needs = Returns<GetNeedsAttentionQuery, NeedsAttentionList>(new NeedsAttentionList([]));
        _feed = Returns<GetShowsFeedQuery, ShowsFeed>(ShowsFeed.Empty(new DateOnly(2026, 12, 17)));
        _health = Returns<GetPipelineHealthQuery, PipelineHealth>(PipelineHealthStatusTests.Healthy());
    }

    [Fact]
    public void ShowsAllClearBesideTheTitle_WhenNothingNeedsYou()
    {
        // Act
        IRenderedComponent<Ruvarr.Dashboard.Components.Dashboard> cut = Render<Ruvarr.Dashboard.Components.Dashboard>();

        // Assert
        cut.WaitForAssertion(() => cut.Find(".dashboard__all-clear").TextContent.ShouldBe("All clear"), Wait);
        cut.Find(".dashboard__needs").ClassList.ShouldContain("dashboard__needs--clear");
    }

    [Fact]
    public void HidesAllClear_WhenSomethingNeedsYou()
    {
        // Arrange
        _needs.Handle(Arg.Any<GetNeedsAttentionQuery>(), Arg.Any<CancellationToken>())
            .Returns(new NeedsAttentionList([new UnmatchedEpisodesItem(1, "Konráð og Baldur", 2, null)]));

        // Act
        IRenderedComponent<Ruvarr.Dashboard.Components.Dashboard> cut = Render<Ruvarr.Dashboard.Components.Dashboard>();

        // Assert
        cut.WaitForElement(".need", Wait);
        cut.FindAll(".dashboard__all-clear").ShouldBeEmpty();
    }

    [Fact]
    public async Task ReloadsNoSection_OnDownloadProgressOrActivityTicks()
    {
        // Arrange
        IRenderedComponent<Ruvarr.Dashboard.Components.Dashboard> cut = Render<Ruvarr.Dashboard.Components.Dashboard>();
        await cut.WaitForAssertionAsync(() => cut.FindAll(".stage--healthy").Count.ShouldBe(4), Wait);

        // Act
        for (int i = 0; i < 5; i++)
        {
            Publish(new DownloadProgressUpdatedEvent());
            Publish(new ActivityChangedEvent(ActivitySnapshot.Idle));
        }

        await Task.Delay(TimeSpan.FromMilliseconds(Ruvarr.Dashboard.Components.DashboardSection<GetShowsFeedQuery, ShowsFeed>.DebounceDelayMs * 3), Xunit.TestContext.Current.CancellationToken);

        // Assert
        await _needs.Received(1).Handle(Arg.Any<GetNeedsAttentionQuery>(), Arg.Any<CancellationToken>());
        await _feed.Received(2).Handle(Arg.Any<GetShowsFeedQuery>(), Arg.Any<CancellationToken>());
        await _health.Received(1).Handle(Arg.Any<GetPipelineHealthQuery>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ReloadsTheAffectedSections_WhenADownloadFails()
    {
        // Arrange
        IRenderedComponent<Ruvarr.Dashboard.Components.Dashboard> cut = Render<Ruvarr.Dashboard.Components.Dashboard>();
        cut.WaitForAssertion(() => cut.FindAll(".stage--healthy").Count.ShouldBe(4), Wait);

        // Act
        Publish(new DownloadFailedEvent(new DownloadQueueItemBuilder().Failed("boom").Build()));

        // Assert
        cut.WaitForAssertion(() =>
        {
            _needs.Received(2).Handle(Arg.Any<GetNeedsAttentionQuery>(), Arg.Any<CancellationToken>());
            _health.Received(2).Handle(Arg.Any<GetPipelineHealthQuery>(), Arg.Any<CancellationToken>());
        }, Wait);
    }
}
