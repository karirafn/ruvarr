using AngleSharp.Dom;

using Bunit;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

using Ruvarr.Contracts;
using Ruvarr.Programs.Components;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.EpisodeComboboxTests;

public sealed class Grouping : BunitContext
{
    private static readonly IReadOnlyList<TvdbSeriesEpisode> Episodes =
    [
        new(TvdbId: 1, Name: "Alpha", SeasonNumber: 1, EpisodeNumber: 1),
        new(TvdbId: 2, Name: "Beta", SeasonNumber: 1, EpisodeNumber: 2),
        new(TvdbId: 3, Name: "Gamma", SeasonNumber: 1, EpisodeNumber: 3),
        new(TvdbId: 4, Name: "Delta", SeasonNumber: 1, EpisodeNumber: 4),
    ];

    public Grouping()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private IRenderedComponent<EpisodeCombobox> RenderWith(IReadOnlySet<int>? matched, IReadOnlyList<TvdbSeriesEpisode>? episodes = null) =>
        Render<EpisodeCombobox>(p =>
        {
            p.Add(c => c.Episodes, episodes ?? Episodes).Add(c => c.DefaultSeason, 1);
            if (matched is not null)
            {
                p.Add(c => c.MatchedIds, matched);
            }
        });

    private static async Task OpenAsync(IRenderedComponent<EpisodeCombobox> cut) =>
        await cut.Find("input").ClickAsync();

    [Fact]
    public void FilterAndOrder_PutsUnmatchedFirstThenSeasonAndEpisode()
    {
        // Act
        IReadOnlyList<TvdbSeriesEpisode> result = EpisodeCombobox.FilterAndOrder(Episodes, "", null, 1, new HashSet<int> { 1, 3 });

        // Assert
        result.Select(e => e.TvdbId).ShouldBe([2, 4, 1, 3]);
    }

    [Fact]
    public void FilterAndOrder_WithoutMatchedIds_KeepsSeasonAndEpisodeOrder()
    {
        // Act
        IReadOnlyList<TvdbSeriesEpisode> result = EpisodeCombobox.FilterAndOrder(Episodes, "", null, 1);

        // Assert
        result.Select(e => e.TvdbId).ShouldBe([1, 2, 3, 4]);
    }

    [Fact]
    public void FilterAndOrder_Filter_AppliesToBothGroups()
    {
        // Act
        IReadOnlyList<TvdbSeriesEpisode> result = EpisodeCombobox.FilterAndOrder(Episodes, "ta", null, 1, new HashSet<int> { 2 });

        // Assert
        result.Select(e => e.TvdbId).ShouldBe([4, 2]);
    }

    [Fact]
    public async Task WithBothKinds_ShowsHeadingsAndOrdersGroups()
    {
        // Arrange
        IRenderedComponent<EpisodeCombobox> cut = RenderWith(new HashSet<int> { 1, 3 });

        // Act
        await OpenAsync(cut);

        // Assert
        IReadOnlyList<IElement> items = cut.FindAll("li");
        items.Select(i => i.GetAttribute("role")).ShouldBe(["presentation", "option", "option", "presentation", "option", "option"]);
        items[0].TextContent.Trim().ShouldBe("Unmatched");
        items[3].TextContent.Trim().ShouldBe("Already matched");
        items[1].TextContent.ShouldContain("Beta");
        items[4].TextContent.ShouldContain("Alpha");
    }

    [Fact]
    public async Task OnlyMatchedOptions_HaveHiddenText()
    {
        // Arrange
        IRenderedComponent<EpisodeCombobox> cut = RenderWith(new HashSet<int> { 1 });

        // Act
        await OpenAsync(cut);

        // Assert
        IReadOnlyList<IElement> options = cut.FindAll("[role=option]");
        options.Count(o => o.QuerySelector("span.visually-hidden")?.TextContent.Trim() == "already matched").ShouldBe(1);
        options[^1].TextContent.ShouldContain("Alpha");
        options[^1].QuerySelector("span.visually-hidden").ShouldNotBeNull();
    }

    [Fact]
    public async Task WithNoMatchedEpisode_ShowsNoHeading()
    {
        // Arrange
        IRenderedComponent<EpisodeCombobox> cut = RenderWith(null);

        // Act
        await OpenAsync(cut);

        // Assert
        cut.FindAll(".episode-combobox-group").Count.ShouldBe(0);
        cut.FindAll("[role=option]").Count.ShouldBe(4);
    }

    [Fact]
    public async Task WhenEveryEpisodeIsMatched_ShowsOnlyAlreadyMatchedHeading()
    {
        // Arrange
        IRenderedComponent<EpisodeCombobox> cut = RenderWith(new HashSet<int> { 1, 2, 3, 4 });

        // Act
        await OpenAsync(cut);

        // Assert
        cut.FindAll(".episode-combobox-group").Select(h => h.TextContent.Trim()).ShouldBe(["Already matched"]);
    }

    [Fact]
    public async Task WhenTypingLeavesNoMatchedEpisode_ShowsNoHeading()
    {
        // Arrange
        IRenderedComponent<EpisodeCombobox> cut = RenderWith(new HashSet<int> { 1 });

        // Act
        await cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Beta" });

        // Assert
        cut.FindAll(".episode-combobox-group").Count.ShouldBe(0);
        cut.FindAll("[role=option]").Count.ShouldBe(1);
    }

    [Fact]
    public async Task ArrowDown_SkipsHeadingsAndFollowsShownOrder()
    {
        // Arrange
        IRenderedComponent<EpisodeCombobox> cut = RenderWith(new HashSet<int> { 1, 2 });

        // Act
        await cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown" });
        await cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown" });
        await cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown" });

        // Assert
        IReadOnlyList<IElement> options = cut.FindAll("[role=option]");
        options.Select(o => o.ClassList.Contains("is-highlighted")).ShouldBe([false, false, true, false]);
        options[2].TextContent.ShouldContain("Alpha");
    }

    [Fact]
    public async Task MatchedOption_CanBeSelected()
    {
        // Arrange
        int? selected = null;
        IRenderedComponent<EpisodeCombobox> cut = Render<EpisodeCombobox>(p => p
            .Add(c => c.Episodes, Episodes)
            .Add(c => c.DefaultSeason, 1)
            .Add(c => c.MatchedIds, new HashSet<int> { 1 })
            .Add(c => c.SelectedEpisodeIdChanged, (int? id) => selected = id));

        // Act
        await OpenAsync(cut);
        await cut.FindAll("[role=option]")[^1].TriggerEventAsync("onmousedown", new MouseEventArgs());

        // Assert
        selected.ShouldBe(1);
    }

    [Fact]
    public async Task OverTheCap_ShowsFirstHundredInGroupedOrder()
    {
        // Arrange
        List<TvdbSeriesEpisode> many = [.. Enumerable.Range(1, 150).Select(i => new TvdbSeriesEpisode(i, $"Ep {i}", 1, i))];
        IRenderedComponent<EpisodeCombobox> cut = RenderWith(new HashSet<int> { 1 }, many);

        // Act
        await cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Ep" });

        // Assert
        IReadOnlyList<IElement> options = cut.FindAll("[role=option]");
        options.Count.ShouldBe(100);
        options[0].TextContent.ShouldContain("S01E02");
        options.Any(o => o.QuerySelector("span.visually-hidden") is not null).ShouldBeFalse();
        cut.Find(".episode-combobox-cap").TextContent.ShouldContain("Showing 100 of 150");
        cut.FindAll(".episode-combobox-group").Count.ShouldBe(0);
    }
}
