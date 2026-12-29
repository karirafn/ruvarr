using AngleSharp.Dom;

using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Programs.Components;
using Ruvarr.Programs.Filters;
using Ruvarr.Programs.Queries.GetPrograms;
using Ruvarr.ProgramRefreshQueue.Notifiers;

using Shouldly;

using ProgramsPage = Ruvarr.Programs.Programs;

namespace Ruvarr.UnitTests.Programs;

public sealed class BrandIconLinks : BunitContext
{
    private static readonly Uri RuvUrl = new("https://www.ruv.is/sjonvarp/spila/x/1");
    private static readonly Uri TvdbUrl = new("https://thetvdb.com/series/x");

    public BrandIconLinks()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private static ProgramSummary Program(bool isMovie = false, Uri? tvdbUrl = null, Uri? ruvUrl = null, int? tmdbMovieId = null) =>
        new(
            Channel: "RÚV",
            ProgramName: "Kastljós",
            ProgramRuvId: 42,
            IsMonitored: false,
            HasMissingEpisodes: false,
            SeriesName: tvdbUrl is null ? null : "Series",
            TvdbUrl: tvdbUrl,
            TvdbSeriesId: tvdbUrl is null ? null : 7,
            RuvUrl: ruvUrl,
            EpisodeMatchStatus: EpisodeMatchStatus.NoneMatched,
            ImageUrl: null,
            IsMovieMatch: isMovie,
            Description: null,
            EpisodeCount: 0,
            ManualSeasons: [],
            ParsedSeasonToken: null,
            ParsedSeasonNumber: null,
            IsMovieCandidate: isMovie,
            ForeignName: null,
            RuvRuntimeMinutes: null,
            TmdbMovieId: tmdbMovieId,
            TmdbTitle: tmdbMovieId is null ? null : "Movie",
            TmdbYear: tmdbMovieId is null ? null : 1990);

    private static EpisodeSummary Episode(Uri? ruvUrl, Uri? tvdbUrl) =>
        new("Title", "ep-1", "Description",
            tvdbUrl is null ? [] : [new TvdbEpisodeSummary(1, 1, 1, SonarrEpisodeStatus.Missing, false, tvdbUrl)],
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), ruvUrl, TimeSpan.FromMinutes(30), null);

    private static void ShouldBeIconLink(IElement link, string label, string href)
    {
        link.GetAttribute("title").ShouldBe($"View on {label}");
        link.GetAttribute("aria-label").ShouldBe($"View on {label}");
        link.GetAttribute("href").ShouldBe(href);
        link.GetAttribute("target").ShouldBe("_blank");
        link.GetAttribute("rel").ShouldBe("noopener noreferrer");
    }

    [Fact]
    public void EpisodeRowRendersTvdbAndRuvIconLinks()
    {
        IRenderedComponent<EpisodeTable> cut = Render<EpisodeTable>(p => p
            .Add(x => x.Episodes, [Episode(RuvUrl, TvdbUrl)]));

        ShouldBeIconLink(cut.Find("a[data-brand=\"tvdb\"]"), "TVDB", TvdbUrl.ToString());
        ShouldBeIconLink(cut.Find("a[data-brand=\"ruv\"]"), "RÚV", RuvUrl.ToString());
    }

    [Fact]
    public void EpisodeRowWithoutLinksRendersHiddenPlaceholdersAndNoLinks()
    {
        IRenderedComponent<EpisodeTable> cut = Render<EpisodeTable>(p => p
            .Add(x => x.Episodes, [Episode(null, null)]));

        cut.FindAll("a[data-brand]").ShouldBeEmpty();
        cut.FindAll(".row-action-slot--empty[aria-hidden=\"true\"]").Count.ShouldBe(2);
    }

    [Fact]
    public void SeriesHeaderRendersTvdbAndRuvIconLinks()
    {
        IRenderedComponent<ProgramHeader> cut = Render<ProgramHeader>(p => p
            .Add(x => x.Program, Program(tvdbUrl: TvdbUrl, ruvUrl: RuvUrl)));

        ShouldBeIconLink(cut.Find("a[data-brand=\"tvdb\"]"), "TVDB", TvdbUrl.ToString());
        ShouldBeIconLink(cut.Find("a[data-brand=\"ruv\"]"), "RÚV", RuvUrl.ToString());
    }

    [Fact]
    public void MovieHeaderRendersTmdbAndRuvIconLinks()
    {
        IRenderedComponent<ProgramHeader> cut = Render<ProgramHeader>(p => p
            .Add(x => x.Program, Program(isMovie: true, ruvUrl: RuvUrl, tmdbMovieId: 771)));

        ShouldBeIconLink(cut.Find("a[data-brand=\"tmdb\"]"), "TMDB", "https://www.themoviedb.org/movie/771");
        ShouldBeIconLink(cut.Find("a[data-brand=\"ruv\"]"), "RÚV", RuvUrl.ToString());
    }

    [Fact]
    public async Task ProgramsListRendersRuvIconLink()
    {
        await using Ruvarr.UnitTests.Activity.ActivityHarness activity = new();
        Services.AddSingleton(activity.Monitor);
        IDomainEventBroadcaster broadcaster = Substitute.For<IDomainEventBroadcaster>();
        broadcaster
            .Subscribe<QueueChangedEvent<ProgramRefreshQueueItemSummary>>(Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<QueueChangedEvent<ProgramRefreshQueueItemSummary>>());
        broadcaster
            .Subscribe<Ruvarr.Programs.Events.ProgramCreatedEvent>(Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<Ruvarr.Programs.Events.ProgramCreatedEvent>());
        Services.AddSingleton(broadcaster);
        Services.AddSingleton(new ProgramRefreshNotifier(TimeProvider.System));
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(new ProgramsFilterState());

        IStreamingRequestHandler<GetProgramsQuery, ProgramSummary> handler =
            Substitute.For<IStreamingRequestHandler<GetProgramsQuery, ProgramSummary>>();
        handler
            .Handle(Arg.Any<GetProgramsQuery>(), Arg.Any<CancellationToken>())
            .Returns(_ => new[] { Program(ruvUrl: RuvUrl) }.ToAsyncEnumerable());
        Services.AddTransient(_ => handler);

        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();
        await cut.WaitForStateAsync(() => cut.FindAll("a[data-brand=\"ruv\"]").Count > 0);

        ShouldBeIconLink(cut.Find("a[data-brand=\"ruv\"]"), "RÚV", RuvUrl.ToString());
    }
}
