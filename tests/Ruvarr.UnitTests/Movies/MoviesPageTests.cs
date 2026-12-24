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
    private readonly RecordingLogger<MoviesPage> _logger = new();

    public MoviesPageTests()
    {
        Services.AddSingleton<ILogger<MoviesPage>>(_logger);
        Services.AddSingleton(_h.Monitor);
        Services.AddSingleton<IDomainEventBroadcaster>(_h.Broadcaster);
        Services.AddSingleton(new MoviesFilterState());
        _settings.Current.Returns(RadarrConfigured);
        Services.AddSingleton(_settings);
        Services.AddTransient(_ => _moviesHandler);
        Services.AddTransient(_ => Substitute.For<IRequestHandler<RetryDownloadQueueItemCommand>>());
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private void GivenMovies(params MovieSummary[] movies) =>
        _moviesHandler.Handle(Arg.Any<GetMoviesQuery>(), Arg.Any<CancellationToken>()).Returns(movies);

    private static MovieSummary Movie(
        string name = "Stone-fjölskyldan",
        int ruvId = 1,
        string? tmdbTitle = "The Family Stone",
        RadarrMovieStatus? radarr = RadarrMovieStatus.Missing,
        MovieDownloadSummary? download = null) =>
        new(ruvId, name, null, 99, null, tmdbTitle, tmdbTitle is null ? null : 2005, tmdbTitle is null ? null : 771, null,
            tmdbTitle is null ? null : radarr, download);

    private static MovieDownloadSummary Download(DownloadQueueStatus status, bool canRetry = false) =>
        new("E1", status, null, null, canRetry);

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
    public void ShowsDashInTheRadarrAndDownloadColumnsAndNoRetry_WhenRadarrIsNotConfigured()
    {
        // Arrange
        _settings.Current.Returns(RuvarrSettings.Empty);
        GivenMovies(Movie(download: Download(DownloadQueueStatus.Failed, canRetry: true)));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        IElement row = Row(cut);
        row.QuerySelectorAll(".unmatched-dash").Select(d => d.TextContent).ShouldBe(["—", "—"]);
        row.QuerySelectorAll(".status-pill").ShouldBeEmpty();
        row.QuerySelectorAll("button").Select(b => b.TextContent).ShouldNotContain("Retry");
    }

    [Fact]
    public void ShowsTheRadarrPillAndDownloadState_WhenRadarrIsConfigured()
    {
        // Arrange
        GivenMovies(Movie(radarr: RadarrMovieStatus.Missing, download: Download(DownloadQueueStatus.Pending)));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        Row(cut).QuerySelectorAll(".status-pill").Select(p => p.TextContent).ShouldBe(["Missing", "Pending"]);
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
        rows[0].QuerySelectorAll(".movies-actions button").Select(b => b.TextContent).ShouldBe(["Match"]);
        rows[1].QuerySelectorAll(".movies-actions button").ShouldBeEmpty();
    }

    private static string[] ActionLabels(IElement row) =>
        [.. row.QuerySelectorAll(".movies-actions button").Select(b => b.TextContent.Trim())];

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
        Row(cut).QuerySelector(".movies-actions button")!.Click();

        // Assert
        cut.Find(".radarr-add-title").TextContent.Trim().ShouldBe("Add The Family Stone (2005) to Radarr");
        JSInterop.VerifyInvoke("showDialog");
    }

    [Fact]
    public void ShowsRetry_OnlyForARetryableDownload()
    {
        // Arrange
        GivenMovies(
            Movie(name: "A", ruvId: 1, download: Download(DownloadQueueStatus.Failed, canRetry: true)),
            Movie(name: "B", ruvId: 2, download: Download(DownloadQueueStatus.Pending)));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        IReadOnlyList<IElement> rows = cut.FindAll(".movies-table tbody tr");
        rows[0].QuerySelectorAll(".movies-actions button").Select(b => b.TextContent).ShouldBe(["Retry"]);
        rows[1].QuerySelectorAll(".movies-actions button").ShouldBeEmpty();
    }

    [Fact]
    public void ReloadsTheDownloadColumn_WhenADownloadCompletes()
    {
        // Arrange
        GivenMovies(Movie(download: Download(DownloadQueueStatus.Downloading)));
        IRenderedComponent<MoviesPage> cut = RenderPage();
        GivenMovies(Movie(download: Download(DownloadQueueStatus.Complete)));

        // Act
        _h.Broadcaster.Publish(new DownloadCompletedEvent(new DownloadQueueItemBuilder().Build()));

        // Assert
        cut.WaitForAssertion(() => Row(cut).TextContent.ShouldContain("Imported"), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void ReloadsTheStatus_WhenARadarrStatusChanges()
    {
        // Arrange
        GivenMovies(Movie(radarr: RadarrMovieStatus.Missing));
        IRenderedComponent<MoviesPage> cut = RenderPage();
        GivenMovies(Movie(radarr: RadarrMovieStatus.Downloaded));

        // Act
        _h.Broadcaster.Publish(new MovieRadarrStatusChangedEvent(new TmdbMovieBuilder().Build()));

        // Assert
        cut.WaitForAssertion(() => Row(cut).TextContent.ShouldContain("Downloaded"), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void ReloadsOnTheNextEvent_AndLogsOneWarning_AfterAReloadFails()
    {
        // Arrange
        _moviesHandler.Handle(Arg.Any<GetMoviesQuery>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromResult<IReadOnlyList<MovieSummary>>([Movie(download: Download(DownloadQueueStatus.Downloading))]),
            Task.FromException<IReadOnlyList<MovieSummary>>(new InvalidOperationException("database down")),
            Task.FromResult<IReadOnlyList<MovieSummary>>([Movie(download: Download(DownloadQueueStatus.Complete))]));
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Act
        _h.Broadcaster.Publish(new DownloadCompletedEvent(new DownloadQueueItemBuilder().Build()));
        _h.Broadcaster.Publish(new DownloadCompletedEvent(new DownloadQueueItemBuilder().Build()));

        // Assert
        cut.WaitForAssertion(() => Row(cut).TextContent.ShouldContain("Imported"), TimeSpan.FromSeconds(10));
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
        GivenMovies(Movie(name: "Endursýning", download: Download(DownloadQueueStatus.Downloading)));

        // Act
        IRenderedComponent<MoviesPage> cut = RenderPage();

        // Assert
        Row(cut).QuerySelector("td:nth-child(5) .status-pill")!.TextContent.ShouldBe("Downloading 42%");
    }

    [Theory]
    [InlineData("movies-tmdb", "TMDB")]
    [InlineData("movies-radarr", "Radarr")]
    [InlineData("movies-download", "Download")]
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
}
