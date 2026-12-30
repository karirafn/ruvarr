using AngleSharp.Dom;

using Bunit;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web.Virtualization;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Activity;
using Ruvarr.Components.Lists;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Commands.RetryDownloadQueueItem;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Commands.RefreshProgram;
using Ruvarr.Programs.Filters;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Movies.Filters;
using Ruvarr.Movies.Queries.GetMovies;
using Ruvarr.Programs.Events;
using Ruvarr.Programs.Queries.SearchTmdbMovies;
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
    private readonly IRequestHandler<RefreshProgramCommand> _refreshHandler = Substitute.For<IRequestHandler<RefreshProgramCommand>>();
    private readonly RecordingLogger<MoviesPage> _logger = new();
    private readonly MoviesFilterState _filterState = new();
    private readonly ProgramRefreshNotifier _refreshNotifier = new(TimeProvider.System);
    private readonly IRequestHandler<SearchTmdbMoviesQuery, IReadOnlyList<TmdbMovieSuggestion>> _tmdbSearch =
        Substitute.For<IRequestHandler<SearchTmdbMoviesQuery, IReadOnlyList<TmdbMovieSuggestion>>>();

    public MoviesPageTests()
    {
        Services.AddSingleton<ILogger<MoviesPage>>(_logger);
        Services.AddSingleton(_h.Monitor);
        Services.AddSingleton(_refreshNotifier);
        Services.AddSingleton(TimeProvider.System);
        _tmdbSearch.Handle(Arg.Any<SearchTmdbMoviesQuery>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<TmdbMovieSuggestion>)[new TmdbMovieSuggestion(771, "The Family Stone", 2005, 103, null)]);
        Services.AddTransient(_ => _tmdbSearch);
        Services.AddTransient(_ => _refreshHandler);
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
        LibraryStatusView? status = null,
        string? foreignName = null,
        string channel = "RÚV",
        Uri? ruvUrl = null,
        bool isLeftUnmatched = false) =>
        new(ruvId, name, foreignName, 99, null, tmdbTitle, tmdbTitle is null ? null : 2005, tmdbTitle is null ? null : 771, null,
            tmdbTitle is null ? null : radarr, status, channel, ruvUrl, isLeftUnmatched);

    private static LibraryStatusView Status(LibraryStatus status, string? retryEpisode = null) =>
        new(status, RetryEpisodeRuvId: retryEpisode);

    private static LibraryStatusView Failed(string retryEpisode = "E1") => Status(LibraryStatus.Failed, retryEpisode);

    private IRenderedComponent<MoviesPage> RenderPage()
    {
        IRenderedComponent<MoviesPage> cut = Render<MoviesPage>();
        cut.WaitForElement(".list-table");
        return cut;
    }

    private static IElement Row(IRenderedComponent<MoviesPage> cut) => cut.Find(".list-table tbody tr");

    [Fact]
    public void MarksTheRowMatched_WhenTheMovieHasATmdbTitle()
    {
        GivenMovies(Movie());

        IRenderedComponent<MoviesPage> cut = RenderPage();

        Row(cut).ClassList.ShouldContain("list-row--matched");
    }

    [Fact]
    public void ShowsUnmatched_ForAnUnmatchedMovie()
    {
        GivenMovies(Movie(tmdbTitle: null));

        IRenderedComponent<MoviesPage> cut = RenderPage();

        cut.Find("td.list-match .list-muted").TextContent.ShouldBe("Unmatched");
    }

    [Fact]
    public void ShowsLeftUnmatched_WhenTheUserRemovedTheMatch()
    {
        GivenMovies(Movie(tmdbTitle: null, isLeftUnmatched: true));

        IRenderedComponent<MoviesPage> cut = RenderPage();

        cut.Find("td.list-match .list-muted").TextContent.ShouldBe("Left unmatched");
    }

    [Fact]
    public async Task Reloads_WhenAProgramsMatchIsRemoved()
    {
        GivenMovies(Movie());
        IRenderedComponent<MoviesPage> cut = RenderPage();
        GivenMovies(Movie(tmdbTitle: null, isLeftUnmatched: true));

        _h.Broadcaster.Publish(new ProgramUnmatchedEvent(1, "Stone-fjölskyldan"));

        await cut.WaitForAssertionAsync(() => cut.Find("td.list-match .list-muted").TextContent.ShouldBe("Left unmatched"));
    }

    [Fact]
    public void LeavesTheRowUnmarked_WhenTheMovieHasNoTmdbTitle()
    {
        GivenMovies(Movie(tmdbTitle: null));

        IRenderedComponent<MoviesPage> cut = RenderPage();

        Row(cut).ClassList.ShouldNotContain("list-row--matched");
    }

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
    public void SizesTheVirtualizedRowsAndTheRowHeightPropertyFromTheSharedRowHeight()
    {
        // Arrange
        GivenMovies(Movie());

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        cut.FindComponent<Virtualize<MovieSummary>>().Instance.ItemSize.ShouldBe(ListRow.Height);
        cut.Find(".list-table-scroll").GetAttribute("style")!.ShouldContain($"--list-row-height: {ListRow.Height}px");
    }

    [Fact]
    public void ShowsTheTmdbTitleAsAClampedName_WhenMatchedWithoutATmdbId()
    {
        // Arrange
        GivenMovies(Movie() with { TmdbMovieId = null });

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        cut.Find("td.list-match .list-match-name").TextContent.ShouldBe("The Family Stone (2005)");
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
        ActionLabels(row).ShouldNotContain("Retry download");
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
        cut.FindAll(".list-table th").Select(th => th.TextContent.Trim()).ShouldBe(["Poster", "RÚV", "TMDB", "Status", "Actions"]);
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
        IReadOnlyList<IElement> rows = cut.FindAll(".list-table tbody tr");
        ActionLabels(rows[0]).ShouldBe(["Match movie", "Refresh"]);
        ActionLabels(rows[1]).ShouldBe(["Fix Match", "Refresh"]);
    }

    private static string[] ActionLabels(IElement row) =>
        [.. row.QuerySelectorAll(".list-actions button").Select(b => b.GetAttribute("aria-label") ?? "")];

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
        IElement[] buttons = [.. cut.FindAll(".list-actions button")];
        buttons.Select(b => b.GetAttribute("aria-label")).ShouldBe(["Match movie", "Refresh", "Add to Radarr", "Fix Match", "Refresh", "Retry download", "Fix Match", "Refresh"]);
        buttons.ShouldAllBe(b => b.ClassList.Contains("icon-button") && b.GetAttribute("title") == b.GetAttribute("aria-label"));
        buttons.ShouldAllBe(b => b.TextContent.Trim() == "");
    }

    [Fact]
    public void ActionsSitInFixedSlots_WithBothAddToRadarrAndRetryShown()
    {
        // Arrange
        GivenMovies(Movie(radarr: RadarrMovieStatus.NotTracked, status: Failed(), ruvUrl: new Uri("https://www.ruv.is/x/1")));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        IElement[] slots = [.. Row(cut).QuerySelectorAll(".row-actions > *")];
        slots.Select(e => e.GetAttribute("aria-label")).ShouldBe(["Add to Radarr", "Retry download", "Fix Match", "View on RÚV", "Refresh"]);
    }

    [Fact]
    public void KeepsEmptySlots_ForRowsWithoutAnAction()
    {
        // Arrange
        GivenMovies(Movie());

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        IElement[] slots = [.. Row(cut).QuerySelectorAll(".row-actions > *")];
        slots.Length.ShouldBe(5);
        slots.Select(e => e.ClassList.Contains("row-action-slot--empty")).ShouldBe([true, true, false, true, false]);
    }

    [Fact]
    public void LinksToRuv_WhenTheMovieHasAnRuvPage()
    {
        // Arrange
        GivenMovies(Movie(ruvUrl: new Uri("https://www.ruv.is/sjonvarp/spila/x/1")));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        cut.Find("a[aria-label='View on RÚV']").GetAttribute("href").ShouldBe("https://www.ruv.is/sjonvarp/spila/x/1");
    }

    [Fact]
    public void LinksAMatchedTitleToTmdb()
    {
        // Arrange
        GivenMovies(Movie());

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        IElement link = Row(cut).QuerySelector(".list-match a")!;
        link.GetAttribute("href").ShouldBe("https://www.themoviedb.org/movie/771");
        link.GetAttribute("title").ShouldBe("View on TMDB");
        link.TextContent.ShouldBe("The Family Stone (2005)");
    }

    [Fact]
    public void RetryHasTheTooltipAndLabel_RetryDownload()
    {
        // Arrange
        GivenMovies(Movie(status: Failed()));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        IElement retry = Row(cut).QuerySelector("button[aria-label='Retry download']")!;
        retry.GetAttribute("title").ShouldBe("Retry download");
    }

    [Fact]
    public void Refresh_SendsTheCommand_AndShowsQueued()
    {
        // Arrange
        GivenMovies(Movie(ruvId: 7));
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Act
        Row(cut).QuerySelector("button[aria-label='Refresh']")!.Click();

        // Assert
        cut.WaitForAssertion(() => _refreshHandler.Received(1).Handle(Arg.Is<RefreshProgramCommand>(c => c.RuvId == 7), Arg.Any<CancellationToken>()));
        Row(cut).QuerySelector("[title='Queued for refresh']").ShouldNotBeNull();
    }

    [Fact]
    public void ShowsTheRefreshingSpinner_AndNoRefreshButton_WhileTheProgramIsProcessing()
    {
        // Arrange
        GivenMovies(Movie(ruvId: 7));
        IRenderedComponent<MoviesPage> cut = RenderPage();
        _refreshNotifier.Enqueue(7, "Stone-fjölskyldan");
        _refreshNotifier.MarkProcessing(7);

        // Act
        _h.Broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());

        // Assert
        cut.WaitForAssertion(() =>
        {
            Row(cut).QuerySelector("[aria-label='Refreshing']").ShouldNotBeNull();
            Row(cut).QuerySelector("button[aria-label='Refresh']").ShouldBeNull();
        });
    }

    [Fact]
    public void OpenedWhileTheMovieIsQueuedForRefresh_FirstRenderWithDataShowsTheClock()
    {
        // Arrange
        GivenMovies(Movie(ruvId: 7));
        _refreshNotifier.Enqueue(7, "Stone-fjölskyldan");

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        Row(cut).QuerySelector("[aria-label='Pending']").ShouldNotBeNull();
        Row(cut).QuerySelector("button[aria-label='Refresh']").ShouldBeNull();
    }

    [Fact]
    public async Task TheSpinnerClears_WhenTheMonitorReportsTheRunEnded_AfterTheQueueEventWasReadEarly()
    {
        // Arrange
        GivenMovies(Movie(ruvId: 7));
        await _h.SeedProgramAsync(7, "Stone-fjölskyldan", matched: false, "a");
        await _h.RefreshAsync(7);
        IRenderedComponent<MoviesPage> cut = RenderPage();
        // The queue event reaches the page before the monitor has seen the movie leave the queue.
        _h.Broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());
        await cut.WaitForAssertionAsync(() => Row(cut).QuerySelector("[aria-label='Refreshing']").ShouldNotBeNull(), TimeSpan.FromSeconds(10));

        // Act
        _h.CompleteSync(7);
        _h.Time.Advance(ActivityMonitor.ThrottleInterval);

        // Assert
        await cut.WaitForAssertionAsync(() => Row(cut).QuerySelector("button[aria-label='Refresh']").ShouldNotBeNull(), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task OpenedWhileTheMovieIsInTheRefreshRunButNotQueued_FirstRenderWithDataShowsTheSpinner()
    {
        // Arrange
        GivenMovies(Movie(ruvId: 7));
        await _h.SeedProgramAsync(7, "Stone-fjölskyldan", matched: false, "a");
        await _h.RefreshAsync(7);

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        Row(cut).QuerySelector("[aria-label='Refreshing']").ShouldNotBeNull();
        Row(cut).QuerySelector("button[aria-label='Refresh']").ShouldBeNull();
    }

    [Fact]
    public void FixMatch_OpensTheMatchDialogInFixMode_WithTheCurrentMovieMarked()
    {
        // Arrange
        GivenMovies(Movie());
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Act
        Row(cut).QuerySelector("button[aria-label='Fix Match']")!.Click();

        // Assert
        cut.WaitForAssertion(() =>
            cut.Find("dialog .suggestion-item--selected .suggestion-meta").TextContent.ShouldContain("current"));
        JSInterop.VerifyInvoke("showDialog");
    }

    [Fact]
    public void MatchMovie_OpensTheMatchDialog_WithNoCurrentMovie()
    {
        // Arrange
        GivenMovies(Movie(tmdbTitle: null));
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Act
        Row(cut).QuerySelector("button[aria-label='Match movie']")!.Click();

        // Assert
        cut.WaitForAssertion(() => cut.FindAll("dialog .suggestion-item--movie").Count.ShouldBe(1));
        cut.Find("dialog .suggestion-item--movie .suggestion-meta").TextContent.ShouldNotContain("current");
        cut.Find("dialog h2").TextContent.ShouldBe("Match \"Stone-fjölskyldan\" to a movie");
    }

    [Fact]
    public void HidesAForeignName_EqualToTheRuvNameIgnoringCase_ButKeepsTheRuntime()
    {
        // Arrange
        GivenMovies(Movie(name: "Madeline", foreignName: "MADELINE"));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        Row(cut).QuerySelector(".list-secondary")!.TextContent.ShouldBe("99 min");
    }

    [Fact]
    public void ShowsMoreFiltersCount_AndClearResetsBoth()
    {
        // Arrange
        GivenMovies(Movie(channel: "RÚV"), Movie(name: "B", ruvId: 2, channel: "RÚV 2"));
        _filterState.FilterForeignName = ForeignNameFilter.HasForeignName;
        IRenderedComponent<MoviesPage> cut = RenderPage();
        cut.Find("select[aria-label='Channel filter']").Change("RÚV 2");

        // Act
        string counted = cut.Find(".filter-toggle b").TextContent;
        cut.Find(".filter-clear").Click();

        // Assert
        counted.ShouldBe("2");
        _filterState.FilterChannel.ShouldBe(string.Empty);
        _filterState.FilterForeignName.ShouldBe(ForeignNameFilter.All);
    }

    [Fact]
    public void FiltersByChannel()
    {
        // Arrange
        GivenMovies(Movie(name: "A", channel: "RÚV"), Movie(name: "B", ruvId: 2, channel: "RÚV 2"));
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Act
        cut.Find("select[aria-label='Channel filter']").Change("RÚV 2");

        // Assert
        cut.FindAll(".list-table tbody tr").Count.ShouldBe(1);
        Row(cut).QuerySelector(".program-link")!.TextContent.ShouldBe("B");
    }

    [Fact]
    public void ResetsTheChannelFilter_WhenNoLoadedMovieHasIt()
    {
        // Arrange
        _filterState.FilterChannel = "Gone";
        GivenMovies(Movie());

        // Act
        RenderPage();

        // Assert
        _filterState.FilterChannel.ShouldBe(string.Empty);
    }

    [Fact]
    public void ForeignNameFilter_IsSentToTheQuery()
    {
        // Arrange
        GivenMovies(Movie());
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Act
        cut.Find("select[aria-label='Foreign name filter']").Change(ForeignNameFilter.NoForeignName.ToString());

        // Assert
        cut.WaitForAssertion(() => _moviesHandler.Received().Handle(Arg.Is<GetMoviesQuery>(q => q.HasForeignName == false), Arg.Any<CancellationToken>()));
    }

    [Fact]
    public void AddsANewProgram_WhenProgramCreatedIsPublished()
    {
        // Arrange
        GivenMovies(Movie(name: "A"));
        IRenderedComponent<MoviesPage> cut = RenderPage();
        GivenMovies(Movie(name: "A"), Movie(name: "B", ruvId: 2));

        // Act
        _h.Broadcaster.Publish(new ProgramCreatedEvent(new RuvProgramBuilder().Build()));

        // Assert
        cut.WaitForAssertion(() => cut.FindAll(".list-table tbody tr").Count.ShouldBe(2), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void ShowsAddToRadarr_ForAMatchedMovieThatRadarrDoesNotTrack()
    {
        // Arrange
        GivenMovies(Movie(radarr: RadarrMovieStatus.NotTracked));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        ActionLabels(Row(cut)).ShouldBe(["Add to Radarr", "Fix Match", "Refresh"]);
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
        Row(cut).QuerySelector(".list-actions button[aria-label='Add to Radarr']")!.Click();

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
        IReadOnlyList<IElement> rows = cut.FindAll(".list-table tbody tr");
        ActionLabels(rows[0]).ShouldBe(["Retry download", "Fix Match", "Refresh"]);
        ActionLabels(rows[1]).ShouldBe(["Fix Match", "Refresh"]);
    }

    [Fact]
    public void Retry_TargetsTheEpisodeThatOwnsTheFailedItem()
    {
        // Arrange
        GivenMovies(Movie(status: Failed(retryEpisode: "OTHER-PROGRAM-EPISODE")));
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Act
        Row(cut).QuerySelector(".list-actions button[aria-label='Retry download']")!.Click();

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
        _h.StartDownload(item, streamSeconds: 100);
        _h.Downloads.ReportProgress(new FfmpegProgressData(420, TimeSpan.FromSeconds(42)));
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

    [Fact]
    public async Task ShowsFinishingUpWithAFullRingOnTheDownloadingRow_OnceTheFileHasArrived()
    {
        // Arrange
        _h.StartDownload(new DownloadQueueItemBuilder().Build(), streamSeconds: 100);
        _h.FinishDownload();
        _h.Time.Advance(ActivityMonitor.VisibleAfter);
        await ActivityHarness.WaitForAsync(() => _h.Monitor.Current.Download as DownloadFinishing);
        GivenMovies(Movie(name: "Endursýning", status: Status(LibraryStatus.Downloading)));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        IElement status = Row(cut).QuerySelector("td.movies-status .library-status")!;
        status.GetAttribute("title").ShouldBe("Finishing up");
        status.QuerySelector(".library-status__ring-arc")!.GetAttribute("stroke-dasharray").ShouldBe("100 100");
    }

    [Theory]
    [InlineData("list-match", "TMDB")]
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
    [InlineData("list-poster-cell")]
    [InlineData("list-title")]
    [InlineData("list-actions")]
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
    [InlineData(".list-table", "table")]
    [InlineData(".list-table thead", "rowgroup")]
    [InlineData(".list-table tbody", "rowgroup")]
    [InlineData(".list-table thead tr", "row")]
    [InlineData(".list-table tbody tr", "row")]
    [InlineData(".list-table th", "columnheader")]
    [InlineData(".list-table td", "cell")]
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

    [Fact]
    public async Task TheChosenForeignNameAndChannel_SurviveLeavingAndReopeningThePage()
    {
        // Arrange
        GivenMovies(Movie(channel: "RÚV"), Movie(name: "B", ruvId: 2, channel: "RÚV 2"));
        IRenderedComponent<MoviesPage> first = RenderPage();
        await first.Find("select[aria-label='Foreign name filter']").ChangeAsync(new ChangeEventArgs { Value = ForeignNameFilter.HasForeignName.ToString() });
        await first.Find("select[aria-label='Channel filter']").ChangeAsync(new ChangeEventArgs { Value = "RÚV 2" });
        await first.WaitForAssertionAsync(() =>
            _moviesHandler.Received(1).Handle(Arg.Is<GetMoviesQuery>(q => q.HasForeignName == true), Arg.Any<CancellationToken>()));
        await DisposeComponentsAsync();
        _moviesHandler.ClearReceivedCalls();

        // Act
        IRenderedComponent<MoviesPage> reopened = RenderPage();

        // Assert
        await _moviesHandler.Received(1).Handle(Arg.Is<GetMoviesQuery>(q => q.HasForeignName == true), Arg.Any<CancellationToken>());
        reopened.Find("select[aria-label='Channel filter']").GetAttribute("value").ShouldBe("RÚV 2");
        reopened.FindAll(".list-table tbody tr").Count.ShouldBe(1);
        reopened.Find(".filter-toggle b").TextContent.ShouldBe("2");
    }
    private void GivenReload(int[] first, int[] second) =>
        _moviesHandler.Handle(Arg.Any<GetMoviesQuery>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromResult<IReadOnlyList<MovieSummary>>([.. first.Select(id => Movie(name: $"Movie {id}", ruvId: id))]),
            Task.FromResult<IReadOnlyList<MovieSummary>>([.. second.Select(id => Movie(name: $"Movie {id}", ruvId: id))]));

    private void GivenRowsOnScreen(params string[] ids) =>
        JSInterop.Setup<string[]>("listRowsOnScreen", i => i.Arguments.Count == 1 && Equals(i.Arguments[0], ListRow.Height)).SetResult(ids);

    private static string[] RowIds(IRenderedComponent<MoviesPage> cut) =>
        [.. cut.FindAll(".list-table tbody tr[data-id]").Select(r => r.GetAttribute("data-id")!)];

    // Virtualize keeps calling JS on the renderer's thread after a render, and bUnit records those calls in
    // a list that is not thread-safe, so the invocations are read on the renderer's dispatcher.
    private Task<object?[]> ShiftsAsync() =>
        Renderer.Dispatcher.InvokeAsync(() => (object?[])[.. JSInterop.Invocations.Where(i => i.Identifier == "shiftListOnRender").Select(i => i.Arguments[0])]);

    [Theory]
    [InlineData(new[] { 1, 9, 2, 3, 4 }, 1)]
    [InlineData(new[] { 1, 3, 4 }, -1)]
    [InlineData(new[] { 2, 3, 1, 4 }, -1)]
    public async Task HoldsTheFirstRowOnScreen_WhenAReloadChangesRowsAboveIt(int[] reloaded, int rows)
    {
        // Arrange
        GivenReload([1, 2, 3, 4], reloaded);
        GivenRowsOnScreen("3", "4");
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Act
        _h.Broadcaster.Publish(new DownloadCompletedEvent(new DownloadQueueItemBuilder().Build()));

        // Assert
        await cut.WaitForAssertionAsync(() => RowIds(cut).ShouldBe([.. reloaded.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture))]));
        (await ShiftsAsync()).ShouldBe([rows * ListRow.Height]);
    }

    [Fact]
    public async Task DoesNotShift_WhenAFilterChangeReloads()
    {
        // Arrange
        GivenReload([1, 2, 3, 4], [1, 9, 2, 3, 4]);
        GivenRowsOnScreen("3", "4");
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Act
        await cut.Find("select[aria-label='Match filter']").ChangeAsync(new ChangeEventArgs { Value = MovieMatchFilter.Matched.ToString() });

        // Assert
        await cut.WaitForAssertionAsync(() => RowIds(cut).ShouldBe(["1", "9", "2", "3", "4"]));
        (await ShiftsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task ReloadsWithoutShifting_WhenTheRowsOnScreenAreUnknown()
    {
        // Arrange
        GivenReload([1, 2, 3, 4], [1, 9, 2, 3, 4]);
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Act
        _h.Broadcaster.Publish(new DownloadCompletedEvent(new DownloadQueueItemBuilder().Build()));

        // Assert
        await cut.WaitForAssertionAsync(() => RowIds(cut).ShouldBe(["1", "9", "2", "3", "4"]));
        (await ShiftsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task ReloadsWithoutShifting_WhenReadingTheRowsOnScreenFails()
    {
        // Arrange
        GivenReload([1, 2, 3, 4], [1, 9, 2, 3, 4]);
        JSInterop.Setup<string[]>("listRowsOnScreen", _ => true).SetException(new Microsoft.JSInterop.JSException("script bug"));
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Act
        _h.Broadcaster.Publish(new DownloadCompletedEvent(new DownloadQueueItemBuilder().Build()));

        // Assert
        await cut.WaitForAssertionAsync(() => RowIds(cut).ShouldBe(["1", "9", "2", "3", "4"]));
        (await ShiftsAsync()).ShouldBeEmpty();
    }
}
