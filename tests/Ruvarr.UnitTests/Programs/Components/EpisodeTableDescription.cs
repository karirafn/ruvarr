using AngleSharp.Dom;

using Bunit;

using Ruvarr.Contracts;
using Ruvarr.Programs.Components;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Components;

public sealed class EpisodeTableDescription : BunitContext
{
    private const string MultiLine = "Fyrsta línan.\nÖnnur línan.\n\nSögur þáttarins:\nFyrsta sagan";

    private static EpisodeSummary Episode(string id, string description) => new(
        EpisodeTitle: id,
        EpisodeRuvId: id,
        EpisodeDescription: description,
        TvdbMatches: [],
        FirstRun: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        RuvUrl: null,
        Duration: TimeSpan.FromMinutes(30),
        SonarrStatus: null);

    private IRenderedComponent<EpisodeTable> Render(params EpisodeSummary[] episodes) =>
        Render<EpisodeTable>(p => p.Add(x => x.Episodes, episodes));

    [Fact]
    public void WrapsTheWholeDescription_WithoutTheCopyButton()
    {
        // Act
        IRenderedComponent<EpisodeTable> cut = Render(Episode("a", MultiLine));

        // Assert
        IElement wrapper = cut.Find("td.col-description > div.col-description__text");
        wrapper.TextContent.ShouldBe(MultiLine);
        wrapper.QuerySelector("button").ShouldBeNull();
        cut.Find("td.col-description > button.copy-button").GetAttribute("title").ShouldBe("Copy description");
    }

    [Fact]
    public void OffersNoControlOtherThanCopy()
    {
        // Act
        IRenderedComponent<EpisodeTable> cut = Render(Episode("a", MultiLine));

        // Assert
        cut.FindAll("td.col-description :is(button, a, input, summary, [role=button])")
            .Select(e => e.GetAttribute("title"))
            .ShouldBe(["Copy description"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\n")]
    public void LeavesTheCellEmpty_WhenTheDescriptionIsBlank(string description)
    {
        // Act
        IRenderedComponent<EpisodeTable> cut = Render(Episode("a", description));

        // Assert
        cut.Find("td.col-description").InnerHtml.ShouldBeEmpty();
    }

    [Fact]
    public void CopiesTheWholeDescription_WithItsLineBreaks()
    {
        // Arrange
        JSInterop.Setup<bool>("copyToClipboard", _ => true).SetResult(true);
        IRenderedComponent<EpisodeTable> cut = Render(Episode("a", MultiLine));

        // Act
        cut.Find("td.col-description button.copy-button").Click();

        // Assert
        JSInterop.VerifyInvoke("copyToClipboard").Arguments.ShouldBe([MultiLine]);
    }

    [Fact]
    public void ListsTheEpisode_WhenTheSearchWordIsOnlyAfterTheFirstLine()
    {
        // Arrange
        EpisodeSummary[] episodes =
        [
            Episode("target", "Fyrsta línan.\nSagan um hvalinn."),
            .. Enumerable.Range(1, EpisodeTable.FilterThreshold).Select(n => Episode($"other{n}", "Annað efni.")),
        ];
        IRenderedComponent<EpisodeTable> cut = Render(episodes);

        // Act
        cut.Find("input.filter-search").Input("hvalinn");

        // Assert
        cut.FindAll("tbody td.col-title").Select(td => td.TextContent.Trim()).ShouldBe(["target"]);
    }
}
