using Bunit;

using Ruvarr.Contracts;
using Ruvarr.Programs.Components;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Components;

public sealed class EpisodeTableExpires : BunitContext
{
    private static EpisodeSummary Episode(string id, DateOnly? expiry) => new(
        EpisodeTitle: id,
        EpisodeRuvId: id,
        EpisodeDescription: "",
        TvdbMatches: [],
        FirstRun: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        RuvUrl: null,
        Duration: TimeSpan.FromMinutes(30),
        SonarrStatus: null,
        ExpiryDate: expiry);

    private IRenderedComponent<EpisodeTable> Render(bool isMovie, params EpisodeSummary[] episodes) =>
        Render<EpisodeTable>(p => p.Add(x => x.Episodes, episodes).Add(x => x.IsMovie, isMovie));

    [Fact]
    public void EpisodeTable_ShowsExpiresAfterFirstRun_WhenAnEpisodeHasADate()
    {
        // Arrange
        EpisodeSummary[] episodes = [Episode("a", new DateOnly(2027, 8, 16)), Episode("b", null)];

        // Act
        IRenderedComponent<EpisodeTable> cut = Render(false, episodes);

        // Assert
        cut.FindAll("thead th").Select(th => th.TextContent.Trim())
            .ShouldBe(["Season", "Episode", "Status", "First Run", "Expires", "Duration", "Title", "Description", "Actions"]);
        List<string> cells = cut.FindAll("tbody tr").Select(tr => tr.QuerySelector("td.col-date.col-expires")!.TextContent.Trim()).ToList();
        cells.ShouldBe(["2027-08-16", ""]);
        cut.Find("tbody tr td.col-expires").PreviousElementSibling!.ClassList.ShouldContain("col-date");
    }

    [Fact]
    public void EpisodeTable_ShowsNoExpiresColumn_WhenNoEpisodeHasADate()
    {
        // Act
        IRenderedComponent<EpisodeTable> cut = Render(false, Episode("a", null));

        // Assert
        cut.FindAll(".col-expires").ShouldBeEmpty();
        cut.FindAll("thead th").Count.ShouldBe(8);
    }

    [Fact]
    public void MovieTable_ShowsExpiresAfterAired_WhenTheEpisodeHasADate()
    {
        // Act
        IRenderedComponent<EpisodeTable> cut = Render(true, Episode("a", new DateOnly(2026, 12, 27)));

        // Assert
        cut.FindAll("thead th").Select(th => th.TextContent.Trim()).ShouldBe(["Aired", "Expires", "Length", "Status", "Actions"]);
        cut.Find("tbody td.col-expires").TextContent.Trim().ShouldBe("2026-12-27");
        cut.Find("tbody td.col-expires").PreviousElementSibling!.TextContent.Trim().ShouldBe("2026-01-01");
    }

    [Fact]
    public void MovieTable_ShowsNoExpiresColumn_WhenTheEpisodeHasNoDate()
    {
        // Act
        IRenderedComponent<EpisodeTable> cut = Render(true, Episode("a", null));

        // Assert
        cut.FindAll(".col-expires").ShouldBeEmpty();
        cut.FindAll("thead th").Count.ShouldBe(4);
    }
}
