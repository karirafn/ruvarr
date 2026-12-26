using AngleSharp.Dom;

using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs;
using Ruvarr.Settings;
using Ruvarr.Programs.Commands.RefreshProgram;
using Ruvarr.Programs.Queries.GetProgram;
using Ruvarr.Programs.Queries.GetProgramEpisodes;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.ProgramDetailTests;

public sealed class MovieHeader : BunitContext
{
    private readonly Ruvarr.UnitTests.Activity.ActivityHarness _activity = new();

    private const int ProgramRuvId = 42;

    private readonly List<EpisodeSummary> _episodes = [];
    private readonly ISettingsStore _settings = Substitute.For<ISettingsStore>();
    private readonly IRequestHandler<GetProgramQuery, ProgramSummary?> _programHandler =
        Substitute.For<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

    public MovieHeader()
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
        _settings.Current.Returns(new RuvarrSettings { RadarrBaseAddress = "http://radarr", RadarrApiKey = "key" });
        Services.AddSingleton(_settings);

        Services.AddTransient(_ => _programHandler);

        IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> episodesHandler =
            Substitute.For<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();
        episodesHandler
            .Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>())
            .Returns(_ => _episodes);
        Services.AddTransient(_ => episodesHandler);
        Services.AddTransient(_ => Substitute.For<IRequestHandler<RefreshProgramCommand>>());

        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private void GivenProgram(bool isMovieCandidate, int? tmdbMovieId, string? tmdbTitle, int? tmdbYear, RadarrMovieStatus? radarrStatus, LibraryStatusView? libraryStatus = null) =>
        _programHandler
            .Handle(Arg.Any<GetProgramQuery>(), Arg.Any<CancellationToken>())
            .Returns(new ProgramSummary(
                Channel: "RÚV",
                ProgramName: "Stone-fjölskyldan",
                ProgramRuvId: ProgramRuvId,
                IsMonitored: false,
                HasMissingEpisodes: false,
                SeriesName: null,
                TvdbUrl: null,
                TvdbSeriesId: null,
                RuvUrl: new Uri("https://www.ruv.is/sjonvarp/spila/stone/42"),
                EpisodeMatchStatus: EpisodeMatchStatus.NoneMatched,
                ImageUrl: null,
                IsMovieMatch: tmdbMovieId is not null,
                Description: null,
                EpisodeCount: 1,
                ManualSeasons: [],
                ParsedSeasonToken: null,
                ParsedSeasonNumber: null,
                IsMovieCandidate: isMovieCandidate,
                ForeignName: null,
                RuvRuntimeMinutes: 99,
                TmdbMovieId: tmdbMovieId,
                TmdbTitle: tmdbTitle,
                TmdbYear: tmdbYear,
                RadarrStatus: radarrStatus,
                LibraryStatus: libraryStatus));

    private IRenderedComponent<ProgramDetail> RenderDetail() =>
        Render<ProgramDetail>(parameters => parameters.Add(p => p.RuvId, ProgramRuvId));

    [Fact]
    public void ShowsTitleTmdbBadgeRuvBadgeStatusAndFixMatchForAMatchedMovie()
    {
        // Arrange
        GivenProgram(true, 771, "The Family Stone", 2005, RadarrMovieStatus.Missing, new LibraryStatusView(LibraryStatus.Missing));

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderDetail();

        // Assert
        IElement meta = cut.Find(".series-meta");
        meta.TextContent.ShouldContain("The Family Stone (2005)");
        cut.Find("a[data-brand=\"tmdb\"]").GetAttribute("href").ShouldBe("https://www.themoviedb.org/movie/771");
        cut.Find("a[data-brand=\"ruv\"]").ShouldNotBeNull();
        meta.QuerySelector(".library-status")!.GetAttribute("title").ShouldBe("Missing");
        meta.TextContent.ShouldContain("Fix Match");
    }

    [Fact]
    public void HidesSeasonSelectorTvdbChipsAndAddToSonarrForAMovie()
    {
        // Arrange
        GivenProgram(true, 771, "The Family Stone", 2005, RadarrMovieStatus.NotTracked);

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderDetail();

        // Assert
        cut.FindAll(".season-selector-trigger").ShouldBeEmpty();
        cut.FindAll("a[data-brand=\"tvdb\"]").ShouldBeEmpty();
        cut.FindAll(".badge--tvdb-create").ShouldBeEmpty();
        cut.Find(".series-meta").TextContent.ShouldNotContain("Add to Sonarr");
    }

    [Fact]
    public void HidesTheSonarrMonitoredPillForAMovie()
    {
        // Arrange
        GivenProgram(true, 771, "The Family Stone", 2005, RadarrMovieStatus.NotTracked);

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderDetail();

        // Assert
        cut.FindAll(".program-header-meta .status-pill").ShouldBeEmpty();
    }

    [Fact]
    public void ShowsNoTmdbTitleOrBadgeForAnUnmatchedCandidate()
    {
        // Arrange
        GivenProgram(true, null, null, null, null);

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderDetail();

        // Assert
        cut.FindAll("a[data-brand=\"tmdb\"]").ShouldBeEmpty();
        cut.FindAll(".series-name").ShouldBeEmpty();
        cut.Find(".series-meta").TextContent.ShouldContain("Match movie");
    }

    [Fact]
    public void EpisodeTableShowsAiredLengthStatusAndDownloadColumns()
    {
        // Arrange
        GivenProgram(true, 771, "The Family Stone", 2005, RadarrMovieStatus.Downloaded, new LibraryStatusView(LibraryStatus.InLibrary));
        _episodes.Add(new EpisodeSummary("Stone", "E1", "d", [], new DateTime(2025, 12, 20, 0, 0, 0, DateTimeKind.Utc), null, TimeSpan.FromMinutes(99), null));

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderDetail();

        // Assert
        cut.FindAll(".episodes-table th").Select(th => th.TextContent.Trim()).ShouldBe(["Aired", "Length", "Status", "Actions"]);
        cut.Find(".episodes-table td.col-date").TextContent.ShouldBe("2025-12-20");
        cut.Find(".episodes-table .library-status").GetAttribute("title").ShouldBe("In library");
        cut.Find(".episodes-table button[title=Download]").ShouldNotBeNull();
    }

    [Fact]
    public void ShowsNoEpisodeCountOrStripForAMovie()
    {
        // Arrange
        GivenProgram(true, 771, "The Family Stone", 2005, RadarrMovieStatus.Downloaded, new LibraryStatusView(LibraryStatus.InLibrary));
        _episodes.Add(new EpisodeSummary("Stone", "E1", "d", [], new DateTime(2025, 12, 20, 0, 0, 0, DateTimeKind.Utc), null, TimeSpan.FromMinutes(99), null));
        _episodes.Add(new EpisodeSummary("Stone", "E2", "d", [], new DateTime(2025, 12, 21, 0, 0, 0, DateTimeKind.Utc), null, TimeSpan.FromMinutes(99), null));

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderDetail();

        // Assert
        cut.FindAll(".episode-strip").ShouldBeEmpty();
    }

    [Fact]
    public void HeaderShowsTheMovieStatusWithItsWords_InPlaceOfThePill()
    {
        // Arrange
        GivenProgram(true, 771, "The Family Stone", 2005, RadarrMovieStatus.Downloaded, new LibraryStatusView(LibraryStatus.InLibraryViaRuvarr));

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderDetail();

        // Assert
        IElement badge = cut.Find(".series-meta .library-status");
        badge.GetAttribute("title").ShouldBe("In library · via Ruvarr");
        badge.ClassList.ShouldContain("library-status--words");
        cut.FindAll(".status-pill").ShouldBeEmpty();
    }

    [Fact]
    public void HeaderAndTableShowNoStatus_WhenTheProgramHasNone()
    {
        // Arrange
        GivenProgram(true, 771, "The Family Stone", 2005, RadarrMovieStatus.Downloaded, libraryStatus: null);
        _episodes.Add(new EpisodeSummary("Stone", "E1", "d", [], new DateTime(2025, 12, 20, 0, 0, 0, DateTimeKind.Utc), null, TimeSpan.FromMinutes(99), null));

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderDetail();

        // Assert
        cut.FindAll(".library-status").ShouldBeEmpty();
    }

    [Fact]
    public void MovieRow_OffersRetry_ForAFailedDownloadOfAnotherProgramMatchedToTheMovie()
    {
        // Arrange
        GivenProgram(true, 771, "The Family Stone", 2005, RadarrMovieStatus.Missing, new LibraryStatusView(LibraryStatus.Failed, RetryEpisodeRuvId: "other-program-episode"));
        _episodes.Add(new EpisodeSummary("Stone", "E1", "d", [], new DateTime(2025, 12, 20, 0, 0, 0, DateTimeKind.Utc), null, TimeSpan.FromMinutes(99), null));

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderDetail();

        // Assert
        cut.FindAll(".episodes-table button[title='Retry download']").Count.ShouldBe(1);
        cut.FindAll(".episodes-table button[title=Download]").ShouldBeEmpty();
    }

    private static string[] HeaderButtonLabels(IRenderedComponent<ProgramDetail> cut) =>
        [.. cut.FindAll(".series-meta button").Select(b => b.TextContent.Trim())];

    [Fact]
    public void ShowsAddToRadarr_ForAMatchedMovieThatRadarrDoesNotTrack()
    {
        // Arrange
        GivenProgram(true, 771, "The Family Stone", 2005, RadarrMovieStatus.NotTracked);

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderDetail();

        // Assert
        HeaderButtonLabels(cut).ShouldContain("Add to Radarr");
    }

    [Theory]
    [InlineData(RadarrMovieStatus.Missing)]
    [InlineData(RadarrMovieStatus.Downloaded)]
    public void HidesAddToRadarr_ForAMovieThatRadarrTracks(RadarrMovieStatus status)
    {
        // Arrange
        GivenProgram(true, 771, "The Family Stone", 2005, status);

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderDetail();

        // Assert
        HeaderButtonLabels(cut).ShouldNotContain("Add to Radarr");
    }

    [Fact]
    public void HidesAddToRadarr_WhenRadarrIsNotConfigured()
    {
        // Arrange
        _settings.Current.Returns(RuvarrSettings.Empty);
        GivenProgram(true, 771, "The Family Stone", 2005, RadarrMovieStatus.NotTracked);

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderDetail();

        // Assert
        HeaderButtonLabels(cut).ShouldNotContain("Add to Radarr");
    }

    [Fact]
    public void HidesAddToRadarr_ForAnUnmatchedCandidate()
    {
        // Arrange
        GivenProgram(true, null, null, null, null);

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderDetail();

        // Assert
        HeaderButtonLabels(cut).ShouldNotContain("Add to Radarr");
    }

    [Fact]
    public void AddToRadarr_OpensTheDialogTitledWithTheTmdbTitleAndYear()
    {
        // Arrange
        GivenProgram(true, 771, "The Family Stone", 2005, RadarrMovieStatus.NotTracked);
        IRenderedComponent<ProgramDetail> cut = RenderDetail();

        // Act
        cut.FindAll(".series-meta button").Single(b => b.TextContent.Trim() == "Add to Radarr").Click();

        // Assert
        cut.WaitForAssertion(() =>
            cut.Find(".radarr-add-title").TextContent.Trim().ShouldBe("Add The Family Stone (2005) to Radarr"));
        JSInterop.VerifyInvoke("showDialog");
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _activity.DisposeAsync();
    }
}
