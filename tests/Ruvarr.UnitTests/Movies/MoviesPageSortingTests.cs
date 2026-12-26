using AngleSharp.Dom;

using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Commands.RetryDownloadQueueItem;
using Ruvarr.Movies.Filters;
using Ruvarr.Movies.Queries.GetMovies;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Commands.RefreshProgram;
using Ruvarr.Settings;
using Ruvarr.Testing.Logging;
using Ruvarr.UnitTests.Activity;

using Shouldly;

using MoviesPage = Ruvarr.Movies.Movies;

namespace Ruvarr.UnitTests.Movies;

public sealed class MoviesPageSortingTests : BunitContext
{
    private readonly ActivityHarness _h = new();
    private readonly ISettingsStore _settings = Substitute.For<ISettingsStore>();
    private readonly IRequestHandler<GetMoviesQuery, IReadOnlyList<MovieSummary>> _moviesHandler =
        Substitute.For<IRequestHandler<GetMoviesQuery, IReadOnlyList<MovieSummary>>>();
    private readonly MoviesFilterState _filterState = new();

    public MoviesPageSortingTests()
    {
        Services.AddSingleton<ILogger<MoviesPage>>(new RecordingLogger<MoviesPage>());
        Services.AddSingleton(_h.Monitor);
        Services.AddSingleton(new ProgramRefreshNotifier(TimeProvider.System));
        Services.AddSingleton<IDomainEventBroadcaster>(_h.Broadcaster);
        Services.AddSingleton(_filterState);
        Services.AddSingleton(_settings);
        Services.AddTransient(_ => _moviesHandler);
        Services.AddTransient(_ => Substitute.For<IRequestHandler<RetryDownloadQueueItemCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<RefreshProgramCommand>>());
        _settings.Current.Returns(new RuvarrSettings { RadarrBaseAddress = "http://radarr", RadarrApiKey = "key" });
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private static MovieSummary Movie(int id, string name, string? tmdb = null, int year = 2000, LibraryStatus? status = null) =>
        new(id, name, null, 90, null, tmdb, tmdb is null ? null : year, tmdb is null ? null : id, null, null,
            status is { } s ? new LibraryStatusView(s) : null, "RÚV", null);

    private IRenderedComponent<MoviesPage> RenderWith(params MovieSummary[] movies)
    {
        _moviesHandler.Handle(Arg.Any<GetMoviesQuery>(), Arg.Any<CancellationToken>()).Returns(movies);
        IRenderedComponent<MoviesPage> cut = Render<MoviesPage>();
        cut.WaitForElement(".list-table tbody tr");
        return cut;
    }

    private static IElement Header(IRenderedComponent<MoviesPage> cut, string text) =>
        cut.FindAll("thead th").Single(th => th.TextContent.Trim().TrimEnd('↑', '↓') == text);

    private static void ClickHeader(IRenderedComponent<MoviesPage> cut, string text) =>
        Header(cut, text).QuerySelector("button")!.Click();

    private static string[] Names(IRenderedComponent<MoviesPage> cut) =>
        [.. cut.FindAll("tbody td.list-title .program-link").Select(a => a.TextContent)];

    [Fact]
    public void StatusSortsInTheAscendingOrder_WithRowsWithoutStatusLast_InBothDirections()
    {
        // Arrange
        IRenderedComponent<MoviesPage> cut = RenderWith(
            Movie(1, "ViaRuvarr", "t", status: LibraryStatus.InLibraryViaRuvarr),
            Movie(2, "NoStatus"),
            Movie(3, "InLibrary", "t", status: LibraryStatus.InLibrary),
            Movie(4, "NotTracked", "t", status: LibraryStatus.NotTracked),
            Movie(5, "Importing", "t", status: LibraryStatus.Importing),
            Movie(6, "Pending", "t", status: LibraryStatus.Pending),
            Movie(7, "Downloading", "t", status: LibraryStatus.Downloading),
            Movie(8, "Missing", "t", status: LibraryStatus.Missing),
            Movie(9, "Exhausted", "t", status: LibraryStatus.Exhausted),
            Movie(10, "Failed", "t", status: LibraryStatus.Failed));

        // Act
        ClickHeader(cut, "Status");
        string[] ascending = Names(cut);
        ClickHeader(cut, "Status");
        string[] descending = Names(cut);

        // Assert
        ascending.ShouldBe(["Exhausted", "Failed", "Missing", "Downloading", "Pending", "Importing", "NotTracked", "InLibrary", "ViaRuvarr", "NoStatus"]);
        descending.ShouldBe(["ViaRuvarr", "InLibrary", "NotTracked", "Importing", "Pending", "Downloading", "Missing", "Exhausted", "Failed", "NoStatus"]);
    }

    [Fact]
    public void StatusSortKeepsTheNormalOrder_WhenRadarrIsNotConfigured()
    {
        // Arrange
        _settings.Current.Returns(RuvarrSettings.Empty);
        IRenderedComponent<MoviesPage> cut = RenderWith(
            Movie(1, "A", "t", status: LibraryStatus.InLibrary), Movie(2, "B", "t", status: LibraryStatus.Missing));

        // Act
        ClickHeader(cut, "Status");

        // Assert
        Names(cut).ShouldBe(["A", "B"]);
    }

    [Fact]
    public void StatusSortFollowsTheStatus_WhenRadarrBecomesConfiguredWhileThePageIsOpen()
    {
        // Arrange
        _settings.Current.Returns(RuvarrSettings.Empty);
        IRenderedComponent<MoviesPage> cut = RenderWith(
            Movie(1, "A", "t", status: LibraryStatus.InLibrary), Movie(2, "B", "t", status: LibraryStatus.Missing));
        ClickHeader(cut, "Status");

        // Act
        _settings.Current.Returns(new RuvarrSettings { RadarrBaseAddress = "http://radarr", RadarrApiKey = "key" });
        cut.Render();

        // Assert
        Names(cut).ShouldBe(["B", "A"]);
    }

    [Fact]
    public void TmdbSortsByTitleThenYear_WithUnmatchedRowsLast()
    {
        // Arrange
        IRenderedComponent<MoviesPage> cut = RenderWith(
            Movie(1, "One", "Zed"), Movie(2, "Two"), Movie(3, "Three", "Alpha", 2010), Movie(4, "Four", "Alpha", 1999));

        // Act
        ClickHeader(cut, "TMDB");
        string[] ascending = Names(cut);
        ClickHeader(cut, "TMDB");
        string[] descending = Names(cut);

        // Assert
        ascending.ShouldBe(["Four", "Three", "One", "Two"]);
        descending.ShouldBe(["One", "Three", "Four", "Two"]);
    }

    [Fact]
    public void ThreeClicksOnRuv_SortAscending_Descending_ThenRestoreTheNormalOrder()
    {
        // Arrange
        IRenderedComponent<MoviesPage> cut = RenderWith(Movie(1, "Bbb"), Movie(2, "Ccc"), Movie(3, "Aaa"));

        // Act
        ClickHeader(cut, "RÚV");
        string[] ascending = Names(cut);
        ClickHeader(cut, "RÚV");
        string[] descending = Names(cut);
        ClickHeader(cut, "RÚV");

        // Assert
        ascending.ShouldBe(["Aaa", "Bbb", "Ccc"]);
        descending.ShouldBe(["Ccc", "Bbb", "Aaa"]);
        Names(cut).ShouldBe(["Bbb", "Ccc", "Aaa"]);
        cut.FindAll("thead th[aria-sort]").ShouldBeEmpty();
    }

    [Fact]
    public void KeepsTheExplicitTableRolesOnSortableHeaders()
    {
        IRenderedComponent<MoviesPage> cut = RenderWith(Movie(1, "A"));

        IElement header = Header(cut, "RÚV");

        header.GetAttribute("role").ShouldBe("columnheader");
        header.GetAttribute("scope").ShouldBe("col");
        cut.FindAll("thead th button").Count.ShouldBe(3);
    }

    [Fact]
    public void TheSortChipOffersTheSortableColumns_AndTheSortSurvivesReopeningThePage()
    {
        // Arrange
        IRenderedComponent<MoviesPage> cut = RenderWith(Movie(1, "B"), Movie(2, "A"));

        // Act
        string[] options = [.. cut.FindAll("select[aria-label='Sort by'] option").Select(o => o.TextContent)];
        cut.Find("select[aria-label='Sort by']").Change(MoviesSortColumn.Name.ToString());
        cut.Dispose();
        IRenderedComponent<MoviesPage> reopened = Render<MoviesPage>();
        reopened.WaitForElement(".list-table tbody tr");

        // Assert
        options.ShouldBe(["Default", "RÚV", "TMDB", "Status"]);
        Names(reopened).ShouldBe(["A", "B"]);
    }

    [Fact]
    public void ASortAlone_DoesNotEnableClearFilters()
    {
        IRenderedComponent<MoviesPage> cut = RenderWith(Movie(1, "A"));

        ClickHeader(cut, "RÚV");

        cut.Find(".filter-clear").HasAttribute("disabled").ShouldBeTrue();
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _h.DisposeAsync();
    }
}
