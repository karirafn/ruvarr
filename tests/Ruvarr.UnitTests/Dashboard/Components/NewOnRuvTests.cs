using AngleSharp.Dom;

using Bunit;

using Ruvarr.Dashboard.Components;
using Ruvarr.Dashboard.Queries.GetShowsFeed;
using Ruvarr.Programs.Queries.SearchTmdbMovies;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;

using Ruvarr.Programs.Events;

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
            new NewProgram(1, "Jonas Kaufmann", null, NewProgramKind.OneOff, NewProgramAction.Match),
            new NewProgram(2, "Paradísarheimt", new Uri("https://myndir.ruv.is/2"), NewProgramKind.Series, NewProgramAction.AddToSonarr),
            new NewProgram(3, "Elixír", null, NewProgramKind.Series, NewProgramAction.None)));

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
        Returns<GetShowsFeedQuery, ShowsFeed>(Feed([.. Enumerable.Range(1, 20).Select(i => new NewProgram(i, $"Program {i}", null, NewProgramKind.OneOff, NewProgramAction.None))]));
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
        Returns<GetShowsFeedQuery, ShowsFeed>(Feed(new NewProgram(2, "Paradísarheimt", null, NewProgramKind.Series, NewProgramAction.AddToSonarr)));
        IRenderedComponent<NewOnRuv> cut = Render<NewOnRuv>();

        // Act
        cut.WaitForElement(".tile__action", Wait).Click();

        // Assert
        JSInterop.VerifyInvoke("showDialog");
    }

    [Fact]
    public void RendersMovieTiles_WithMovieKindAndTheirActions()
    {
        // Arrange
        Returns<GetShowsFeedQuery, ShowsFeed>(Feed(
            new NewProgram(4, "Aleinn heima", null, NewProgramKind.Movie, NewProgramAction.MatchMovie),
            new NewProgram(5, "Stone-fjölskyldan", null, NewProgramKind.Movie, NewProgramAction.AddToRadarr, MovieTitle: "The Family Stone", MovieYear: 2005, TmdbId: 9),
            new NewProgram(6, "Tracked", null, NewProgramKind.Movie, NewProgramAction.None)));

        // Act
        IRenderedComponent<NewOnRuv> cut = Render<NewOnRuv>();

        // Assert
        cut.WaitForAssertion(() => cut.FindAll(".tile").Count.ShouldBe(3), Wait);
        IReadOnlyList<IElement> tiles = cut.FindAll(".tile");
        tiles.Select(t => t.QuerySelector(".tile__kind")!.TextContent).ShouldBe(["Movie", "Movie", "Movie"]);
        tiles.Select(t => t.QuerySelector(".tile__action")?.TextContent).ShouldBe(["Match", "Add to Radarr", null]);
    }

    [Fact]
    public void OpensTheTmdbMatchDialog_ForAMovieCandidate()
    {
        // Arrange
        Returns<GetShowsFeedQuery, ShowsFeed>(Feed(new NewProgram(4, "Aleinn heima", null, NewProgramKind.Movie, NewProgramAction.MatchMovie, "Home Alone 2", 120)));
        IRenderedComponent<NewOnRuv> cut = Render<NewOnRuv>();

        // Act
        cut.WaitForElement(".tile__action", Wait).Click();

        // Assert
        JSInterop.VerifyInvoke("showDialog");
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("to a movie"), Wait);
    }

    [Fact]
    public void SearchesTheRuvNameInTheTmdbMatchDialog_WhenTheForeignNameFindsNothing()
    {
        // Arrange
        Returns<GetShowsFeedQuery, ShowsFeed>(Feed(new NewProgram(4, "Aleinn heima", null, NewProgramKind.Movie, NewProgramAction.MatchMovie, "Home Alone 2", 120)));
        IRequestHandler<SearchTmdbMoviesQuery, IReadOnlyList<TmdbMovieSuggestion>> search =
            Returns<SearchTmdbMoviesQuery, IReadOnlyList<TmdbMovieSuggestion>>([]);
        IRenderedComponent<NewOnRuv> cut = Render<NewOnRuv>();

        // Act
        cut.WaitForElement(".tile__action", Wait).Click();

        // Assert
        cut.WaitForAssertion(() => cut.Find("input[aria-label='Search TMDB']").GetAttribute("value").ShouldBe("Aleinn heima"), Wait);
        search.Received(1).Handle(new SearchTmdbMoviesQuery("Home Alone 2"), Arg.Any<CancellationToken>());
        search.Received(1).Handle(new SearchTmdbMoviesQuery("Aleinn heima"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void OpensTheAddToRadarrDialog()
    {
        // Arrange
        Returns<GetShowsFeedQuery, ShowsFeed>(Feed(new NewProgram(5, "Stone-fjölskyldan", null, NewProgramKind.Movie, NewProgramAction.AddToRadarr, MovieTitle: "The Family Stone", MovieYear: 2005, TmdbId: 9)));
        IRenderedComponent<NewOnRuv> cut = Render<NewOnRuv>();

        // Act
        cut.WaitForElement(".tile__action", Wait).Click();

        // Assert
        JSInterop.VerifyInvoke("showDialog");
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Add The Family Stone (2005) to Radarr"), Wait);
    }

    [Fact]
    public void ReloadsWhenAProgramsMatchIsRemoved()
    {
        // Arrange
        IRequestHandler<GetShowsFeedQuery, ShowsFeed> handler = Substitute.For<IRequestHandler<GetShowsFeedQuery, ShowsFeed>>();
        handler.Handle(Arg.Any<GetShowsFeedQuery>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromResult(Feed(new NewProgram(1, "Before", null, NewProgramKind.Series, NewProgramAction.None))),
            Task.FromResult(Feed(new NewProgram(1, "After", null, NewProgramKind.Series, NewProgramAction.Match))));
        Services.AddSingleton(handler);
        IRenderedComponent<NewOnRuv> cut = Render<NewOnRuv>();
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Before"), Wait);

        // Act
        Publish(new ProgramUnmatchedEvent(1, "Before"));

        // Assert
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("After"), Wait);
    }

    private static ShowsFeed Feed(params NewProgram[] programs) => new(Today, [], programs);
}
