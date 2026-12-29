using AngleSharp.Dom;

using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Dashboard.Components;
using Ruvarr.Dashboard.Queries.GetShowsFeed;
using Ruvarr.Programs.Events;
using Ruvarr.Testing.Builders;
using Ruvarr.Testing.Logging;

using Shouldly;

namespace Ruvarr.UnitTests.Dashboard.Components;

public sealed class YourShowsTests : DashboardSectionTestBase
{
    private static readonly DateOnly Today = new(2026, 12, 17);

    [Fact]
    public void ShowsASkeleton_WhileLoading()
    {
        // Arrange
        NeverReturns<GetShowsFeedQuery, ShowsFeed>();

        // Act
        IRenderedComponent<YourShows> cut = Render<YourShows>();

        // Assert
        cut.Find(".shows__loading").GetAttribute("role").ShouldBe("status");
    }

    [Fact]
    public void ShowsTheEmptyState_WithALinkToPrograms()
    {
        // Arrange
        Returns<GetShowsFeedQuery, ShowsFeed>(ShowsFeed.Empty(Today));

        // Act
        IRenderedComponent<YourShows> cut = Render<YourShows>();

        // Assert
        IElement empty = cut.WaitForElement(".dashboard-empty", Wait);
        empty.TextContent.ShouldStartWith("No new episodes of your shows this week");
        empty.QuerySelector("a")!.GetAttribute("href").ShouldBe("/programs");
    }

    [Fact]
    public void HeadsEachDayTodayYesterdayThenWeekday()
    {
        // Arrange
        Returns<GetShowsFeedQuery, ShowsFeed>(Feed(
            Day(Today, Program(1, "Blæja", Episode("S03E42", "Að sýna"))),
            Day(Today.AddDays(-1), Program(2, "Jójó", Episode("S03E03", "Hellir"))),
            Day(Today.AddDays(-2), Program(3, "Töfratú", Episode("S01E35", "Stórmál")))));

        // Act
        IRenderedComponent<YourShows> cut = Render<YourShows>();

        // Assert
        cut.WaitForAssertion(() => cut.FindAll(".day__head").Count.ShouldBe(3), Wait);
        cut.FindAll(".day__head").Select(h => h.FirstChild!.TextContent.Trim()).ShouldBe(["Today", "Yesterday", "Tuesday 15 December"]);
        cut.Find(".day__count").TextContent.ShouldBe("1 episode");
        cut.Find("#shows-heading .dashboard-count").TextContent.ShouldBe("3 programs this week");
    }

    [Fact]
    public void RendersAProgramRow_WithLazyArtworkLinkAndEpisodeLine()
    {
        // Arrange
        Returns<GetShowsFeedQuery, ShowsFeed>(Feed(Day(Today, Program(7, "Kóngulóarstrákurinn", Episode("S01E29–30", "Spindill snýst", new LibraryStatusView(LibraryStatus.InLibraryViaRuvarr))))));

        // Act
        IRenderedComponent<YourShows> cut = Render<YourShows>();

        // Assert
        IElement show = cut.WaitForElement(".show", Wait);
        IElement img = show.QuerySelector("img")!;
        img.GetAttribute("loading").ShouldBe("lazy");
        img.GetAttribute("width").ShouldBe("160");
        img.GetAttribute("height").ShouldBe("90");
        img.GetAttribute("src").ShouldBe("https://myndir.ruv.is/7");
        show.QuerySelector("a.show__name")!.GetAttribute("href").ShouldBe("/program/7");
        show.QuerySelector(".ep__se")!.TextContent.ShouldBe("S01E29–30");
        show.QuerySelector(".ep__title")!.TextContent.ShouldBe("Spindill snýst");
        show.QuerySelector(".track")!.GetAttribute("aria-label").ShouldBe("In library · via Ruvarr");
    }

    [Fact]
    public void ShowsAPlaceholder_WhenTheProgramHasNoArtwork_OrItFailsToLoad()
    {
        // Arrange
        Returns<GetShowsFeedQuery, ShowsFeed>(Feed(Day(Today,
            Program(1, "No art", Episode("S01E01", "a")) with { ImageUrl = null },
            Program(2, "Broken art", Episode("S01E01", "b")))));
        IRenderedComponent<YourShows> cut = Render<YourShows>();
        cut.WaitForAssertion(() => cut.FindAll(".show").Count.ShouldBe(2), Wait);

        // Act
        cut.Find("img").TriggerEvent("onerror", EventArgs.Empty);

        // Assert
        cut.FindAll(".thumb").Count.ShouldBe(2);
        cut.FindAll(".thumb img").ShouldBeEmpty();
    }

    [Fact]
    public void ShowsTheFirstThreeEpisodes_ThenExpandsTheRestInline()
    {
        // Arrange
        FeedEpisode[] episodes = [.. Enumerable.Range(1, 11).Select(i => Episode($"S01E{i:D2}", $"Ep {i}"))];
        Returns<GetShowsFeedQuery, ShowsFeed>(Feed(Day(Today, Program(1, "Randalín og Mundi", episodes))));
        IRenderedComponent<YourShows> cut = Render<YourShows>();
        cut.WaitForAssertion(() => cut.FindAll(".ep").Count.ShouldBe(3), Wait);

        // Act
        IElement more = cut.Find(".show .dashboard-more");
        more.TextContent.ShouldBe("+ 8 more");
        more.Click();

        // Assert
        cut.FindAll(".ep").Count.ShouldBe(11);
        cut.FindAll(".show .dashboard-more").ShouldBeEmpty();
    }

    [Fact]
    public void ShowsSixProgramsADay_ThenExpandsTheRestInline()
    {
        // Arrange
        FeedProgram[] programs = [.. Enumerable.Range(1, 8).Select(i => Program(i, $"Show {i}", Episode("S01E01", "a")))];
        Returns<GetShowsFeedQuery, ShowsFeed>(Feed(Day(Today, programs)));
        IRenderedComponent<YourShows> cut = Render<YourShows>();
        cut.WaitForAssertion(() => cut.FindAll(".show").Count.ShouldBe(6), Wait);

        // Act
        IElement more = cut.Find(".day > .dashboard-more");
        more.TextContent.ShouldBe("2 more programs");
        more.Click();

        // Assert
        cut.FindAll(".show").Count.ShouldBe(8);
    }

    [Fact]
    public void LeavesTheEpisodeCellEmpty_ForAnUnmatchedEpisode()
    {
        // Arrange
        Returns<GetShowsFeedQuery, ShowsFeed>(Feed(Day(Today, Program(1, "Sögur úr Andabæ", Episode(null, "Hús Hábeins", null)))));

        // Act
        IRenderedComponent<YourShows> cut = Render<YourShows>();

        // Assert
        cut.WaitForElement(".ep__se", Wait).TextContent.ShouldBeEmpty();
        cut.Find(".track").GetAttribute("aria-label").ShouldBe("Not matched");
    }

    [Fact]
    public void ReloadsOnTheNextEvent_AndLogsOneWarning_AfterAReloadFails()
    {
        // Arrange
        RecordingLogger<YourShows> logger = new();
        ILoggerFactory loggers = Substitute.For<ILoggerFactory>();
        loggers.CreateLogger(typeof(YourShows).FullName!).Returns(logger);
        Services.AddSingleton(loggers);
        IRequestHandler<GetShowsFeedQuery, ShowsFeed> handler = Substitute.For<IRequestHandler<GetShowsFeedQuery, ShowsFeed>>();
        handler.Handle(Arg.Any<GetShowsFeedQuery>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromResult(Feed(Day(Today, Program(1, "Before", Episode("S01E01", "a"))))),
            Task.FromException<ShowsFeed>(new InvalidOperationException("database down")),
            Task.FromResult(Feed(Day(Today, Program(2, "After", Episode("S01E01", "b"))))));
        Services.AddSingleton(handler);
        IRenderedComponent<YourShows> cut = Render<YourShows>();
        cut.WaitForAssertion(() => cut.Find("a.show__name").TextContent.ShouldBe("Before"), Wait);

        // Act
        Publish(new ProgramMatchedTvdbEvent(1, "Before"));
        Publish(new ProgramMatchedTvdbEvent(1, "Before"));

        // Assert
        cut.WaitForAssertion(() => cut.Find("a.show__name").TextContent.ShouldBe("After"), Wait);
        logger.Entries.ShouldBe([(LogLevel.Warning, "Failed to handle ProgramMatchedTvdbEvent")]);
    }

    [Fact]
    public void ReloadsTheFeed_WhenAnEpisodeSonarrStatusChanges()
    {
        // Arrange
        IRequestHandler<GetShowsFeedQuery, ShowsFeed> handler = Substitute.For<IRequestHandler<GetShowsFeedQuery, ShowsFeed>>();
        handler.Handle(Arg.Any<GetShowsFeedQuery>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromResult(Feed(Day(Today, Program(1, "Before", Episode("S01E01", "a"))))),
            Task.FromResult(Feed(Day(Today, Program(2, "After", Episode("S01E01", "b"))))));
        Services.AddSingleton(handler);
        IRenderedComponent<YourShows> cut = Render<YourShows>();
        cut.WaitForAssertion(() => cut.Find("a.show__name").TextContent.ShouldBe("Before"), Wait);

        // Act
        Publish(new EpisodeSonarrStatusChangedEvent(new RuvEpisodeBuilder().Build()));

        // Assert
        cut.WaitForAssertion(() => cut.Find("a.show__name").TextContent.ShouldBe("After"), Wait);
    }

    [Fact]
    public void ReloadsWhenEpisodeNumbersChange()
    {
        // Arrange
        IRequestHandler<GetShowsFeedQuery, ShowsFeed> handler = Substitute.For<IRequestHandler<GetShowsFeedQuery, ShowsFeed>>();
        handler.Handle(Arg.Any<GetShowsFeedQuery>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromResult(Feed(Day(Today, Program(1, "Before", Episode("S01E01", "a"))))),
            Task.FromResult(Feed(Day(Today, Program(2, "After", Episode("S01E01", "b"))))));
        Services.AddSingleton(handler);
        IRenderedComponent<YourShows> cut = Render<YourShows>();
        cut.WaitForAssertion(() => cut.Find("a.show__name").TextContent.ShouldBe("Before"), Wait);

        // Act
        Publish(new EpisodeNumbersChangedEvent(new RuvEpisodeBuilder().Build()));

        // Assert
        cut.WaitForAssertion(() => cut.Find("a.show__name").TextContent.ShouldBe("After"), Wait);
    }

    [Fact]
    public void ReloadsWhenAnEpisodeIsUnmatched()
    {
        // Arrange
        IRequestHandler<GetShowsFeedQuery, ShowsFeed> handler = Substitute.For<IRequestHandler<GetShowsFeedQuery, ShowsFeed>>();
        handler.Handle(Arg.Any<GetShowsFeedQuery>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromResult(Feed(Day(Today, Program(1, "Before", Episode("S01E01", "a"))))),
            Task.FromResult(Feed(Day(Today, Program(2, "After", Episode("S01E01", "b"))))));
        Services.AddSingleton(handler);
        IRenderedComponent<YourShows> cut = Render<YourShows>();
        cut.WaitForAssertion(() => cut.Find("a.show__name").TextContent.ShouldBe("Before"), Wait);

        // Act
        Publish(new EpisodeUnmatchedEvent(new RuvEpisodeBuilder().Build()));

        // Assert
        cut.WaitForAssertion(() => cut.Find("a.show__name").TextContent.ShouldBe("After"), Wait);
    }

    [Fact]
    public void ReloadsWhenAProgramsMatchIsRemoved()
    {
        // Arrange
        IRequestHandler<GetShowsFeedQuery, ShowsFeed> handler = Substitute.For<IRequestHandler<GetShowsFeedQuery, ShowsFeed>>();
        handler.Handle(Arg.Any<GetShowsFeedQuery>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromResult(Feed(Day(Today, Program(1, "Before", Episode("S01E01", "a"))))),
            Task.FromResult(Feed(Day(Today, Program(2, "After", Episode("S01E01", "b"))))));
        Services.AddSingleton(handler);
        IRenderedComponent<YourShows> cut = Render<YourShows>();
        cut.WaitForAssertion(() => cut.Find("a.show__name").TextContent.ShouldBe("Before"), Wait);

        // Act
        Publish(new ProgramUnmatchedEvent(1, "Before"));

        // Assert
        cut.WaitForAssertion(() => cut.Find("a.show__name").TextContent.ShouldBe("After"), Wait);
    }

    private static ShowsFeed Feed(params FeedDay[] days) => new(Today, days, []);

    private static FeedDay Day(DateOnly date, params FeedProgram[] programs) => new(date, programs);

    private static FeedProgram Program(int ruvId, string name, params FeedEpisode[] episodes) =>
        new(ruvId, name, new Uri($"https://myndir.ruv.is/{ruvId}"), episodes);

    private static FeedEpisode Episode(string? label, string title, LibraryStatusView? status = null) =>
        new(Guid.NewGuid().ToString(), label, title, status);
}
