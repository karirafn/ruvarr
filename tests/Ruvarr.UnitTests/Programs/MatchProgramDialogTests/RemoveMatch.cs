using Bunit;

using Microsoft.AspNetCore.Components;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Programs;
using Ruvarr.Programs.Commands.MatchProgram;
using Ruvarr.Programs.Commands.MatchProgramToTmdb;
using Ruvarr.Programs.Commands.RemoveProgramMatch;
using Ruvarr.Programs.Components;
using Ruvarr.Programs.Queries.SearchTmdbMovies;
using Ruvarr.Programs.Queries.SearchTvdbSeries;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.MatchProgramDialogTests;

public sealed class RemoveMatch : BunitContext
{
    private const int RuvId = 4321;
    private const string TvdbWarning =
        "Ruvarr will not match this program again on its own. All its episode matches, and its waiting and failed downloads, are deleted. Files already in Sonarr stay.";
    private const string TmdbWarning =
        "Ruvarr will not match this program again on its own. Its waiting and failed downloads are deleted. Files already in Radarr stay.";

    private static readonly TvdbMatchInput MatchedSeries = TvdbMatchInput.For("Ófærð", null, 247897, "Trapped");
    private static readonly TvdbMatchInput UnmatchedSeries = TvdbMatchInput.For("Ófærð", null, null, null);

    private readonly IRequestHandler<RemoveProgramMatchCommand> _removeHandler =
        Substitute.For<IRequestHandler<RemoveProgramMatchCommand>>();
    private int _completed;
    private int _removed;

    public RemoveMatch()
    {
        IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>> tvdbSearch =
            Substitute.For<IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>();
        tvdbSearch.Handle(Arg.Any<SearchTvdbSeriesQuery>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<TvdbSeriesSuggestion>)[new TvdbSeriesSuggestion(1, "Other", "2015")]);
        IRequestHandler<SearchTmdbMoviesQuery, IReadOnlyList<TmdbMovieSuggestion>> tmdbSearch =
            Substitute.For<IRequestHandler<SearchTmdbMoviesQuery, IReadOnlyList<TmdbMovieSuggestion>>>();
        tmdbSearch.Handle(Arg.Any<SearchTmdbMoviesQuery>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<TmdbMovieSuggestion>)[]);
        _removeHandler.Handle(Arg.Any<RemoveProgramMatchCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);

        Services.AddTransient(_ => tvdbSearch);
        Services.AddTransient(_ => tmdbSearch);
        Services.AddTransient(_ => Substitute.For<IRequestHandler<MatchProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<MatchProgramToTmdbCommand>>());
        Services.AddTransient(_ => _removeHandler);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private IRenderedComponent<MatchProgramDialog> RenderDialog() => Render<MatchProgramDialog>(p => p
        .Add(c => c.OnMatchComplete, EventCallback.Factory.Create(this, () => _completed++))
        .Add(c => c.OnMatchRemoved, EventCallback.Factory.Create(this, () => _removed++)));

    private async Task<IRenderedComponent<MatchProgramDialog>> OpenAsync(TvdbMatchInput tvdb)
    {
        IRenderedComponent<MatchProgramDialog> cut = RenderDialog();
        await cut.Instance.OpenAsync(RuvId, "Ófærð", tvdb);
        return cut;
    }

    private async Task<IRenderedComponent<MatchProgramDialog>> OpenAsync(TmdbMatchInput tmdb)
    {
        IRenderedComponent<MatchProgramDialog> cut = RenderDialog();
        await cut.Instance.OpenAsync(RuvId, "Skógarlíf", tmdb);
        return cut;
    }

    private static IReadOnlyList<string> ActionLabels(IRenderedComponent<MatchProgramDialog> cut) =>
        [.. cut.FindAll(".dialog-actions button").Select(b => b.TextContent.Trim())];

    private static Task ClickAsync(IRenderedComponent<MatchProgramDialog> cut, string label) =>
        cut.FindAll(".dialog-actions button").Single(b => b.TextContent.Trim() == label).ClickAsync();

    private int CloseCalls() => JSInterop.Invocations.Count(i => i.Identifier == "closeDialog");

    [Fact]
    public async Task ShowsRemoveMatchFirstAmongTheButtons_ForAProgramMatchedToASeries()
    {
        // Act
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(MatchedSeries);

        // Assert
        ActionLabels(cut).ShouldBe(["Remove match", "Match", "Cancel"]);
    }

    [Fact]
    public async Task ShowsRemoveMatchFirstAmongTheButtons_ForAProgramMatchedToAMovie()
    {
        // Act
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(TmdbMatchInput.For("Skógarlíf", null, 78, 9325));

        // Assert
        ActionLabels(cut).ShouldBe(["Remove match", "Match", "Cancel"]);
    }

    [Fact]
    public async Task ShowsNoRemoveMatch_ForAnUnmatchedProgram()
    {
        // Act
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(UnmatchedSeries);

        // Assert
        ActionLabels(cut).ShouldBe(["Match", "Cancel"]);
    }

    [Fact]
    public async Task ShowsNoRemoveMatch_ForAnUnmatchedMovieCandidate()
    {
        // Act
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(TmdbMatchInput.For("Skógarlíf", null, 78, null));

        // Assert
        ActionLabels(cut).ShouldBe(["Match", "Cancel"]);
    }

    [Fact]
    public async Task AsksForConfirmationWithTheSeriesWarning_WithoutRemovingAnything()
    {
        // Arrange
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(MatchedSeries);

        // Act
        await ClickAsync(cut, "Remove match");

        // Assert
        ActionLabels(cut).ShouldBe(["Confirm remove", "Keep match"]);
        AngleSharp.Dom.IElement alert = cut.Find(".dialog-actions").PreviousElementSibling.ShouldNotBeNull();
        alert.GetAttribute("role").ShouldBe("alert");
        alert.TextContent.Trim().ShouldBe(TvdbWarning);
        await _removeHandler.DidNotReceive().Handle(Arg.Any<RemoveProgramMatchCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AsksForConfirmationWithTheMovieWarning_ForAMovie()
    {
        // Arrange
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(TmdbMatchInput.For("Skógarlíf", null, 78, 9325));

        // Act
        await ClickAsync(cut, "Remove match");

        // Assert
        cut.Find("[role=alert]").TextContent.Trim().ShouldBe(TmdbWarning);
    }

    [Fact]
    public async Task KeepMatchRestoresTheUsualButtons_WithTheIdFieldUnchanged()
    {
        // Arrange
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(MatchedSeries);
        await cut.Find("input[type=number]").InputAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "81189" });
        await ClickAsync(cut, "Remove match");

        // Act
        await ClickAsync(cut, "Keep match");

        // Assert
        ActionLabels(cut).ShouldBe(["Remove match", "Match", "Cancel"]);
        cut.FindAll("[role=alert]").ShouldBeEmpty();
        cut.Find("input[type=number]").GetAttribute("value").ShouldBe("81189");
        await _removeHandler.DidNotReceive().Handle(Arg.Any<RemoveProgramMatchCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConfirmRemoveRemovesTheMatchClosesAndReportsTheRemoval()
    {
        // Arrange
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(MatchedSeries);
        await ClickAsync(cut, "Remove match");

        // Act
        await ClickAsync(cut, "Confirm remove");

        // Assert
        await _removeHandler.Received(1).Handle(new RemoveProgramMatchCommand(RuvId), Arg.Any<CancellationToken>());
        CloseCalls().ShouldBe(1);
        _removed.ShouldBe(1);
        _completed.ShouldBe(0);
    }

    [Fact]
    public async Task KeepsTheDialogOpenAndShowsTheError_WhenADownloadIsRunning()
    {
        // Arrange
        _removeHandler.Handle(Arg.Any<RemoveProgramMatchCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Failure(ProgramErrors.DownloadRunning));
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(MatchedSeries);
        await ClickAsync(cut, "Remove match");

        // Act
        await ClickAsync(cut, "Confirm remove");

        // Assert
        cut.Find(".dialog-actions").PreviousElementSibling.ShouldNotBeNull().TextContent
            .ShouldBe("A download of this program is running. Try again when it has finished.");
        CloseCalls().ShouldBe(0);
        _removed.ShouldBe(0);
    }

    [Fact]
    public async Task ShowsAGenericError_WhenTheRemovalThrows()
    {
        // Arrange
        _removeHandler.Handle(Arg.Any<RemoveProgramMatchCommand>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(MatchedSeries);
        await ClickAsync(cut, "Remove match");

        // Act
        await ClickAsync(cut, "Confirm remove");

        // Assert
        cut.Find(".dialog-actions").PreviousElementSibling.ShouldNotBeNull().TextContent
            .ShouldBe("Failed to remove the match. Please try again.");
        CloseCalls().ShouldBe(0);
    }

    [Fact]
    public async Task ClosingDuringConfirmation_ReopensWithTheUsualButtons()
    {
        // Arrange
        IRenderedComponent<MatchProgramDialog> cut = await OpenAsync(MatchedSeries);
        await ClickAsync(cut, "Remove match");
        await cut.Find("dialog").TriggerEventAsync("onclose", EventArgs.Empty);

        // Act
        await cut.Instance.OpenAsync(RuvId, "Ófærð", MatchedSeries);

        // Assert
        ActionLabels(cut).ShouldBe(["Remove match", "Match", "Cancel"]);
    }
}
