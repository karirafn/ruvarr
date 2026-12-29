using AngleSharp.Dom;

using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Commands.MatchProgram;
using Ruvarr.Programs.Commands.RefreshProgram;
using Ruvarr.Programs.Filters;
using Ruvarr.Programs.Queries.GetPrograms;
using Ruvarr.Programs.Queries.SearchTvdbSeries;

using Shouldly;

using ProgramsPage = Ruvarr.Programs.Programs;

namespace Ruvarr.UnitTests.Programs.ProgramsPageTests;

public sealed class Sorting : BunitContext
{
    private readonly Ruvarr.UnitTests.Activity.ActivityHarness _activity = new();
    private readonly IStreamingRequestHandler<GetProgramsQuery, ProgramSummary> _programsHandler =
        Substitute.For<IStreamingRequestHandler<GetProgramsQuery, ProgramSummary>>();

    private readonly ProgramsFilterState _filterState = new();
    private List<ProgramSummary> _rows = [];

    public Sorting()
    {
        Services.AddSingleton(new ProgramRefreshNotifier(TimeProvider.System));
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(_activity.Monitor);
        Services.AddSingleton<IDomainEventBroadcaster>(new DomainEventBroadcaster());
        Services.AddSingleton(_filterState);
        Services.AddTransient(_ => _programsHandler);
        Services.AddTransient(_ => Substitute.For<IRequestHandler<RefreshProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<MatchProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>());
        _programsHandler.Handle(Arg.Any<GetProgramsQuery>(), Arg.Any<CancellationToken>())
            .Returns(_ => _rows.ToAsyncEnumerable());
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private static ProgramSummary Summary(
        int id,
        string name,
        string? series = null,
        int episodes = 3,
        bool missing = false,
        bool monitored = false,
        EpisodeMatchStatus match = EpisodeMatchStatus.NoneMatched) => new(
        "RÚV", name, id, monitored, missing, series, null, null, null, match, null, false, null, episodes, [], null, null, false, null, null, null);

    private IRenderedComponent<ProgramsPage> RenderLoaded()
    {
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();
        cut.WaitForElement("tbody tr");
        return cut;
    }

    private static IElement Header(IRenderedComponent<ProgramsPage> cut, string text) =>
        cut.FindAll("thead th").Single(th => th.TextContent.Trim().TrimEnd('↑', '↓').StartsWith(text, StringComparison.Ordinal));

    private static void ClickHeader(IRenderedComponent<ProgramsPage> cut, string text) =>
        Header(cut, text).QuerySelector("button")!.Click();

    private static string[] Names(IRenderedComponent<ProgramsPage> cut) =>
        [.. cut.FindAll("tbody td.list-title .program-link").Select(a => a.TextContent)];

    [Fact]
    public void ClickingAHeaderThreeTimes_SortsAscending_ThenDescending_ThenBackToTheNormalOrder()
    {
        // Arrange
        _rows = [Summary(1, "Bbb", episodes: 5), Summary(2, "Aaa", episodes: 9), Summary(3, "Ccc", episodes: 1)];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Act
        ClickHeader(cut, "Episodes");
        string[] ascending = Names(cut);
        ClickHeader(cut, "Episodes");
        string[] descending = Names(cut);
        ClickHeader(cut, "Episodes");
        string[] off = Names(cut);

        // Assert
        ascending.ShouldBe(["Ccc", "Bbb", "Aaa"]);
        descending.ShouldBe(["Aaa", "Bbb", "Ccc"]);
        off.ShouldBe(["Bbb", "Aaa", "Ccc"]);
    }

    [Fact]
    public void RowsWithoutATvdbTitle_ComeLastInBothDirections()
    {
        // Arrange
        _rows = [Summary(1, "A"), Summary(2, "B", series: "Zebra"), Summary(3, "C", series: "Apple")];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Act
        ClickHeader(cut, "TVDB");
        string[] ascending = Names(cut);
        ClickHeader(cut, "TVDB");
        string[] descending = Names(cut);

        // Assert
        ascending.ShouldBe(["C", "B", "A"]);
        descending.ShouldBe(["B", "C", "A"]);
    }

    [Fact]
    public void SortsTitlesInIcelandicOrder()
    {
        // Arrange
        _rows = [Summary(1, "Þáttur"), Summary(2, "Zorro"), Summary(3, "Ásta"), Summary(4, "Aron")];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Act
        ClickHeader(cut, "RÚV");

        // Assert
        Names(cut).ShouldBe(["Aron", "Ásta", "Zorro", "Þáttur"]);
    }

    [Fact]
    public void FlagsPutTrueFirstAscending_AndEqualRowsKeepTheNormalOrderInBothDirections()
    {
        // Arrange
        _rows = [Summary(1, "A", monitored: false), Summary(2, "B", monitored: true), Summary(3, "C", monitored: false), Summary(4, "D", monitored: true)];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Act
        ClickHeader(cut, "Monitored");
        string[] ascending = Names(cut);
        ClickHeader(cut, "Monitored");
        string[] descending = Names(cut);

        // Assert
        ascending.ShouldBe(["B", "D", "A", "C"]);
        descending.ShouldBe(["A", "C", "B", "D"]);
    }

    [Fact]
    public void MatchedSortsNone_ThenSome_ThenAll()
    {
        // Arrange
        _rows =
        [
            Summary(1, "All", match: EpisodeMatchStatus.FullyMatched),
            Summary(2, "None", match: EpisodeMatchStatus.NoneMatched),
            Summary(3, "Some", match: EpisodeMatchStatus.PartiallyMatched),
        ];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Act
        ClickHeader(cut, "Matched");

        // Assert
        Names(cut).ShouldBe(["None", "Some", "All"]);
    }

    [Fact]
    public void MissingSortsRowsWithMissingEpisodesFirst()
    {
        // Arrange
        _rows = [Summary(1, "A"), Summary(2, "B", missing: true)];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Act
        ClickHeader(cut, "Missing");

        // Assert
        Names(cut).ShouldBe(["B", "A"]);
    }

    [Fact]
    public void OnlyTheSortedHeaderHasAriaSort_ItsTooltipNamesTheNextClick_AndTheArrowIsHidden()
    {
        // Arrange
        _rows = [Summary(1, "A")];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();
        string before = Header(cut, "Episodes").QuerySelector("button")!.GetAttribute("title")!;

        // Act
        ClickHeader(cut, "Episodes");

        // Assert
        before.ShouldBe("Sort ascending");
        cut.FindAll("thead th[aria-sort]").Count.ShouldBe(1);
        Header(cut, "Episodes").GetAttribute("aria-sort").ShouldBe("ascending");
        Header(cut, "Episodes").QuerySelector("button")!.GetAttribute("title").ShouldBe("Sort descending");
        Header(cut, "Episodes").QuerySelector("i")!.GetAttribute("aria-hidden").ShouldBe("true");
        Header(cut, "TVDB").QuerySelector("button")!.GetAttribute("title").ShouldBe("Sort ascending");
        ClickHeader(cut, "Episodes");
        Header(cut, "Episodes").QuerySelector("button")!.GetAttribute("title").ShouldBe("Clear sorting");
    }

    [Fact]
    public void PosterAndActionsHeadersAreNotSortable()
    {
        _rows = [Summary(1, "A")];

        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        cut.FindAll("thead th button").Count.ShouldBe(6);
    }

    private static ProgramSummary Added(int id, string name, DateTime created) =>
        Summary(id, name) with { Created = created };

    [Fact]
    public void AddedSortsNewestFirst_ReversingPutsTheOldestFirst_AndRowsShowTheAddedDate()
    {
        // Arrange
        _rows = [
            Added(1, "Mid", new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc)),
            Added(2, "New", new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc)),
            Added(3, "Old", new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc))];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Act
        cut.Find("select[aria-label='Sort by']").Change(ProgramsSortColumn.Added.ToString());
        string[] ascending = Names(cut);
        string firstSecondary = cut.Find("tbody td.list-title .list-secondary").TextContent;
        cut.Find("button[aria-label='Reverse the sort']").Click();

        // Assert
        ascending.ShouldBe(["New", "Mid", "Old"]);
        firstSecondary.ShouldBe("added 2026-12-24");
        Names(cut).ShouldBe(["Old", "Mid", "New"]);
    }

    [Fact]
    public void ClickingAHeaderWhileAddedIsActive_SortsByThatColumnAscending()
    {
        // Arrange
        _rows = [Summary(1, "B", episodes: 1), Summary(2, "A", episodes: 2)];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();
        cut.Find("select[aria-label='Sort by']").Change(ProgramsSortColumn.Added.ToString());

        // Act
        ClickHeader(cut, "RÚV");

        // Assert
        Names(cut).ShouldBe(["A", "B"]);
    }

    [Fact]
    public void WithAnotherSort_NoAddedDateShows()
    {
        // Arrange
        _rows = [Added(1, "A", new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc))];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Act
        cut.Find("select[aria-label='Sort by']").Change(ProgramsSortColumn.Name.ToString());

        // Assert
        cut.FindAll("tbody td.list-title .list-secondary").ShouldBeEmpty();
    }

    [Fact]
    public void TheSortChip_OffersDefaultAndEverySortableColumn_AndDrivesTheSameSort()
    {
        // Arrange
        _rows = [Summary(1, "Bbb", episodes: 5), Summary(2, "Aaa", episodes: 9)];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();
        IElement reverse = cut.Find("button[aria-label='Reverse the sort']");
        bool disabledOnDefault = reverse.HasAttribute("disabled");

        // Act
        cut.Find("select[aria-label='Sort by']").Change(ProgramsSortColumn.Episodes.ToString());
        cut.Find("button[aria-label='Reverse the sort']").Click();

        // Assert
        cut.FindAll("select[aria-label='Sort by'] option").Select(o => o.TextContent)
            .ShouldBe(["Default", "RÚV", "TVDB", "Episodes", "Missing", "Monitored", "Matched", "Added"]);
        disabledOnDefault.ShouldBeTrue();
        Names(cut).ShouldBe(["Aaa", "Bbb"]);
        Header(cut, "Episodes").GetAttribute("aria-sort").ShouldBe("descending");
    }

    [Fact]
    public void TheSortSurvivesLeavingAndReopeningThePage()
    {
        // Arrange
        _rows = [Summary(1, "B", episodes: 1), Summary(2, "A", episodes: 2)];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();
        ClickHeader(cut, "Episodes");
        cut.Dispose();

        // Act
        IRenderedComponent<ProgramsPage> reopened = RenderLoaded();

        // Assert
        Names(reopened).ShouldBe(["B", "A"]);
        Header(reopened, "Episodes").GetAttribute("aria-sort").ShouldBe("ascending");
    }

    [Fact]
    public void ASortAlone_DoesNotEnableClearFilters_AndClearFiltersLeavesTheSort()
    {
        // Arrange
        _rows = [Summary(1, "B", episodes: 1), Summary(2, "A", episodes: 2)];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();

        // Act
        ClickHeader(cut, "Episodes");
        bool enabledBySortAlone = !cut.Find(".filter-clear").HasAttribute("disabled");
        cut.Find("input.filter-search").Input("A");
        cut.Find(".filter-clear").Click();

        // Assert
        enabledBySortAlone.ShouldBeFalse();
        _filterState.Sort.Column.ShouldBe(ProgramsSortColumn.Episodes);
    }

    [Fact]
    public void ChangingTheSort_ScrollsToTheTop()
    {
        // Arrange
        _rows = [Summary(1, "A")];
        IRenderedComponent<ProgramsPage> cut = RenderLoaded();
        _filterState.ScrollPositionY = 300;

        // Act
        ClickHeader(cut, "RÚV");

        // Assert
        _filterState.ScrollPositionY.ShouldBe(0);
        JSInterop.Invocations["setScrollY"].ShouldContain(i => i.Arguments.Count == 1 && Equals(i.Arguments[0], 0));
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _activity.DisposeAsync();
    }
}
