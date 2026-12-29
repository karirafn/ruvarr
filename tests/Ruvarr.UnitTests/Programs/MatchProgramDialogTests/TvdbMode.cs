using Bunit;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Programs.Components;
using Ruvarr.Programs.Queries.SearchTvdbSeries;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.MatchProgramDialogTests;

public sealed class TvdbMode : BunitContext
{
    private static readonly TvdbSeriesSuggestion Other = new(111, "Other Show", "2019");

    private readonly IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>> _search =
        Substitute.For<IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>();

    public TvdbMode()
    {
        Returns("Test Program", [Other]);
        Services.AddTransient(_ => _search);
        Services.AddSingleton(Substitute.For<IJSRuntime>());
    }

    private void Returns(string text, IReadOnlyList<TvdbSeriesSuggestion> rows) =>
        _search.Handle(Arg.Is<SearchTvdbSeriesQuery>(q => q.ProgramName == text), Arg.Any<CancellationToken>()).Returns(rows);

    private async Task<IRenderedComponent<MatchProgramDialog>> OpenAsync(TvdbMatchInput input)
    {
        IRenderedComponent<MatchProgramDialog> cut = Render<MatchProgramDialog>();
        await cut.Instance.OpenAsync(1, "Test Program", input);
        return cut;
    }

    private static string[] Names(IRenderedComponent<MatchProgramDialog> cut) =>
        [.. cut.FindAll(".suggestion-item .suggestion-name").Select(x => x.TextContent)];

    [Fact]
    public async Task ListsTheCurrentSeriesFirstAndSelectedWhenTheResultsLackIt()
    {
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(TvdbMatchInput.For("Test Program", null, 247897, "Current Show"));

        Names(cut).ShouldBe(["Current Show", "Other Show"]);
        cut.FindAll(".suggestion-item")[0].ClassList.ShouldContain("suggestion-item--selected");
        cut.FindAll(".suggestion-meta")[0].TextContent.ShouldBe("current · TVDB 247897");
    }

    [Fact]
    public async Task KeepsThePlaceAndYearOfTheCurrentSeriesWhenTheResultsHaveIt()
    {
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(TvdbMatchInput.For("Test Program", null, 111, "Other Show"));

        Names(cut).ShouldBe(["Other Show"]);
        cut.Find(".suggestion-item").ClassList.ShouldContain("suggestion-item--selected");
        cut.Find(".suggestion-meta").TextContent.ShouldBe("2019 · current · TVDB 111");
    }

    [Fact]
    public async Task ListsTheCurrentSeriesWithTheEmptyMessageWhenTheSearchFindsNothing()
    {
        Returns("Test Program", []);

        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(TvdbMatchInput.For("Test Program", null, 5, "Current Show"));

        Names(cut).ShouldBe(["Current Show"]);
        cut.Find(".suggestion-empty").TextContent.ShouldBe("No suggestions available.");
    }

    [Fact]
    public async Task ListsTheCurrentSeriesWithTheErrorMessageWhenTheSearchFails()
    {
        _search.Handle(Arg.Any<SearchTvdbSeriesQuery>(), Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<TvdbSeriesSuggestion>>(_ => throw new HttpRequestException());

        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(TvdbMatchInput.For("Test Program", "Foreign", 5, "Current Show"));

        Names(cut).ShouldBe(["Current Show"]);
        cut.Find(".suggestion-empty").TextContent.ShouldBe("Could not load suggestions");
        await _search.Received(1).Handle(Arg.Any<SearchTvdbSeriesQuery>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ShowsASearchBoxHoldingTheRuvName()
    {
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(TvdbMatchInput.For("Test Program", null, null, null));

        cut.Find(".movie-search input[aria-label='Search TVDB']").GetAttribute("value").ShouldBe("Test Program");
        cut.Find(".movie-search button").TextContent.ShouldBe("Search");
    }

    [Fact]
    public async Task SearchesTheForeignNameWhenTheRuvNameFindsNothing()
    {
        Returns("Test Program", []);
        Returns("Foreign", [Other]);

        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(TvdbMatchInput.For("Test Program", " Foreign ", null, null));

        Names(cut).ShouldBe(["Other Show"]);
        cut.Find(".movie-search input").GetAttribute("value").ShouldBe("Foreign");
    }

    [Fact]
    public async Task SearchesOnlyOnceWhenTheRuvNameFindsRows()
    {
        await OpenAsync(TvdbMatchInput.For("Test Program", "Foreign", null, null));

        await _search.Received(1).Handle(Arg.Any<SearchTvdbSeriesQuery>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SearchesTheTrimmedTextWithoutFallbackAndEmptiesTheIdField()
    {
        Returns("Typed", []);
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(TvdbMatchInput.For("Test Program", "Foreign", 111, "Other Show"));
        _search.ClearReceivedCalls();

        await cut.Find(".movie-search input").InputAsync(new ChangeEventArgs { Value = "  Typed " });
        await cut.Find(".movie-search button").ClickAsync();

        await _search.Received(1).Handle(Arg.Any<SearchTvdbSeriesQuery>(), Arg.Any<CancellationToken>());
        await _search.Received(1).Handle(Arg.Is<SearchTvdbSeriesQuery>(q => q.ProgramName == "Typed"), Arg.Any<CancellationToken>());
        cut.Find("label.manual-input-label input").GetAttribute("value").ShouldBeNullOrEmpty();
        Names(cut).ShouldBe(["Other Show"]);
        cut.Find(".suggestion-item").ClassList.ShouldNotContain("suggestion-item--selected");
    }

    [Fact]
    public async Task SearchesOnEnterInTheBox()
    {
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(TvdbMatchInput.For("Test Program", null, null, null));
        _search.ClearReceivedCalls();

        await cut.Find(".movie-search input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

        await _search.Received(1).Handle(Arg.Any<SearchTvdbSeriesQuery>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SearchesNothingForABlankBox()
    {
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(TvdbMatchInput.For("Test Program", null, null, null));
        _search.ClearReceivedCalls();

        await cut.Find(".movie-search input").InputAsync(new ChangeEventArgs { Value = "   " });
        await cut.Find(".movie-search button").ClickAsync();
        await cut.Find(".movie-search input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

        await _search.DidNotReceive().Handle(Arg.Any<SearchTvdbSeriesQuery>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("Test Program", null, "Test Program")]
    [InlineData("Test Program", "  ", "Test Program")]
    public void DropsABlankOrEqualForeignName(string ruvName, string? foreign, string expectedSearch)
    {
        TvdbMatchInput input = TvdbMatchInput.For(ruvName, foreign, null, null);

        input.SearchText.ShouldBe(expectedSearch);
        input.FallbackSearchText.ShouldBeNull();
        input.Current.ShouldBeNull();
    }

    [Fact]
    public void DropsAForeignNameEqualToTheTrimmedRuvName()
    {
        TvdbMatchInput.For(" Same ", "Same", null, null).FallbackSearchText.ShouldBeNull();
    }
}
