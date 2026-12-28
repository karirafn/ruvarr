using AngleSharp.Dom;

using Bunit;

using Ruvarr.Contracts;
using Ruvarr.Programs.Components;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Components;

public sealed class EpisodeStripTests : BunitContext
{
    private static EpisodeSummary Episode(int number, LibraryStatus? status = null) => new(
        EpisodeTitle: $"Þáttur {number} af 30",
        EpisodeRuvId: $"ep{number}",
        EpisodeDescription: "",
        TvdbMatches: [],
        FirstRun: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(number),
        RuvUrl: null,
        Duration: TimeSpan.FromMinutes(7),
        SonarrStatus: null,
        LibraryStatus: status is { } s ? new LibraryStatusView(s) : null,
        RuvEpisodeNumber: number);

    private static EpisodeSummary[] Numbered(int count, LibraryStatus? status = null) =>
        [.. Enumerable.Range(1, count).Select(n => Episode(n, status))];

    private IRenderedComponent<EpisodeStrip> RenderStrip(IReadOnlyList<EpisodeSummary>? episodes, int? stated, DownloadProgress? progress = null) =>
        Render<EpisodeStrip>(p => p
            .Add(x => x.Episodes, episodes)
            .Add(x => x.StatedSeasonLength, stated)
            .Add(x => x.DownloadProgress, progress));

    [Fact]
    public void ReadsTheAvailableOfTheStatedCount_WhenRuvStatesMore()
    {
        // Act
        IRenderedComponent<EpisodeStrip> cut = RenderStrip(Numbered(24), 30);

        // Assert
        cut.Find(".episode-strip__count").TextContent.ShouldBe("24 of 30 episodes");
    }

    [Theory]
    [InlineData(24, null, "24 episodes")]
    [InlineData(24, 24, "24 episodes")]
    [InlineData(24, 20, "24 episodes")]
    [InlineData(1, null, "1 episode")]
    public void ReadsThePlainCount_Otherwise(int count, int? stated, string expected)
    {
        // Act
        IRenderedComponent<EpisodeStrip> cut = RenderStrip(Numbered(count), stated);

        // Assert
        cut.Find(".episode-strip__count").TextContent.ShouldBe(expected);
    }

    [Fact]
    public void ShowsTheCountOnly_ForOneEpisodeAndNoLargerStatedLength()
    {
        // Act
        IRenderedComponent<EpisodeStrip> cut = RenderStrip(Numbered(1), 1);

        // Assert
        cut.FindAll(".episode-strip__count").Count.ShouldBe(1);
        cut.FindAll(".episode-strip__bar").ShouldBeEmpty();
        cut.FindAll(".episode-strip__totals").ShouldBeEmpty();
    }

    [Fact]
    public void ShowsNothing_WithoutEpisodes()
    {
        // Act
        IRenderedComponent<EpisodeStrip> cut = RenderStrip([], 30);

        // Assert
        cut.Markup.Trim().ShouldBeEmpty();
    }

    [Fact]
    public void ShowsNothing_WhileTheEpisodesReload()
    {
        // Act
        IRenderedComponent<EpisodeStrip> cut = RenderStrip(null, 30);

        // Assert
        cut.Markup.Trim().ShouldBeEmpty();
    }

    [Fact]
    public void DrawsOneSegmentPerStatedEpisode_OutliningThoseNotOnRuv()
    {
        // Act
        IRenderedComponent<EpisodeStrip> cut = RenderStrip(Numbered(24), 30);

        // Assert
        IReadOnlyList<IElement> segments = cut.FindAll(".episode-strip__bar .episode-strip__segment");
        segments.Count.ShouldBe(30);
        segments.Count(s => s.ClassList.Contains("episode-strip__segment--not-on-ruv")).ShouldBe(6);
    }

    [Fact]
    public void ExposesTheStripAsOneLabelledImage()
    {
        // Act
        IRenderedComponent<EpisodeStrip> cut = RenderStrip(Numbered(24), 30);

        // Assert
        IElement bar = cut.Find(".episode-strip__bar");
        bar.GetAttribute("role").ShouldBe("img");
        bar.GetAttribute("aria-label").ShouldBe("24 of 30 episodes on RÚV");
        bar.QuerySelectorAll("button, a, [tabindex]").ShouldBeEmpty();
    }

    [Theory]
    [InlineData(LibraryStatus.InLibrary, "in-library")]
    [InlineData(LibraryStatus.InLibraryViaRuvarr, "in-library")]
    [InlineData(LibraryStatus.Downloading, "downloading")]
    [InlineData(LibraryStatus.Missing, "missing")]
    [InlineData(LibraryStatus.Failed, "failed")]
    [InlineData(LibraryStatus.Exhausted, "failed")]
    [InlineData(LibraryStatus.NotTracked, "not-in-library")]
    public void ColoursEachSegmentByItsStatus(LibraryStatus status, string modifier)
    {
        // Act
        IRenderedComponent<EpisodeStrip> cut = RenderStrip(Numbered(2, status), null);

        // Assert
        cut.FindAll(".episode-strip__bar .episode-strip__segment")
            .ShouldAllBe(s => s.ClassList.Contains($"episode-strip__segment--{modifier}"));
    }

    [Fact]
    public void FillsTheDownloadingSegmentToTheDownloadPercent()
    {
        // Act
        IRenderedComponent<EpisodeStrip> cut = RenderStrip([Episode(1, LibraryStatus.Downloading), Episode(2)], null, progress: new PercentDownloaded(62));

        // Assert
        IElement segment = cut.Find(".episode-strip__segment--downloading");
        segment.GetAttribute("style").ShouldBe("--fill: 62%;");
        segment.GetAttribute("title").ShouldBe("Downloading 62%");
    }

    [Fact]
    public void GivesEachSegmentATooltip()
    {
        // Act
        IRenderedComponent<EpisodeStrip> cut = RenderStrip([Episode(1, LibraryStatus.InLibrary), Episode(3)], 3);

        // Assert
        cut.FindAll(".episode-strip__bar .episode-strip__segment").Select(s => s.GetAttribute("title"))
            .ShouldBe(["Episode 1 · In library", "Episode 2 · Not on RÚV", "Episode 3 · Not in library"]);
    }

    [Fact]
    public void MergesNeighboursAboveOneHundredSegments_SizingBlocksByTheirCount()
    {
        // Act
        IRenderedComponent<EpisodeStrip> cut = RenderStrip(Numbered(101, LibraryStatus.InLibrary), 120);

        // Assert
        IReadOnlyList<IElement> blocks = cut.FindAll(".episode-strip__bar .episode-strip__segment");
        blocks.Count.ShouldBe(2);
        blocks[0].GetAttribute("style").ShouldBe("flex-grow: 101;");
        blocks[0].GetAttribute("title").ShouldBe("101 × in library");
        blocks[1].GetAttribute("style").ShouldBe("flex-grow: 19;");
    }

    [Fact]
    public void ListsTheTotalOfEachStatusPresent()
    {
        // Arrange
        EpisodeSummary[] episodes =
        [
            Episode(1, LibraryStatus.InLibrary), Episode(2, LibraryStatus.InLibraryViaRuvarr), Episode(3, LibraryStatus.Downloading),
            Episode(4, LibraryStatus.Missing), Episode(5, LibraryStatus.Missing),
        ];

        // Act
        IRenderedComponent<EpisodeStrip> cut = RenderStrip(episodes, 6);

        // Assert
        cut.Find(".episode-strip__totals").TextContent.Trim().ShouldBe("2 in library · 1 downloading · 2 missing · 1 not on RÚV");
    }
}
