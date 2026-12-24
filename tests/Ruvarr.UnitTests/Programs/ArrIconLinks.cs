using AngleSharp.Dom;

using Bunit;

using Ruvarr.Contracts;
using Ruvarr.Programs.Components;

using Shouldly;

namespace Ruvarr.UnitTests.Programs;

public sealed class ArrIconLinks : BunitContext
{
    private static readonly Uri RuvUrl = new("https://www.ruv.is/sjonvarp/spila/x/1");
    private static readonly Uri SonarrUrl = new("http://h/sonarr/series/radherrann");
    private static readonly Uri RadarrUrl = new("http://h/radarr/movie/771");

    public ArrIconLinks()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private static ProgramSummary Program(bool isMovie, Uri? sonarrUrl = null, Uri? radarrUrl = null) =>
        new(
            Channel: "RÚV",
            ProgramName: "Ráðherrann",
            ProgramRuvId: 42,
            IsMonitored: true,
            HasMissingEpisodes: false,
            SeriesName: null,
            TvdbUrl: null,
            TvdbSeriesId: isMovie ? null : 7,
            RuvUrl: RuvUrl,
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
            TmdbMovieId: isMovie ? 771 : null,
            SonarrUrl: sonarrUrl,
            RadarrUrl: radarrUrl);

    private static void ShouldOpenInNewTab(IElement link, string label, Uri href)
    {
        link.GetAttribute("title").ShouldBe($"Open in {label}");
        link.GetAttribute("aria-label").ShouldBe($"Open in {label}");
        link.GetAttribute("href").ShouldBe(href.ToString());
        link.GetAttribute("target").ShouldBe("_blank");
        link.GetAttribute("rel").ShouldBe("noopener noreferrer");
    }

    [Fact]
    public void SeriesHeader_RendersTheSonarrLinkRightAfterTheRuvLink()
    {
        // Act
        IRenderedComponent<ProgramHeader> cut = Render<ProgramHeader>(p => p
            .Add(x => x.Program, Program(isMovie: false, sonarrUrl: SonarrUrl)));

        // Assert
        IElement link = cut.Find("a[data-brand=\"sonarr\"]");
        ShouldOpenInNewTab(link, "Sonarr", SonarrUrl);
        link.PreviousElementSibling!.GetAttribute("data-brand").ShouldBe("ruv");
    }

    [Fact]
    public void SeriesHeader_RendersNoSonarrLink_WithoutASonarrUrl()
    {
        // Act
        IRenderedComponent<ProgramHeader> cut = Render<ProgramHeader>(p => p
            .Add(x => x.Program, Program(isMovie: false)));

        // Assert
        cut.FindAll("a[data-brand=\"sonarr\"]").ShouldBeEmpty();
    }

    [Fact]
    public void MovieHeader_RendersTheRadarrLinkRightAfterTheRuvLink()
    {
        // Act
        IRenderedComponent<ProgramHeader> cut = Render<ProgramHeader>(p => p
            .Add(x => x.Program, Program(isMovie: true, radarrUrl: RadarrUrl)));

        // Assert
        IElement link = cut.Find("a[data-brand=\"radarr\"]");
        ShouldOpenInNewTab(link, "Radarr", RadarrUrl);
        link.PreviousElementSibling!.GetAttribute("data-brand").ShouldBe("ruv");
    }

    [Fact]
    public void MovieHeader_RendersNoRadarrLink_WithoutARadarrUrl()
    {
        // Act
        IRenderedComponent<ProgramHeader> cut = Render<ProgramHeader>(p => p
            .Add(x => x.Program, Program(isMovie: true)));

        // Assert
        cut.FindAll("a[data-brand=\"radarr\"]").ShouldBeEmpty();
    }
}
