using AngleSharp.Dom;

using Bunit;

using Microsoft.AspNetCore.Components.Web.Virtualization;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Components.Lists;
using Ruvarr.Contracts;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Commands.MatchProgram;
using Ruvarr.Programs.Commands.RefreshProgram;
using Ruvarr.Programs.Events;
using Ruvarr.Programs.Filters;
using Ruvarr.Programs.Queries.GetPrograms;
using Ruvarr.Programs.Queries.SearchTvdbSeries;
using Ruvarr.Testing.Builders;

using Shouldly;

using ProgramsPage = Ruvarr.Programs.Programs;

namespace Ruvarr.UnitTests.Programs.ProgramsPageTests;

public sealed class RowContent : BunitContext
{
    private readonly Ruvarr.UnitTests.Activity.ActivityHarness _activity = new();
    private readonly DomainEventBroadcaster _broadcaster = new();
    private readonly IStreamingRequestHandler<GetProgramsQuery, ProgramSummary> _programsHandler =
        Substitute.For<IStreamingRequestHandler<GetProgramsQuery, ProgramSummary>>();

    private List<ProgramSummary> _rows = [];

    public RowContent()
    {
        Services.AddSingleton(new ProgramRefreshNotifier(TimeProvider.System));
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(_activity.Monitor);
        Services.AddSingleton<IDomainEventBroadcaster>(_broadcaster);
        Services.AddSingleton(new ProgramsFilterState());
        Services.AddTransient(_ => _programsHandler);
        Services.AddTransient(_ => Substitute.For<IRequestHandler<RefreshProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<MatchProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>());
        _programsHandler.Handle(Arg.Any<GetProgramsQuery>(), Arg.Any<CancellationToken>())
            .Returns(_ => _rows.ToAsyncEnumerable());
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public void SizesTheVirtualizedRowsAndTheRowHeightPropertyFromTheSharedRowHeight()
    {
        // Arrange
        _rows = [Summary(foreignName: "Belfer")];

        // Act
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Assert
        cut.FindComponent<Virtualize<ProgramSummary>>().Instance.ItemSize.ShouldBe(ListRow.Height);
        cut.Find(".list-table-scroll").GetAttribute("style")!.ShouldContain($"--list-row-height: {ListRow.Height}px");
    }

    [Fact]
    public void ShowsTheForeignNameUnderTheRuvName()
    {
        // Arrange
        _rows = [Summary(foreignName: "Belfer")];

        // Act
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Assert
        cut.Find("td.list-title .list-secondary").TextContent.ShouldBe("Belfer");
    }

    [Fact]
    public void HidesTheForeignName_WhenItEqualsTheRuvNameIgnoringCase()
    {
        // Arrange
        _rows = [Summary(name: "Kennarinn", foreignName: "KENNARINN")];

        // Act
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Assert
        cut.FindAll("td.list-title .list-secondary").ShouldBeEmpty();
    }

    [Fact]
    public void ShowsPendingLookupWithTheNextTry_WhenUnmatchedWithANextLookup()
    {
        // Arrange
        _rows = [Summary(nextLookup: DateTime.UtcNow.AddDays(3))];

        // Act
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Assert
        cut.Find("td.list-match .list-muted").TextContent.ShouldBe("Pending lookup");
        cut.Find("td.list-match .list-secondary").TextContent.ShouldStartWith("next try ");
    }

    [Fact]
    public void ShowsUnmatched_WhenUnmatchedWithoutANextLookup()
    {
        // Arrange
        _rows = [Summary()];

        // Act
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Assert
        cut.Find("td.list-match").TextContent.Trim().ShouldBe("Unmatched");
    }

    [Fact]
    public void ShowsLeftUnmatched_WhenTheUserRemovedTheMatch()
    {
        // Arrange
        _rows = [Summary(isLeftUnmatched: true)];

        // Act
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Assert
        cut.Find("td.list-match .list-muted").TextContent.ShouldBe("Left unmatched");
    }

    [Fact]
    public void MarksTheRowMatched_WhenItHasATvdbSeries()
    {
        _rows = [Summary(seriesName: "Belfer", tvdbSeriesId: 5)];

        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        cut.Find(".list-table tbody tr").ClassList.ShouldContain("list-row--matched");
    }

    [Fact]
    public void MarksTheRowMatched_WhenItHasOnlyATmdbMovie()
    {
        _rows = [Summary(tmdbMovieId: 9)];

        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        cut.Find(".list-table tbody tr").ClassList.ShouldContain("list-row--matched");
    }

    [Fact]
    public void LeavesTheRowUnmarked_WhenUnmatched()
    {
        _rows = [Summary()];

        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        cut.Find(".list-table tbody tr").ClassList.ShouldNotContain("list-row--matched");
    }

    [Fact]
    public void LeavesTheMatchedCellEmpty_WhenThereIsNoTvdbSeries()
    {
        _rows = [Summary(tmdbMovieId: 9)];

        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        cut.Find("td.list-icon--matched").InnerHtml.Trim().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(EpisodeMatchStatus.FullyMatched, "icon--matched-all")]
    [InlineData(EpisodeMatchStatus.PartiallyMatched, "icon--matched-partial")]
    [InlineData(EpisodeMatchStatus.NoneMatched, "icon--matched-none")]
    public void ShowsTheMatchedCheckForTheEpisodeMatchStatus_WhenThereIsATvdbSeries(EpisodeMatchStatus status, string cssClass)
    {
        _rows = [Summary(seriesName: "Belfer", tvdbSeriesId: 5, matchStatus: status)];

        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        cut.Find("td.list-icon--matched svg").ClassList.ShouldContain(cssClass);
    }

    [Fact]
    public void ShowsTheSeriesNameLinkedToTvdb_WhenMatched()
    {
        // Arrange
        _rows = [Summary(seriesName: "Belfer", tvdbSeriesId: 5, tvdbUrl: new Uri("https://www.thetvdb.com/series/belfer"))];

        // Act
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Assert
        IElement link = cut.Find("td.list-match a.series-link");
        link.TextContent.ShouldBe("Belfer");
        link.GetAttribute("href").ShouldBe("https://www.thetvdb.com/series/belfer");
    }

    [Fact]
    public void ShowsTheSeriesNameAsAClampedName_WhenMatchedWithoutATvdbLink()
    {
        // Arrange
        _rows = [Summary(seriesName: "Belfer", tvdbSeriesId: 5)];

        // Act
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Assert
        cut.Find("td.list-match .list-match-name").TextContent.ShouldBe("Belfer");
    }

    [Fact]
    public void ShowsALazyPoster_AndAnEmptyCell_WithoutAnImage()
    {
        // Arrange
        _rows = [Summary(imageUrl: new Uri("https://example.com/p.jpg")), Summary(id: 2)];

        // Act
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Assert
        IReadOnlyList<IElement> cells = cut.FindAll("td.list-poster-cell");
        cells[0].QuerySelector("img")!.GetAttribute("loading").ShouldBe("lazy");
        cells[1].Children.ShouldBeEmpty();
    }

    [Fact]
    public void ShowsFourActionSlotsInOrder_WithAddToSonarrFirst_WhenMatchedAndUnmonitored()
    {
        // Arrange
        _rows = [Summary(seriesName: "Belfer", tvdbSeriesId: 5, ruvUrl: new Uri("https://www.ruv.is/x"))];

        // Act
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Assert
        SlotLabels(cut).ShouldBe(["Add to Sonarr", "Fix Match", "View on RÚV", "Refresh"]);
    }

    [Fact]
    public void KeepsEmptySlots_WhenThereIsNothingToAddAndNoRuvPage()
    {
        // Arrange
        _rows = [Summary()];

        // Act
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Assert
        IReadOnlyList<IElement> slots = cut.FindAll("td.list-actions .row-actions > *");
        slots.Count.ShouldBe(4);
        slots[0].ClassList.ShouldContain("row-action-slot--empty");
        slots[1].GetAttribute("aria-label").ShouldBe("Match");
        slots[2].ClassList.ShouldContain("row-action-slot--empty");
        slots[3].GetAttribute("aria-label").ShouldBe("Refresh");
    }

    [Fact]
    public void KeepsTheAddToSonarrSlotEmpty_WhenMonitored()
    {
        // Arrange
        _rows = [Summary(seriesName: "Belfer", tvdbSeriesId: 5, isMonitored: true)];

        // Act
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Assert
        cut.Find("td.list-actions .row-actions > *").ClassList.ShouldContain("row-action-slot--empty");
    }

    [Fact]
    public async Task ReloadsInPlace_WhenAProgramIsMatchedToTvdb()
    {
        // Arrange
        _rows = [Summary(name: "Before")];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();
        _rows = [Summary(name: "After")];

        // Act
        _broadcaster.Publish(new ProgramMatchedTvdbEvent(1, "x"));

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find("a.program-link").TextContent.ShouldBe("After"));
    }

    [Fact]
    public async Task ReloadsInPlace_WhenAProgramIsMatchedToTmdb()
    {
        // Arrange
        _rows = [Summary(name: "Before")];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();
        _rows = [Summary(name: "After")];

        // Act
        _broadcaster.Publish(new ProgramMatchedTmdbEvent(1, "x"));

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find("a.program-link").TextContent.ShouldBe("After"));
    }

    [Fact]
    public async Task ReloadsInPlace_WhenAProgramsMatchIsRemoved()
    {
        // Arrange
        _rows = [Summary(name: "Before", seriesName: "Belfer", tvdbSeriesId: 5)];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();
        _rows = [Summary(name: "After", isLeftUnmatched: true)];

        // Act
        _broadcaster.Publish(new ProgramUnmatchedEvent(1, "x"));

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find("td.list-match").TextContent.Trim().ShouldBe("Left unmatched"));
    }

    [Fact]
    public async Task ReloadsInPlace_WhenMonitoredStatusChanges()
    {
        // Arrange
        _rows = [Summary(name: "Before")];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();
        _rows = [Summary(name: "After")];

        // Act
        _broadcaster.Publish(new ProgramMonitoredStatusChangedEvent(1, true));

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find("a.program-link").TextContent.ShouldBe("After"));
    }

    [Fact]
    public async Task ReloadsInPlace_WhenMissingEpisodesChange()
    {
        // Arrange
        _rows = [Summary(name: "Before")];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();
        _rows = [Summary(name: "After")];

        // Act
        _broadcaster.Publish(new ProgramMissingEpisodesChangedEvent(1, true));

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find("a.program-link").TextContent.ShouldBe("After"));
    }

    [Fact]
    public async Task ReloadsInPlace_WhenAnEpisodeIsMatched()
    {
        // Arrange
        _rows = [Summary(name: "Before")];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();
        _rows = [Summary(name: "After")];

        // Act
        _broadcaster.Publish(new EpisodeMatchedEvent(new RuvEpisodeBuilder()
            .WithProgram(new RuvProgramBuilder().WithRuvId(1).Build())
            .Build()));

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find("a.program-link").TextContent.ShouldBe("After"));
    }

    [Fact]
    public async Task ReloadsInPlace_WhenAnEpisodeIsUnmatched()
    {
        // Arrange
        _rows = [Summary(name: "Before")];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();
        _rows = [Summary(name: "After")];

        // Act
        _broadcaster.Publish(new EpisodeUnmatchedEvent(new RuvEpisodeBuilder()
            .WithProgram(new RuvProgramBuilder().WithRuvId(1).Build())
            .Build()));

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find("a.program-link").TextContent.ShouldBe("After"));
    }

    [Fact]
    public void AddToSonarr_OpensTheAddToSonarrDialog()
    {
        // Arrange
        _rows = [Summary(seriesName: "Belfer", tvdbSeriesId: 5)];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Act
        cut.Find("td.list-actions button[aria-label='Add to Sonarr']").Click();

        // Assert
        JSInterop.VerifyInvoke("showDialog");
    }

    [Fact]
    public async Task ReloadsOnce_WhenManyEventsArriveTogether()
    {
        // Arrange
        _rows = [Summary(name: "Before")];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();
        _programsHandler.ClearReceivedCalls();

        // Act
        for (int i = 0; i < 5; i++)
        {
            _broadcaster.Publish(new ProgramMissingEpisodesChangedEvent(1, true));
        }

        await Task.Delay(ReloadThrottle.Window * 3, Xunit.TestContext.Current.CancellationToken);

        // Assert
        _programsHandler.ReceivedCalls().Count().ShouldBe(1);
        cut.Find("a.program-link").TextContent.ShouldBe("Before");
    }

    private static IEnumerable<string?> SlotLabels(IRenderedComponent<ProgramsPage> cut) =>
        cut.FindAll("td.list-actions .row-actions > *").Select(e => e.GetAttribute("aria-label"));

    private IRenderedComponent<ProgramsPage> RenderLoaded()
    {
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();
        cut.WaitForElement("tbody tr");
        return cut;
    }

    private static ProgramSummary Summary(
        int id = 1,
        string name = "Kennarinn",
        string? foreignName = null,
        string? seriesName = null,
        int? tvdbSeriesId = null,
        Uri? tvdbUrl = null,
        Uri? ruvUrl = null,
        Uri? imageUrl = null,
        bool isMonitored = false,
        DateTime? nextLookup = null,
        EpisodeMatchStatus matchStatus = EpisodeMatchStatus.NoneMatched,
        int? tmdbMovieId = null,
        bool isLeftUnmatched = false) => new(
        Channel: "RÚV",
        ProgramName: name,
        ProgramRuvId: id,
        IsMonitored: isMonitored,
        HasMissingEpisodes: false,
        SeriesName: seriesName,
        TvdbUrl: tvdbUrl,
        TvdbSeriesId: tvdbSeriesId,
        RuvUrl: ruvUrl,
        EpisodeMatchStatus: matchStatus,
        ImageUrl: imageUrl,
        IsMovieMatch: false,
        Description: null,
        EpisodeCount: 3,
        ManualSeasons: [],
        ParsedSeasonToken: null,
        ParsedSeasonNumber: null,
        IsMovieCandidate: false,
        ForeignName: foreignName,
        RuvRuntimeMinutes: null,
        TmdbMovieId: tmdbMovieId,
        NextLookup: nextLookup,
        IsLeftUnmatched: isLeftUnmatched);

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _activity.DisposeAsync();
    }
}
