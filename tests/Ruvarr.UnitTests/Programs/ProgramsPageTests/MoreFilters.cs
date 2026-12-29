using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Commands.MatchProgram;
using Ruvarr.Programs.Commands.RefreshProgram;
using Ruvarr.Programs.Events;
using Ruvarr.Programs.Filters;
using Ruvarr.Programs.Queries.GetPrograms;
using Ruvarr.Programs.Queries.SearchTvdbSeries;

using Shouldly;

using ProgramsPage = Ruvarr.Programs.Programs;

namespace Ruvarr.UnitTests.Programs.ProgramsPageTests;

public sealed class MoreFilters : BunitContext
{
    private readonly Ruvarr.UnitTests.Activity.ActivityHarness _activity = new();
    private readonly IStreamingRequestHandler<GetProgramsQuery, ProgramSummary> _programsHandler =
        Substitute.For<IStreamingRequestHandler<GetProgramsQuery, ProgramSummary>>();

    private readonly ProgramsFilterState _filterState = new();

    private ProgramSummary[] _rows = [Summary()];

    public MoreFilters()
    {
        Services.AddSingleton(new ProgramRefreshNotifier(TimeProvider.System));
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(_activity.Monitor);
        IDomainEventBroadcaster broadcaster = Substitute.For<IDomainEventBroadcaster>();
        broadcaster.Subscribe<QueueChangedEvent<ProgramRefreshQueueItemSummary>>(Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<QueueChangedEvent<ProgramRefreshQueueItemSummary>>());
        broadcaster.Subscribe<ProgramCreatedEvent>(Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<ProgramCreatedEvent>());
        Services.AddSingleton(broadcaster);
        Services.AddSingleton(_filterState);

        _programsHandler.Handle(Arg.Any<GetProgramsQuery>(), Arg.Any<CancellationToken>())
            .Returns(_ => _rows.ToAsyncEnumerable());
        Services.AddTransient(_ => _programsHandler);
        Services.AddTransient(_ => Substitute.For<IRequestHandler<RefreshProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<MatchProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>());
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private static ProgramSummary Summary(int id = 1, string name = "Stone-fjölskyldan", string channel = "RÚV") => new(
        Channel: channel,
        ProgramName: name,
        ProgramRuvId: id,
        IsMonitored: false,
        HasMissingEpisodes: false,
        SeriesName: null,
        TvdbUrl: null,
        TvdbSeriesId: null,
        RuvUrl: null,
        EpisodeMatchStatus: EpisodeMatchStatus.NoneMatched,
        ImageUrl: null,
        IsMovieMatch: false,
        Description: null,
        EpisodeCount: 1,
        ManualSeasons: [],
        ParsedSeasonToken: null,
        ParsedSeasonNumber: null,
        IsMovieCandidate: false,
        ForeignName: null,
        RuvRuntimeMinutes: null,
        TmdbMovieId: null,
        TmdbTitle: null,
        TmdbYear: null,
        RadarrStatus: null);

    [Fact]
    public void TheGroupStartsHidden_AndTheButtonIsCollapsed()
    {
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();

        cut.Find("#programs-more-filters").HasAttribute("hidden").ShouldBeTrue();
        AngleSharp.Dom.IElement button = cut.Find("button.filter-toggle");
        button.GetAttribute("aria-expanded").ShouldBe("false");
        button.GetAttribute("aria-controls").ShouldBe("programs-more-filters");
    }

    [Fact]
    public void PressingTheButton_OpensTheGroup_AndPressingAgainHidesIt()
    {
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();

        cut.Find("button.filter-toggle").Click();
        cut.Find("#programs-more-filters").HasAttribute("hidden").ShouldBeFalse();
        cut.Find("button.filter-toggle").GetAttribute("aria-expanded").ShouldBe("true");

        cut.Find("button.filter-toggle").Click();
        cut.Find("#programs-more-filters").HasAttribute("hidden").ShouldBeTrue();
        cut.Find("button.filter-toggle").GetAttribute("aria-expanded").ShouldBe("false");
    }

    [Fact]
    public void WithoutActiveGroupFilters_TheButtonShowsNoCountAndIsNotActive()
    {
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();

        AngleSharp.Dom.IElement button = cut.Find("button.filter-toggle");
        button.ClassList.ShouldNotContain("filter-chip--active");
        button.QuerySelector("b").ShouldBeNull();
    }

    [Fact]
    public void WithActiveGroupFilters_TheButtonShowsTheCount_WhetherOpenOrClosed()
    {
        _filterState.FilterMonitored = MonitoredFilter.Monitored;
        _filterState.FilterForeignName = ForeignNameFilter.HasForeignName;
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();

        AngleSharp.Dom.IElement button = cut.Find("button.filter-toggle");
        button.ClassList.ShouldContain("filter-chip--active");
        button.QuerySelector("b")!.TextContent.ShouldBe("2");

        button.Click();
        cut.Find("button.filter-toggle").QuerySelector("b")!.TextContent.ShouldBe("2");
    }

    [Fact]
    public void ClearFilters_ResetsGroupFilters_AndKeepsTheGroupOpen()
    {
        _filterState.FilterMonitored = MonitoredFilter.Monitored;
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();
        cut.Find("button.filter-toggle").Click();

        cut.Find("button.filter-clear").Click();

        _filterState.ActiveMoreFilterCount.ShouldBe(0);
        cut.Find("#programs-more-filters").HasAttribute("hidden").ShouldBeFalse();
        cut.Find("button.filter-toggle").ClassList.ShouldNotContain("filter-chip--active");
    }

    [Fact]
    public void ClearFilters_ResetsGroupFilters_AndKeepsTheGroupClosed()
    {
        _filterState.FilterMonitored = MonitoredFilter.Monitored;
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();

        cut.Find("button.filter-clear").Click();

        _filterState.ActiveMoreFilterCount.ShouldBe(0);
        cut.Find("#programs-more-filters").HasAttribute("hidden").ShouldBeTrue();
        cut.Find("button.filter-toggle").GetAttribute("aria-expanded").ShouldBe("false");
    }

    [Fact]
    public void TheTableHasNoChannelColumn()
    {
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();
        cut.WaitForElement("table.list-table");

        cut.FindAll("thead th").Select(e => e.TextContent.Trim())
            .ShouldBe(["Poster", "RÚV", "TVDB", "Episodes", "Missing", "Monitored", "Matched", "Actions"]);
    }

    [Fact]
    public void TheChannelFilter_ListsOnlyProgramsOnTheChosenChannel()
    {
        // Arrange
        _rows = [Summary(1, "Kastljós", "RÚV"), Summary(2, "Stundin okkar", "RÚV 2")];
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();
        cut.WaitForElement("tbody tr");
        cut.Find("button.filter-toggle").Click();

        // Act
        cut.Find("select[aria-label='Channel filter']").Change("RÚV 2");

        // Assert
        cut.FindAll("a.program-link").Select(e => e.TextContent).ShouldBe(["Stundin okkar"]);
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _activity.DisposeAsync();
    }
}
