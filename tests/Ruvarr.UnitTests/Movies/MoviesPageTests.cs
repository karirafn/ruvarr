using AngleSharp.Dom;

using Bunit;

using Microsoft.AspNetCore.Components;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Activity;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Commands.RetryDownloadQueueItem;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Movies.Filters;
using Ruvarr.Movies.Queries.GetMovies;
using Ruvarr.Programs.Events;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;
using Ruvarr.Testing.Logging;
using Ruvarr.UnitTests.Activity;

using Shouldly;

using MoviesPage = Ruvarr.Movies.Movies;

namespace Ruvarr.UnitTests.Movies;

public sealed class MoviesPageTests : BunitContext
{
    private static readonly RuvarrSettings RadarrConfigured = new() { RadarrBaseAddress = "http://radarr", RadarrApiKey = "key" };

    private readonly ActivityHarness _h = new();
    private readonly ISettingsStore _settings = Substitute.For<ISettingsStore>();
    private readonly IRequestHandler<GetMoviesQuery, IReadOnlyList<MovieSummary>> _moviesHandler =
        Substitute.For<IRequestHandler<GetMoviesQuery, IReadOnlyList<MovieSummary>>>();
    private readonly IRequestHandler<RetryDownloadQueueItemCommand> _retryHandler = Substitute.For<IRequestHandler<RetryDownloadQueueItemCommand>>();
    private readonly RecordingLogger<MoviesPage> _logger = new();
    private readonly MoviesFilterState _filterState = new();

    public MoviesPageTests()
    {
        Services.AddSingleton<ILogger<MoviesPage>>(_logger);
        Services.AddSingleton(_h.Monitor);
        Services.AddSingleton<IDomainEventBroadcaster>(_h.Broadcaster);
        Services.AddSingleton(_filterState);
        _settings.Current.Returns(RadarrConfigured);
        Services.AddSingleton(_settings);
        Services.AddTransient(_ => _moviesHandler);
        Services.AddTransient(_ => _retryHandler);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private void GivenMovies(params MovieSummary[] movies) =>
        _moviesHandler.Handle(Arg.Any<GetMoviesQuery>(), Arg.Any<CancellationToken>()).Returns(movies);

    private static MovieSummary Movie(
        string name = "Stone-fjölskyldan",
        int ruvId = 1,
        string? tmdbTitle = "The Family Stone",
        RadarrMovieStatus? radarr = RadarrMovieStatus.Missing,
        LibraryStatusView? status = null) =>
        new(ruvId, name, null, 99, null, tmdbTitle, tmdbTitle is null ? null : 2005, tmdbTitle is null ? null : 771, null,
            tmdbTitle is null ? null : radarr, status);

    private static LibraryStatusView Status(LibraryStatus status, string? retryEpisode = null) =>
        new(status, RetryEpisodeRuvId: retryEpisode);

    private static LibraryStatusView Failed(string retryEpisode = "E1") => Status(LibraryStatus.Failed, retryEpisode);

    private IRenderedComponent<MoviesPage> RenderPage()
    {
        IRenderedComponent<MoviesPage> cut = Render<MoviesPage>();
        cut.WaitForElement(".movies-table");
        return cut;
    }

    private static IElement Row(IRenderedComponent<MoviesPage> cut) => cut.Find(".movies-table tbody tr");

    [Fact]
    public void ShowsTheRadarrNotConnectedCard_WithAnOpenSettingsButtonToSettings_WhenRadarrIsNotConfigured()
    {
        // Arrange
        _settings.Current.Returns(RuvarrSettings.Empty);
        GivenMovies(Movie());
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Act
        cut.Find(".movies-notice button").Click();

        // Assert
        cut.Find(".movies-notice").TextContent.ShouldContain("Radarr isn't connected");
        Services.GetRequiredService<NavigationManager>().Uri.ShouldEndWith("/settings");
    }

    [Fact]
    public void HidesTheRadarrNotConnectedCard_WhenRadarrIsConfigured()
    {
        // Arrange
        GivenMovies(Movie());

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        cut.FindAll(".movies-notice").ShouldBeEmpty();
    }

    [Fact]
    public void ShowsNoStatusAndNoRetry_WhenRadarrIsNotConfigured()
    {
        // Arrange
        _settings.Current.Returns(RuvarrSettings.Empty);
        GivenMovies(Movie(status: Failed()));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        IElement row = Row(cut);
        row.QuerySelector("td.movies-status")!.ChildElementCount.ShouldBe(0);
        ActionLabels(row).ShouldNotContain("Retry");
    }

    [Fact]
    public void ShowsTheLibraryStatusInOneStatusColumn_WhenRadarrIsConfigured()
    {
        // Arrange
        GivenMovies(Movie(radarr: RadarrMovieStatus.Missing, status: Status(LibraryStatus.Pending)));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        IElement status = Row(cut).QuerySelector("td.movies-status .library-status")!;
        status.GetAttribute("title").ShouldBe("Pending");
        status.QuerySelector("svg")!.GetAttribute("aria-label").ShouldBe("Pending");
        cut.FindAll(".movies-table th").Select(th => th.TextContent.Trim()).ShouldBe(["Poster", "RÚV", "TMDB", "Status", "Actions"]);
    }

    [Fact]
    public void ShowsNoStatus_WhenTheMovieHasNone()
    {
        // Arrange
        GivenMovies(Movie(name: "Hrútar", tmdbTitle: null));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        Row(cut).QuerySelector("td.movies-status")!.ChildElementCount.ShouldBe(0);
    }

    [Fact]
    public void ShowsMatch_OnlyForAnUnmatchedMovie()
    {
        // Arrange
        GivenMovies(Movie(name: "A", ruvId: 1, tmdbTitle: null), Movie(name: "B", ruvId: 2));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        IReadOnlyList<IElement> rows = cut.FindAll(".movies-table tbody tr");
        ActionLabels(rows[0]).ShouldBe(["Match movie"]);
        rows[1].QuerySelectorAll(".movies-actions button").ShouldBeEmpty();
    }

    private static string[] ActionLabels(IElement row) =>
        [.. row.QuerySelectorAll(".movies-actions button").Select(b => b.GetAttribute("aria-label") ?? "")];

    [Fact]
    public void ActionsAreIconButtons_TitledWithTheirLabel()
    {
        // Arrange
        GivenMovies(
            Movie(name: "A", ruvId: 1, tmdbTitle: null),
            Movie(name: "B", ruvId: 2, radarr: RadarrMovieStatus.NotTracked),
            Movie(name: "C", ruvId: 3, status: Failed()));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        IElement[] buttons = [.. cut.FindAll(".movies-actions button")];
        buttons.Select(b => b.GetAttribute("aria-label")).ShouldBe(["Match movie", "Add to Radarr", "Retry"]);
        buttons.ShouldAllBe(b => b.ClassList.Contains("icon-button") && b.GetAttribute("title") == b.GetAttribute("aria-label"));
        buttons.ShouldAllBe(b => b.TextContent.Trim() == "");
    }

    [Fact]
    public void ShowsAddToRadarr_ForAMatchedMovieThatRadarrDoesNotTrack()
    {
        // Arrange
        GivenMovies(Movie(radarr: RadarrMovieStatus.NotTracked));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        ActionLabels(Row(cut)).ShouldBe(["Add to Radarr"]);
    }

    [Theory]
    [InlineData(RadarrMovieStatus.Missing)]
    [InlineData(RadarrMovieStatus.Downloaded)]
    public void HidesAddToRadarr_ForAMovieThatRadarrTracks(RadarrMovieStatus status)
    {
        // Arrange
        GivenMovies(Movie(radarr: status));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        ActionLabels(Row(cut)).ShouldNotContain("Add to Radarr");
    }

    [Fact]
    public void HidesAddToRadarr_WhenRadarrIsNotConfigured()
    {
        // Arrange
        _settings.Current.Returns(RuvarrSettings.Empty);
        GivenMovies(Movie(radarr: RadarrMovieStatus.NotTracked));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        ActionLabels(Row(cut)).ShouldNotContain("Add to Radarr");
    }

    [Fact]
    public void AddToRadarr_OpensTheDialogTitledWithTheTmdbTitleAndYear()
    {
        // Arrange
        GivenMovies(Movie(radarr: RadarrMovieStatus.NotTracked));
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Act
        Row(cut).QuerySelector(".movies-actions button[aria-label='Add to Radarr']")!.Click();

        // Assert
        cut.Find(".radarr-add-title").TextContent.Trim().ShouldBe("Add The Family Stone (2005) to Radarr");
        JSInterop.VerifyInvoke("showDialog");
    }

    [Fact]
    public void ShowsRetry_OnlyForARetryableDownload()
    {
        // Arrange
        GivenMovies(
            Movie(name: "A", ruvId: 1, status: Failed()),
            Movie(name: "B", ruvId: 2, status: Status(LibraryStatus.Pending)));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        IReadOnlyList<IElement> rows = cut.FindAll(".movies-table tbody tr");
        ActionLabels(rows[0]).ShouldBe(["Retry"]);
        rows[1].QuerySelectorAll(".movies-actions button").ShouldBeEmpty();
    }

    [Fact]
    public void Retry_TargetsTheEpisodeThatOwnsTheFailedItem()
    {
        // Arrange
        GivenMovies(Movie(status: Failed(retryEpisode: "OTHER-PROGRAM-EPISODE")));
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Act
        Row(cut).QuerySelector(".movies-actions button[aria-label='Retry']")!.Click();

        // Assert
        cut.WaitForAssertion(() => _retryHandler.Received(1).Handle(
            Arg.Is<RetryDownloadQueueItemCommand>(c => c.EpisodeRuvId == "OTHER-PROGRAM-EPISODE"), Arg.Any<CancellationToken>()));
    }

    [Fact]
    public void ReloadsTheStatus_WhenADownloadCompletes()
    {
        // Arrange
        GivenMovies(Movie(status: Status(LibraryStatus.Downloading)));
        IRenderedComponent<MoviesPage> cut = RenderPage();
        GivenMovies(Movie(status: Status(LibraryStatus.InLibraryViaRuvarr)));

        // Act
        _h.Broadcaster.Publish(new DownloadCompletedEvent(new DownloadQueueItemBuilder().Build()));

        // Assert
        cut.WaitForAssertion(() => Row(cut).TextContent.ShouldContain("In library · via Ruvarr"), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void ReloadsTheStatus_WhenARadarrStatusChanges()
    {
        // Arrange
        GivenMovies(Movie(radarr: RadarrMovieStatus.Missing, status: Status(LibraryStatus.Missing)));
        IRenderedComponent<MoviesPage> cut = RenderPage();
        GivenMovies(Movie(radarr: RadarrMovieStatus.Downloaded, status: Status(LibraryStatus.InLibrary)));

        // Act
        _h.Broadcaster.Publish(new MovieRadarrStatusChangedEvent(new TmdbMovieBuilder().Build()));

        // Assert
        cut.WaitForAssertion(() => Row(cut).TextContent.ShouldContain("In library"), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void ReloadsOnTheNextEvent_AndLogsOneWarning_AfterAReloadFails()
    {
        // Arrange
        _moviesHandler.Handle(Arg.Any<GetMoviesQuery>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromResult<IReadOnlyList<MovieSummary>>([Movie(status: Status(LibraryStatus.Downloading))]),
            Task.FromException<IReadOnlyList<MovieSummary>>(new InvalidOperationException("database down")),
            Task.FromResult<IReadOnlyList<MovieSummary>>([Movie(status: Status(LibraryStatus.InLibraryViaRuvarr))]));
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Act
        _h.Broadcaster.Publish(new DownloadCompletedEvent(new DownloadQueueItemBuilder().Build()));
        _h.Broadcaster.Publish(new DownloadCompletedEvent(new DownloadQueueItemBuilder().Build()));

        // Assert
        cut.WaitForAssertion(() => Row(cut).TextContent.ShouldContain("In library · via Ruvarr"), TimeSpan.FromSeconds(10));
        _logger.Entries.ShouldBe([(LogLevel.Warning, "Failed to handle DownloadCompletedEvent")]);
    }

    [Fact]
    public async Task ShowsTheLivePercentOnTheDownloadingRow_FromTheActivityRunningWhenThePageOpens()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Build();
        _h.StartDownload(item, totalSize: 1000);
        _h.Downloads.ReportProgress(new FfmpegProgressData(420, TimeSpan.Zero));
        _h.Monitor.OnDownloadProgress();
        _h.Time.Advance(ActivityMonitor.VisibleAfter);
        await ActivityHarness.WaitForAsync(() => _h.Monitor.Current.Download as DownloadRunning);
        GivenMovies(Movie(name: "Endursýning", status: Status(LibraryStatus.Downloading)));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        IElement status = Row(cut).QuerySelector("td.movies-status .library-status")!;
        status.GetAttribute("title").ShouldBe("Downloading 42%");
        status.QuerySelector(".library-status__ring-arc")!.GetAttribute("stroke-dasharray").ShouldBe("42 100");
    }

    [Theory]
    [InlineData("movies-tmdb", "TMDB")]
    [InlineData("movies-status", "Status")]
    public void StatusCells_CarryTheirColumnLabel_ForTheStackedLayout(string cellClass, string label)
    {
        // Arrange
        GivenMovies(Movie());

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        Row(cut).QuerySelector($"td.{cellClass}")!.GetAttribute("data-label").ShouldBe(label);
    }

    [Theory]
    [InlineData("movies-poster-cell")]
    [InlineData("movies-title")]
    [InlineData("movies-actions")]
    public void UnlabelledCells_CarryTheirClass_ForTheStackedLayout(string cellClass)
    {
        // Arrange
        GivenMovies(Movie());

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        Row(cut).QuerySelector($"td.{cellClass}").ShouldNotBeNull();
    }

    [Theory]
    [InlineData(".movies-table", "table")]
    [InlineData(".movies-table thead", "rowgroup")]
    [InlineData(".movies-table tbody", "rowgroup")]
    [InlineData(".movies-table thead tr", "row")]
    [InlineData(".movies-table tbody tr", "row")]
    [InlineData(".movies-table th", "columnheader")]
    [InlineData(".movies-table td", "cell")]
    public void TableParts_KeepTheirTableRole_WhenTheStackedLayoutChangesTheirDisplay(string selector, string role)
    {
        // Arrange
        GivenMovies(Movie(), Movie(name: "Hrútar", ruvId: 2, tmdbTitle: null));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        cut.FindAll(selector).Select(e => e.GetAttribute("role")).ShouldAllBe(r => r == role);
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _h.DisposeAsync();
    }

    [Fact]
    public void ChoosingAMatchFilterValue_QueriesOnceWithThatFilter_AndMarksTheChipActive()
    {
        // Arrange
        GivenMovies(Movie());
        IRenderedComponent<MoviesPage> cut = RenderPage();
        _moviesHandler.ClearReceivedCalls();

        // Act
        cut.Find("select[aria-label='Match filter']").Change(MovieMatchFilter.Unmatched.ToString());

        // Assert
        cut.WaitForAssertion(() =>
        {
            _moviesHandler.ReceivedCalls().Count().ShouldBe(1);
            _moviesHandler.Received(1).Handle(Arg.Is<GetMoviesQuery>(q => q.IsMatched == false), Arg.Any<CancellationToken>());
            cut.Find("select[aria-label='Match filter']").ParentElement!.ClassList.ShouldContain("filter-chip--active");
        });
    }

    [Fact]
    public void TheStatusFilterOffersTheLibraryStatuses_AndQueriesWithTheChosenOne()
    {
        // Arrange
        GivenMovies(Movie());
        IRenderedComponent<MoviesPage> cut = RenderPage();
        _moviesHandler.ClearReceivedCalls();

        // Act
        cut.Find("select[aria-label='Status filter']").Change(LibraryStatusFilter.Failed.ToString());

        // Assert
        cut.FindAll("select[aria-label='Status filter'] option").Select(o => o.TextContent)
            .ShouldBe(["All", "In library", "Downloading", "Failed", "Missing", "Not tracked"]);
        cut.FindAll("select[aria-label='Radarr filter']").ShouldBeEmpty();
        cut.WaitForAssertion(() =>
            _moviesHandler.Received(1).Handle(Arg.Is<GetMoviesQuery>(q => q.Status == LibraryStatusFilter.Failed), Arg.Any<CancellationToken>()));
    }

    private static string TypeChipText(IRenderedComponent<MoviesPage> cut) =>
        cut.Find("select[aria-label='Type filter']").ParentElement!.QuerySelector("b")!.TextContent;

    [Fact]
    public void TheTypeFilterIsFirstInTheFilterRow_WithAllFilmsAndDocumentaries_DefaultingToAll()
    {
        // Arrange
        GivenMovies(Movie());

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        IElement first = cut.Find(".filter-group select");
        first.GetAttribute("aria-label").ShouldBe("Type filter");
        cut.FindAll("select[aria-label='Type filter'] option").Select(o => o.TextContent)
            .ShouldBe(["All", "Films", "Documentaries"]);
        TypeChipText(cut).ShouldBe("All");
        _moviesHandler.Received(1).Handle(Arg.Is<GetMoviesQuery>(q => q.IsFilm == null), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(MovieTypeFilter.Films, true)]
    [InlineData(MovieTypeFilter.Documentaries, false)]
    public void ChoosingAType_QueriesWithTheFilmFlag_AndMarksTheChipActive(MovieTypeFilter type, bool expectedIsFilm)
    {
        // Arrange
        GivenMovies(Movie());
        IRenderedComponent<MoviesPage> cut = RenderPage();
        _moviesHandler.ClearReceivedCalls();

        // Act
        cut.Find("select[aria-label='Type filter']").Change(type.ToString());

        // Assert
        cut.WaitForAssertion(() =>
        {
            _moviesHandler.Received(1).Handle(Arg.Is<GetMoviesQuery>(q => q.IsFilm == expectedIsFilm), Arg.Any<CancellationToken>());
            cut.Find("select[aria-label='Type filter']").ParentElement!.ClassList.ShouldContain("filter-chip--active");
        });
    }

    [Fact]
    public void ChoosingFilmsAndUnmatched_QueriesForUnmatchedFilms()
    {
        // Arrange
        GivenMovies(Movie());
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Act
        cut.Find("select[aria-label='Type filter']").Change(MovieTypeFilter.Films.ToString());
        cut.Find("select[aria-label='Match filter']").Change(MovieMatchFilter.Unmatched.ToString());

        // Assert
        cut.WaitForAssertion(() =>
            _moviesHandler.Received(1).Handle(Arg.Is<GetMoviesQuery>(q => q.IsFilm == true && q.IsMatched == false), Arg.Any<CancellationToken>()));
    }

    [Fact]
    public void ClearFilters_IsEnabledByAType_AndResetsItToAll()
    {
        // Arrange
        GivenMovies(Movie());
        IRenderedComponent<MoviesPage> cut = RenderPage();
        cut.Find("select[aria-label='Type filter']").Change(MovieTypeFilter.Documentaries.ToString());
        cut.WaitForAssertion(() => cut.Find("button.filter-clear").HasAttribute("disabled").ShouldBeFalse());
        _moviesHandler.ClearReceivedCalls();

        // Act
        cut.Find("button.filter-clear").Click();

        // Assert
        cut.WaitForAssertion(() =>
        {
            TypeChipText(cut).ShouldBe("All");
            cut.Find("button.filter-clear").HasAttribute("disabled").ShouldBeTrue();
            _moviesHandler.Received(1).Handle(Arg.Is<GetMoviesQuery>(q => q.IsFilm == null), Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task TheChosenType_SurvivesLeavingAndReopeningThePage()
    {
        // Arrange
        GivenMovies(Movie());
        IRenderedComponent<MoviesPage> first = RenderPage();
        await first.Find("select[aria-label='Type filter']").ChangeAsync(new ChangeEventArgs { Value = MovieTypeFilter.Films.ToString() });
        await first.WaitForAssertionAsync(() =>
            _moviesHandler.Received(1).Handle(Arg.Is<GetMoviesQuery>(q => q.IsFilm == true), Arg.Any<CancellationToken>()));
        await DisposeComponentsAsync();
        _moviesHandler.ClearReceivedCalls();

        // Act
        IRenderedComponent<MoviesPage> reopened = RenderPage();

        // Assert
        TypeChipText(reopened).ShouldBe("Films");
        await _moviesHandler.Received(1).Handle(Arg.Is<GetMoviesQuery>(q => q.IsFilm == true), Arg.Any<CancellationToken>());
    }
}
