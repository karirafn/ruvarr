using AngleSharp.Dom;

using Bunit;

using Ruvarr.Dashboard.Components;
using Ruvarr.Dashboard.Queries.GetShowsFeed;

using Shouldly;

namespace Ruvarr.UnitTests.Dashboard.Components;

public sealed class NewOnRuvTests : DashboardSectionTestBase
{
    private static readonly DateOnly Today = new(2026, 12, 17);

    [Fact]
    public void ShowsASkeleton_WhileLoading()
    {
        // Arrange
        NeverReturns<GetShowsFeedQuery, ShowsFeed>();

        // Act
        IRenderedComponent<NewOnRuv> cut = Render<NewOnRuv>();

        // Assert
        cut.Find(".rail__loading").GetAttribute("role").ShouldBe("status");
    }

    [Fact]
    public void ShowsTheEmptyState_WhenNothingIsNew()
    {
        // Arrange
        Returns<GetShowsFeedQuery, ShowsFeed>(ShowsFeed.Empty(Today));

        // Act
        IRenderedComponent<NewOnRuv> cut = Render<NewOnRuv>();

        // Assert
        cut.WaitForElement(".dashboard-empty", Wait).TextContent.ShouldBe("Nothing new on RÚV this week");
    }

    [Fact]
    public void RendersEachProgramAsALinkedTile_WithItsKindAndAction()
    {
        // Arrange
        Returns<GetShowsFeedQuery, ShowsFeed>(Feed(
            new NewProgram(1, "Jonas Kaufmann", null, false, NewProgramAction.Match),
            new NewProgram(2, "Paradísarheimt", new Uri("https://myndir.ruv.is/2"), true, NewProgramAction.AddToSonarr),
            new NewProgram(3, "Elixír", null, true, NewProgramAction.None)));

        // Act
        IRenderedComponent<NewOnRuv> cut = Render<NewOnRuv>();

        // Assert
        cut.WaitForAssertion(() => cut.FindAll(".tile").Count.ShouldBe(3), Wait);
        IReadOnlyList<IElement> tiles = cut.FindAll(".tile");
        tiles.Select(t => t.QuerySelector(".tile__link")!.GetAttribute("href")).ShouldBe(["/program/1", "/program/2", "/program/3"]);
        tiles.Select(t => t.QuerySelector(".tile__kind")!.TextContent).ShouldBe(["One-off", "Series", "Series"]);
        tiles.Select(t => t.QuerySelector(".tile__action")?.TextContent).ShouldBe(["Match", "Add to Sonarr", null]);
        cut.Find("#new-heading .dashboard-count").TextContent.ShouldBe("3 this week");
    }

    [Fact]
    public void ShowsSevenPrograms_ThenExpandsTheRestInline()
    {
        // Arrange
        Returns<GetShowsFeedQuery, ShowsFeed>(Feed([.. Enumerable.Range(1, 20).Select(i => new NewProgram(i, $"Program {i}", null, false, NewProgramAction.None))]));
        IRenderedComponent<NewOnRuv> cut = Render<NewOnRuv>();
        cut.WaitForAssertion(() => cut.FindAll(".tile").Count.ShouldBe(7), Wait);

        // Act
        IElement more = cut.Find(".rail__more");
        more.TextContent.ShouldBe("13 more new programs");
        more.Click();

        // Assert
        cut.FindAll(".tile").Count.ShouldBe(20);
        cut.FindAll(".rail__more").ShouldBeEmpty();
    }

    [Fact]
    public void OpensTheAddToSonarrDialog()
    {
        // Arrange
        Returns<GetShowsFeedQuery, ShowsFeed>(Feed(new NewProgram(2, "Paradísarheimt", null, true, NewProgramAction.AddToSonarr)));
        IRenderedComponent<NewOnRuv> cut = Render<NewOnRuv>();

        // Act
        cut.WaitForElement(".tile__action", Wait).Click();

        // Assert
        JSInterop.VerifyInvoke("showDialog");
    }

    private static ShowsFeed Feed(params NewProgram[] programs) => new(Today, [], programs);
}
