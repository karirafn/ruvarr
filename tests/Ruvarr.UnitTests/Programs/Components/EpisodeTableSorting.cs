using AngleSharp.Dom;

using Bunit;

using Ruvarr.Contracts;
using Ruvarr.Programs.Components;
using Ruvarr.Programs.Filters;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Components;

public sealed class EpisodeTableSorting : BunitContext
{
    private static EpisodeSummary Episode(
        string title,
        int? season = null,
        int? number = null,
        LibraryStatus? status = null,
        string description = "",
        int minutes = 30,
        params (int Season, int Number)[] extraLinks)
    {
        List<TvdbEpisodeSummary> links = [];
        if (season is { } s && number is { } n)
        {
            links.Add(new TvdbEpisodeSummary(s * 1000 + n, s, n, SonarrEpisodeStatus.NotTracked, false, null));
        }

        links.AddRange(extraLinks.Select(l => new TvdbEpisodeSummary(l.Season * 1000 + l.Number, l.Season, l.Number, SonarrEpisodeStatus.NotTracked, false, null)));

        return new(
            EpisodeTitle: title,
            EpisodeRuvId: title,
            EpisodeDescription: description,
            TvdbMatches: links,
            FirstRun: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            RuvUrl: null,
            Duration: TimeSpan.FromMinutes(minutes),
            SonarrStatus: null,
            LibraryStatus: status is { } st ? new LibraryStatusView(st) : null);
    }

    private static EpisodeSummary[] Many(int count) =>
        [.. Enumerable.Range(1, count).Select(i => Episode($"Episode {i:000}", 1, i))];

    private IRenderedComponent<EpisodeTable> RenderTable(EpisodesFilterState state, bool isMovie = false, params EpisodeSummary[] episodes) =>
        Render<EpisodeTable>(p => p.Add(x => x.Episodes, episodes).Add(x => x.State, state).Add(x => x.IsMovie, isMovie));

    private static string[] Titles(IRenderedComponent<EpisodeTable> cut) =>
        [.. cut.FindAll("tbody tr td.col-title").Select(td => td.TextContent.Trim())];

    private static void ClickHeader(IRenderedComponent<EpisodeTable> cut, string name) =>
        cut.FindAll("thead th button.list-sort").Single(b => b.TextContent.Trim().StartsWith(name, StringComparison.Ordinal)).Click();

    [Fact]
    public void ThreeClicksCycleAscendingDescendingAndOff()
    {
        // Arrange
        IRenderedComponent<EpisodeTable> cut = RenderTable(new(), false, Episode("b", 1, 2), Episode("a", 1, 3), Episode("c", 1, 1));

        // Act & Assert
        Titles(cut).ShouldBe(["b", "a", "c"]);
        ClickHeader(cut, "Episode");
        Titles(cut).ShouldBe(["c", "b", "a"]);
        cut.Find("thead th[aria-sort]").GetAttribute("aria-sort").ShouldBe("ascending");
        ClickHeader(cut, "Episode");
        Titles(cut).ShouldBe(["a", "b", "c"]);
        ClickHeader(cut, "Episode");
        Titles(cut).ShouldBe(["b", "a", "c"]);
        cut.FindAll("thead th[aria-sort]").ShouldBeEmpty();
    }

    [Fact]
    public void UnmatchedEpisodesComeLastInBothDirections()
    {
        // Arrange
        IRenderedComponent<EpisodeTable> cut = RenderTable(new(), false, Episode("none"), Episode("one", 1, 1), Episode("two", 1, 2));

        // Act
        ClickHeader(cut, "Season");
        string[] ascending = Titles(cut);
        ClickHeader(cut, "Season");

        // Assert
        ascending.ShouldBe(["one", "two", "none"]);
        Titles(cut).ShouldBe(["two", "one", "none"]);
    }

    [Fact]
    public void AnEpisodeLinkedToSeveralTvdbEpisodes_SortsByItsLowestSeasonAndEpisode()
    {
        // Arrange
        EpisodeSummary multi = Episode("multi", 2, 5, extraLinks: (1, 9));
        IRenderedComponent<EpisodeTable> cut = RenderTable(new(), false, Episode("s1e10", 1, 10), multi, Episode("s1e1", 1, 1));

        // Act
        ClickHeader(cut, "Season");

        // Assert
        Titles(cut).ShouldBe(["s1e1", "multi", "s1e10"]);
    }

    [Fact]
    public void TitlesSortWithNumbersByValue()
    {
        // Arrange
        IRenderedComponent<EpisodeTable> cut = RenderTable(new(), false,
            Episode("Þáttur 10 af 26"), Episode("Þáttur 2 af 26"), Episode("Þáttur 1 af 26"));

        // Act
        ClickHeader(cut, "Title");

        // Assert
        Titles(cut).ShouldBe(["Þáttur 1 af 26", "Þáttur 2 af 26", "Þáttur 10 af 26"]);
    }

    [Fact]
    public void StatusSortsInTheMoviesPageOrder()
    {
        // Arrange
        LibraryStatus[] order = [LibraryStatus.Failed, LibraryStatus.Missing, LibraryStatus.Downloading, LibraryStatus.NotTracked, LibraryStatus.InLibrary];
        IRenderedComponent<EpisodeTable> cut = RenderTable(new(), false,
            [.. order.Reverse().Select(s => Episode(s.ToString(), 1, 1, s))]);

        // Act
        ClickHeader(cut, "Status");

        // Assert
        Titles(cut).ShouldBe([.. order.Select(s => s.ToString())]);
    }

    [Fact]
    public void DescriptionIsNotSortable()
    {
        // Act
        IRenderedComponent<EpisodeTable> cut = RenderTable(new(), false, Episode("a"));

        // Assert
        cut.FindAll("thead th button").Select(b => b.TextContent.Trim())
            .ShouldBe(["Season", "Episode", "Status", "First Run", "Duration", "Title"]);
    }

    [Fact]
    public void SortStateOutlivesTheTable()
    {
        // Arrange
        EpisodesFilterState state = new();
        IRenderedComponent<EpisodeTable> first = RenderTable(state, false, Episode("b", 1, 2), Episode("a", 1, 1));
        ClickHeader(first, "Episode");

        // Act
        IRenderedComponent<EpisodeTable> second = RenderTable(state, false, Episode("b", 1, 2), Episode("a", 1, 1));

        // Assert
        Titles(second).ShouldBe(["a", "b"]);
    }

    [Fact]
    public void SortChipListsEveryColumnWithoutDescription_EvenOnAShortList()
    {
        // Act
        IRenderedComponent<EpisodeTable> cut = RenderTable(new(), false, Episode("a"));

        // Assert
        cut.FindAll(".sort-chip select option").Select(o => o.TextContent)
            .ShouldBe(["Default", "Season", "Episode", "Status", "First Run", "Duration", "Title"]);
    }

    [Fact]
    public void TenEpisodes_HaveNoSearchOrFilters()
    {
        // Act
        IRenderedComponent<EpisodeTable> cut = RenderTable(new(), false, Many(10));

        // Assert
        cut.FindAll(".filter-search, .filter-clear, .filter-chip--select:not(.sort-chip *)").ShouldBeEmpty();
    }

    [Fact]
    public void ElevenEpisodes_HaveSearchMatchStatusAndClear()
    {
        // Act
        IRenderedComponent<EpisodeTable> cut = RenderTable(new(), false, Many(11));

        // Assert
        cut.FindAll(".filter-search").Count.ShouldBe(1);
        cut.FindAll("select[aria-label='Match filter'], select[aria-label='Status filter']").Count.ShouldBe(2);
        cut.Find(".filter-clear").TextContent.ShouldBe("Clear filters");
        cut.Find("select[aria-label='Status filter']").QuerySelectorAll("option").Select(o => o.TextContent)
            .ShouldBe(["All", "In library", "Downloading", "Failed", "Missing", "Not tracked"]);
    }

    [Fact]
    public void SearchMatchesTitleAndDescription()
    {
        // Arrange
        EpisodeSummary[] episodes = [.. Many(10), Episode("Refur", description: "bjargar skóginum")];
        IRenderedComponent<EpisodeTable> cut = RenderTable(new(), false, episodes);

        // Act
        cut.Find(".filter-search").Input("SKÓGINUM");

        // Assert
        Titles(cut).ShouldBe(["Refur"]);
        cut.Find(".filter-search").Input("episode 003");
        Titles(cut).ShouldBe(["Episode 003"]);
    }

    [Theory]
    [InlineData(LibraryStatusFilter.InLibrary, new[] { "lib" })]
    [InlineData(LibraryStatusFilter.Downloading, new[] { "down" })]
    [InlineData(LibraryStatusFilter.Failed, new[] { "fail" })]
    [InlineData(LibraryStatusFilter.Missing, new[] { "miss" })]
    [InlineData(LibraryStatusFilter.NotTracked, new[] { "nt" })]
    public void StatusFilterSelectsTheStatusesTheMoviesPageDoes(LibraryStatusFilter filter, string[] expected)
    {
        // Arrange
        EpisodeSummary[] episodes =
        [
            .. Many(10),
            Episode("lib", 2, 1, LibraryStatus.InLibraryViaRuvarr),
            Episode("down", 2, 2, LibraryStatus.Importing),
            Episode("fail", 2, 3, LibraryStatus.Exhausted),
            Episode("miss", 2, 4, LibraryStatus.Missing),
            Episode("nt", 2, 5, LibraryStatus.NotTracked),
        ];
        EpisodesFilterState state = new() { FilterStatus = filter };

        // Act
        IRenderedComponent<EpisodeTable> cut = RenderTable(state, false, episodes);

        // Assert
        Titles(cut).ShouldBe(expected);
    }

    [Fact]
    public void MatchFilterSplitsMatchedFromUnmatched()
    {
        // Arrange
        EpisodeSummary[] episodes = [.. Many(10), Episode("loose")];

        // Act
        IRenderedComponent<EpisodeTable> unmatched = RenderTable(new() { FilterMatch = TvdbLinkFilter.Unmatched }, false, episodes);
        IRenderedComponent<EpisodeTable> matched = RenderTable(new() { FilterMatch = TvdbLinkFilter.Matched }, false, episodes);

        // Assert
        Titles(unmatched).ShouldBe(["loose"]);
        Titles(matched).Length.ShouldBe(10);
    }

    [Fact]
    public void WhenNothingMatches_ShowsAMessageAndKeepsTheFilters()
    {
        // Arrange
        IRenderedComponent<EpisodeTable> cut = RenderTable(new(), false, Many(11));

        // Act
        cut.Find(".filter-search").Input("zzz");

        // Assert
        cut.Find(".empty-message").TextContent.ShouldBe("No episodes match your search.");
        cut.FindAll(".filter-search, .filter-clear").Count.ShouldBe(2);
        cut.FindAll("table").ShouldBeEmpty();
    }

    [Fact]
    public void ClearFilters_KeepsTheSortAndIsNotEnabledBySortAlone()
    {
        // Arrange
        EpisodesFilterState state = new();
        IRenderedComponent<EpisodeTable> cut = RenderTable(state, false, Many(11));
        ClickHeader(cut, "Title");

        // Act
        bool enabledBySortAlone = !cut.Find(".filter-clear").HasAttribute("disabled");
        cut.Find(".filter-search").Input("episode");
        cut.Find(".filter-clear").Click();

        // Assert
        enabledBySortAlone.ShouldBeFalse();
        state.HasActiveFilters.ShouldBeFalse();
        state.Sort.IsSorted.ShouldBeTrue();
    }

    [Fact]
    public void MovieTable_HasNoSortingSearchOrFilters()
    {
        // Act
        IRenderedComponent<EpisodeTable> cut = RenderTable(new(), true, Episode("film"));

        // Assert
        cut.FindAll("button.list-sort, .filter-panel, .sort-chip").ShouldBeEmpty();
    }

    [Fact]
    public void BothRetryButtonsUseTheDownloadIconAndTheRetryDownloadLabel()
    {
        // Arrange
        EpisodeSummary failedByStatus = Episode("a", 1, 1);
        failedByStatus = failedByStatus with { LibraryStatus = new LibraryStatusView(LibraryStatus.Failed, RetryEpisodeRuvId: "a") };
        EpisodeSummary failedNow = Episode("b", 1, 2);

        // Act
        IRenderedComponent<EpisodeTable> cut = Render<EpisodeTable>(p => p
            .Add(x => x.Episodes, [failedByStatus, failedNow])
            .Add(x => x.Failed, new HashSet<string> { "b" }));

        // Assert
        IReadOnlyList<IElement> buttons = cut.FindAll("button[title='Retry download']");
        buttons.Count.ShouldBe(2);
        buttons.ShouldAllBe(b => b.QuerySelector("svg")!.GetAttribute("aria-label") == "Retry download");
    }
}
