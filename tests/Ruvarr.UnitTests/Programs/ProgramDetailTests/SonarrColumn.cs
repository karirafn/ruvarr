using AngleSharp.Dom;

using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs;
using Ruvarr.Downloads.Commands.RetryDownloadQueueItem;
using Ruvarr.Programs.Commands.DownloadEpisode;
using Ruvarr.Programs.Commands.RefreshProgram;
using Ruvarr.Programs.Queries.GetProgram;
using Ruvarr.Programs.Queries.GetProgramEpisodes;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.ProgramDetailTests;

public sealed class SonarrColumn : BunitContext
{
    private readonly Ruvarr.UnitTests.Activity.ActivityHarness _activity = new();

    private const int ProgramRuvId = 42;

    private readonly List<EpisodeSummary> _episodes = [];

    public SonarrColumn()
    {
        Services.AddSingleton(new ProgramRefreshNotifier(TimeProvider.System));
        Services.AddSingleton(_activity.Monitor);

        IDomainEventBroadcaster broadcaster = Substitute.For<IDomainEventBroadcaster>();
        broadcaster
            .Subscribe<QueueChangedEvent<ProgramRefreshQueueItemSummary>>(Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<QueueChangedEvent<ProgramRefreshQueueItemSummary>>());
        broadcaster
            .Subscribe<Ruvarr.Downloads.Events.DownloadCompletedEvent>(Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<Ruvarr.Downloads.Events.DownloadCompletedEvent>());
        broadcaster
            .Subscribe<Ruvarr.Programs.Events.EpisodeMatchedEvent>(Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<Ruvarr.Programs.Events.EpisodeMatchedEvent>());
        broadcaster
            .Subscribe<Ruvarr.Programs.Events.ProgramMatchedTvdbEvent>(Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<Ruvarr.Programs.Events.ProgramMatchedTvdbEvent>());
        broadcaster
            .Subscribe<Ruvarr.Programs.Events.ProgramMatchedTmdbEvent>(Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<Ruvarr.Programs.Events.ProgramMatchedTmdbEvent>());
        Services.AddSingleton(broadcaster);
        Ruvarr.Settings.ISettingsStore settings = Substitute.For<Ruvarr.Settings.ISettingsStore>();
        settings.Current.Returns(Ruvarr.Settings.RuvarrSettings.Empty);
        Services.AddSingleton(settings);

        ProgramSummary program = new(
            Channel: "RÚV",
            ProgramName: "Kastljós",
            ProgramRuvId: ProgramRuvId,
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
            EpisodeCount: 0,
            ManualSeasons: [],
            ParsedSeasonToken: null,
            ParsedSeasonNumber: null,
            IsMovieCandidate: false,
            ForeignName: null,
            RuvRuntimeMinutes: null,
            TmdbMovieId: null);

        IRequestHandler<GetProgramQuery, ProgramSummary?> programHandler =
            Substitute.For<IRequestHandler<GetProgramQuery, ProgramSummary?>>();
        programHandler
            .Handle(Arg.Any<GetProgramQuery>(), Arg.Any<CancellationToken>())
            .Returns(program);
        Services.AddTransient(_ => programHandler);

        IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> episodesHandler =
            Substitute.For<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();
        episodesHandler
            .Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>())
            .Returns(_ => _episodes);
        Services.AddTransient(_ => episodesHandler);

        Services.AddTransient(_ => Substitute.For<IRequestHandler<RefreshProgramCommand>>());
        Services.AddTransient<IRequestHandler<Ruvarr.Programs.Commands.MatchProgram.MatchProgramCommand>>(
            _ => Substitute.For<IRequestHandler<Ruvarr.Programs.Commands.MatchProgram.MatchProgramCommand>>());
        Services.AddTransient<IRequestHandler<Ruvarr.Programs.Queries.SearchTvdbSeries.SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>(
            _ => Substitute.For<IRequestHandler<Ruvarr.Programs.Queries.SearchTvdbSeries.SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>());

        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private readonly IRequestHandler<DownloadEpisodeCommand> _downloadHandler = Substitute.For<IRequestHandler<DownloadEpisodeCommand>>();
    private readonly IRequestHandler<RetryDownloadQueueItemCommand> _retryHandler = Substitute.For<IRequestHandler<RetryDownloadQueueItemCommand>>();

    private void GivenEpisode(SonarrEpisodeStatus? sonarr, LibraryStatusView? status = null)
    {
        IReadOnlyList<TvdbEpisodeSummary> matches = sonarr is SonarrEpisodeStatus linkStatus
            ? [new TvdbEpisodeSummary(100, 1, 1, linkStatus, false, null)]
            : [];

        _episodes.Add(new EpisodeSummary(
            EpisodeTitle: "Þáttur 1",
            EpisodeRuvId: "ep1",
            EpisodeDescription: "",
            TvdbMatches: matches,
            FirstRun: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            RuvUrl: null,
            Duration: TimeSpan.FromMinutes(30),
            SonarrStatus: sonarr,
            LibraryStatus: status));
    }

    private IRenderedComponent<ProgramDetail> RenderDetail()
    {
        Services.AddTransient(_ => _downloadHandler);
        Services.AddTransient(_ => _retryHandler);
        return Render<ProgramDetail>(parameters => parameters.Add(p => p.RuvId, ProgramRuvId));
    }

    private IElement RenderStatusCell() => RenderDetail().Find(".episodes-table tbody tr td:nth-child(3)");

    [Fact]
    public void Header_PlacesStatusColumnAfterEpisode()
    {
        // Arrange
        GivenEpisode(SonarrEpisodeStatus.Downloaded, new LibraryStatusView(LibraryStatus.InLibrary));

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderDetail();

        // Assert
        IReadOnlyList<string> headers = [.. cut.FindAll(".episodes-table thead th").Select(th => th.TextContent.Trim())];
        headers.Take(3).ShouldBe(["Season", "Episode", "Status"]);
        cut.FindAll(".episodes-table thead th:not([scope='col'])").ShouldBeEmpty();
    }

    [Theory]
    [InlineData(LibraryStatus.InLibrary, "In library")]
    [InlineData(LibraryStatus.InLibraryViaRuvarr, "In library · via Ruvarr")]
    [InlineData(LibraryStatus.Missing, "Missing")]
    [InlineData(LibraryStatus.NotTracked, "Not tracked")]
    [InlineData(LibraryStatus.Pending, "Pending")]
    public void StatusCell_ShowsTheEpisodesLibraryStatus_AsIconWithTitleAndLabel(LibraryStatus status, string words)
    {
        // Arrange
        GivenEpisode(SonarrEpisodeStatus.Downloaded, new LibraryStatusView(status));

        // Act
        IElement cell = RenderStatusCell();

        // Assert
        cell.QuerySelector(".library-status")!.GetAttribute("title").ShouldBe(words);
        (cell.QuerySelector("svg[aria-label]")?.GetAttribute("aria-label") ?? cell.QuerySelector(".library-status__text")!.TextContent).ShouldBe(words);
    }

    [Fact]
    public void StatusCell_IsEmpty_ForAnUnmatchedEpisodeWithoutDownloadItems()
    {
        // Arrange
        GivenEpisode(sonarr: null);

        // Act
        IElement cell = RenderStatusCell();

        // Assert
        cell.Children.ShouldBeEmpty();
        cell.TextContent.Trim().ShouldBeEmpty();
    }

    [Fact]
    public void StatusCell_ShowsTheDownloadsStatus_ForAnUnmatchedEpisodeWithADownloadItem()
    {
        // Arrange
        GivenEpisode(sonarr: null, new LibraryStatusView(LibraryStatus.Pending));

        // Act
        IElement cell = RenderStatusCell();

        // Assert
        cell.QuerySelector(".library-status")!.GetAttribute("title").ShouldBe("Pending");
    }

    [Theory]
    [InlineData(LibraryStatus.Failed, "Retry download")]
    [InlineData(LibraryStatus.Exhausted, "Retry download")]
    [InlineData(LibraryStatus.Pending, null)]
    [InlineData(LibraryStatus.Downloading, null)]
    [InlineData(LibraryStatus.Importing, null)]
    [InlineData(LibraryStatus.InLibrary, "Download")]
    [InlineData(LibraryStatus.InLibraryViaRuvarr, "Download")]
    [InlineData(LibraryStatus.Missing, "Download")]
    [InlineData(LibraryStatus.NotTracked, "Download")]
    public void RowButton_FollowsTheLibraryStatus(LibraryStatus status, string? expectedTitle)
    {
        // Arrange
        GivenEpisode(SonarrEpisodeStatus.Missing, new LibraryStatusView(status, RetryEpisodeRuvId: status is LibraryStatus.Failed or LibraryStatus.Exhausted ? "ep1" : null));

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderDetail();

        // Assert
        cut.FindAll(".row-actions button[title='Download'], .row-actions button[title='Retry download']")
            .Select(b => b.GetAttribute("title")).ToArray()
            .ShouldBe(expectedTitle is null ? [] : [expectedTitle]);
    }

    [Fact]
    public void RowButton_IsDownload_ForAnEpisodeWithNoStatus()
    {
        // Arrange
        GivenEpisode(sonarr: null);

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderDetail();

        // Assert
        cut.FindAll("button[title='Download']").Count.ShouldBe(1);
    }

    [Fact]
    public void Retry_RetriesTheItemsEpisode_AndReloadsTheStatus()
    {
        // Arrange
        GivenEpisode(SonarrEpisodeStatus.Missing, new LibraryStatusView(LibraryStatus.Failed, RetryEpisodeRuvId: "ep1"));
        IRenderedComponent<ProgramDetail> cut = RenderDetail();
        _episodes.Clear();
        GivenEpisode(SonarrEpisodeStatus.Missing, new LibraryStatusView(LibraryStatus.Pending));

        // Act
        cut.Find("button[title='Retry download']").Click();

        // Assert
        cut.WaitForAssertion(() => cut.Find(".library-status").GetAttribute("title").ShouldBe("Pending"));
        _retryHandler.Received(1).Handle(Arg.Is<RetryDownloadQueueItemCommand>(c => c.EpisodeRuvId == "ep1"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Download_ShowsPendingWithNoButton_OnceTheItemExists()
    {
        // Arrange
        GivenEpisode(SonarrEpisodeStatus.Missing, new LibraryStatusView(LibraryStatus.Missing));
        _downloadHandler.Handle(Arg.Any<DownloadEpisodeCommand>(), Arg.Any<CancellationToken>()).Returns(RuvarrResult.Success);
        IRenderedComponent<ProgramDetail> cut = RenderDetail();
        _episodes.Clear();
        GivenEpisode(SonarrEpisodeStatus.Missing, new LibraryStatusView(LibraryStatus.Pending));

        // Act
        cut.Find("button[title='Download']").Click();

        // Assert
        cut.WaitForAssertion(() => cut.Find(".library-status").GetAttribute("title").ShouldBe("Pending"));
        cut.FindAll(".row-actions button[title='Download']").ShouldBeEmpty();
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _activity.DisposeAsync();
    }
}
