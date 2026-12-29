using Bunit;

using Microsoft.AspNetCore.Components;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Programs.Commands.MatchEpisode;
using Ruvarr.Programs.Commands.RemoveEpisodeMatch;
using Ruvarr.Programs.Components;
using Ruvarr.Programs.Queries.GetEpisodeMatchSuggestion;
using Ruvarr.Programs.Queries.GetTvdbSeriesEpisodes;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.MatchEpisodeDialogTests;

public sealed class RemoveMatch : BunitContext
{
    private const string Warning =
        "Ruvarr will not match this episode again on its own. A waiting or failed download of it is deleted. Files already in Sonarr stay.";
    private const string LeftUnmatchedNote =
        "You removed this episode's match. Ruvarr leaves it unmatched until you match it.";

    private static readonly IReadOnlyList<TvdbSeriesEpisode> Episodes =
    [
        new(TvdbId: 100, Name: "Pilot", SeasonNumber: 1, EpisodeNumber: 1),
        new(TvdbId: 101, Name: "Second", SeasonNumber: 1, EpisodeNumber: 2),
    ];

    private static readonly IReadOnlyList<TvdbEpisodeSummary> CurrentMatches =
    [
        new(TvdbId: 101, SeasonNumber: 1, EpisodeNumber: 2, SonarrStatus: SonarrEpisodeStatus.NotTracked, HasIslTranslation: false, TvdbUrl: null),
    ];

    private readonly IRequestHandler<RemoveEpisodeMatchCommand> _removeHandler =
        Substitute.For<IRequestHandler<RemoveEpisodeMatchCommand>>();
    private readonly IRequestHandler<GetTvdbSeriesEpisodesQuery, IReadOnlyList<TvdbSeriesEpisode>> _episodesHandler =
        Substitute.For<IRequestHandler<GetTvdbSeriesEpisodesQuery, IReadOnlyList<TvdbSeriesEpisode>>>();
    private int _completed;

    public RemoveMatch()
    {
        _episodesHandler.Handle(Arg.Any<GetTvdbSeriesEpisodesQuery>(), Arg.Any<CancellationToken>()).Returns(Episodes);
        IRequestHandler<GetEpisodeMatchSuggestionQuery, EpisodeMatchSuggestion?> suggestionHandler =
            Substitute.For<IRequestHandler<GetEpisodeMatchSuggestionQuery, EpisodeMatchSuggestion?>>();
        suggestionHandler.Handle(Arg.Any<GetEpisodeMatchSuggestionQuery>(), Arg.Any<CancellationToken>())
            .Returns(new EpisodeMatchSuggestion(null, DefaultSeason: 1, DeclaredSeasons: []));
        _removeHandler.Handle(Arg.Any<RemoveEpisodeMatchCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);

        Services.AddTransient(_ => _episodesHandler);
        Services.AddTransient(_ => suggestionHandler);
        Services.AddTransient(_ => Substitute.For<IRequestHandler<MatchEpisodeCommand>>());
        Services.AddTransient(_ => _removeHandler);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private async Task<IRenderedComponent<MatchEpisodeDialog>> OpenAsync(
        IReadOnlyList<TvdbEpisodeSummary> currentMatches,
        bool isLeftUnmatched = false)
    {
        IRenderedComponent<MatchEpisodeDialog> cut = Render<MatchEpisodeDialog>(p =>
            p.Add(c => c.OnMatchComplete, EventCallback.Factory.Create(this, () => _completed++)));
        await cut.Instance.OpenAsync("ruv-1", currentMatches, tvdbSeriesId: 42, episodeTitle: "Annar", isLeftUnmatched);
        await cut.WaitForStateAsync(() => cut.FindAll(".dialog-spinner-container").Count == 0);
        return cut;
    }

    private static IReadOnlyList<string> ActionLabels(IRenderedComponent<MatchEpisodeDialog> cut) =>
        [.. cut.FindAll(".dialog-actions button").Select(b => b.TextContent.Trim())];

    private static Task ClickAsync(IRenderedComponent<MatchEpisodeDialog> cut, string label) =>
        cut.FindAll(".dialog-actions button").Single(b => b.TextContent.Trim() == label).ClickAsync();

    private int CloseCalls() => JSInterop.Invocations.Count(i => i.Identifier == "closeDialog");

    [Fact]
    public async Task ShowsRemoveMatchFirstAmongTheButtons_ForAMatchedEpisode()
    {
        // Act
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync(CurrentMatches);

        // Assert
        ActionLabels(cut).ShouldBe(["Remove match", "Match", "Cancel"]);
    }

    [Fact]
    public async Task ShowsNoRemoveMatch_ForAnUnmatchedEpisode()
    {
        // Act
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync([]);

        // Assert
        ActionLabels(cut).ShouldNotContain("Remove match");
    }

    [Fact]
    public async Task AsksForConfirmation_WithoutRemovingAnything()
    {
        // Arrange
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync(CurrentMatches);

        // Act
        await ClickAsync(cut, "Remove match");

        // Assert
        ActionLabels(cut).ShouldBe(["Confirm remove", "Keep match"]);
        cut.Find(".dialog-actions").PreviousElementSibling.ShouldNotBeNull().GetAttribute("role").ShouldBe("alert");
        cut.Find(".dialog-actions").PreviousElementSibling!.TextContent.Trim().ShouldContain(Warning);
        await _removeHandler.DidNotReceive().Handle(Arg.Any<RemoveEpisodeMatchCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task KeepMatchRestoresTheUsualButtons_WithTheSelectionUnchanged()
    {
        // Arrange
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync(CurrentMatches);
        await ClickAsync(cut, "Remove match");

        // Act
        await ClickAsync(cut, "Keep match");

        // Assert
        ActionLabels(cut).ShouldBe(["Remove match", "Match", "Cancel"]);
        cut.FindAll("[role=alert]").ShouldBeEmpty();
        cut.Find("input[role=combobox]").GetAttribute("value").ShouldNotBeNull().ShouldContain("S01E02");
        await _removeHandler.DidNotReceive().Handle(Arg.Any<RemoveEpisodeMatchCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConfirmRemoveRemovesTheMatchClosesAndCompletes()
    {
        // Arrange
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync(CurrentMatches);
        await ClickAsync(cut, "Remove match");

        // Act
        await ClickAsync(cut, "Confirm remove");

        // Assert
        await _removeHandler.Received(1).Handle(new RemoveEpisodeMatchCommand("ruv-1"), Arg.Any<CancellationToken>());
        CloseCalls().ShouldBe(1);
        _completed.ShouldBe(1);
    }

    [Fact]
    public async Task RemoveMatchShowsAndWorks_WhenTheEpisodeListFailedToLoad()
    {
        // Arrange
        _episodesHandler.Handle(Arg.Any<GetTvdbSeriesEpisodesQuery>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("TVDB is down"));
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync(CurrentMatches);
        cut.Find("p.dialog-error").TextContent.ShouldBe("Failed to load episodes. Please try again.");

        // Act
        await ClickAsync(cut, "Remove match");
        await ClickAsync(cut, "Confirm remove");

        // Assert
        await _removeHandler.Received(1).Handle(new RemoveEpisodeMatchCommand("ruv-1"), Arg.Any<CancellationToken>());
        CloseCalls().ShouldBe(1);
    }

    [Fact]
    public async Task KeepsTheDialogOpenAndShowsTheError_WhenTheRemovalFails()
    {
        // Arrange
        _removeHandler.Handle(Arg.Any<RemoveEpisodeMatchCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Failure(new RuvarrError("Episodes.NotFound", "Episode not found.")));
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync(CurrentMatches);
        await ClickAsync(cut, "Remove match");

        // Act
        await ClickAsync(cut, "Confirm remove");

        // Assert
        cut.Find(".dialog-actions").PreviousElementSibling.ShouldNotBeNull().TextContent.ShouldBe("Episode not found.");
        CloseCalls().ShouldBe(0);
        _completed.ShouldBe(0);
    }

    [Fact]
    public async Task ShowsAGenericError_WhenTheRemovalThrows()
    {
        // Arrange
        _removeHandler.Handle(Arg.Any<RemoveEpisodeMatchCommand>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync(CurrentMatches);
        await ClickAsync(cut, "Remove match");

        // Act
        await ClickAsync(cut, "Confirm remove");

        // Assert
        cut.Find(".dialog-actions").PreviousElementSibling.ShouldNotBeNull().TextContent.ShouldBe("Failed to remove the match. Please try again.");
        CloseCalls().ShouldBe(0);
    }

    [Fact]
    public async Task ShowsTheLeftUnmatchedNote_ForAnEpisodeWhoseMatchWasRemoved()
    {
        // Act
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync([], isLeftUnmatched: true);

        // Assert
        cut.Find(".match-suggestion-note--neutral.match-left-unmatched-note").TextContent.Trim().ShouldBe(LeftUnmatchedNote);
    }

    [Fact]
    public async Task ShowsNoLeftUnmatchedNote_ForAnyOtherEpisode()
    {
        // Act
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync([]);

        // Assert
        cut.Markup.ShouldNotContain(LeftUnmatchedNote);
    }

    [Fact]
    public async Task ClosingDuringConfirmation_ReopensWithTheUsualButtons()
    {
        // Arrange
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync(CurrentMatches);
        await ClickAsync(cut, "Remove match");
        await cut.Find("dialog").TriggerEventAsync("onclose", EventArgs.Empty);

        // Act
        await cut.Instance.OpenAsync("ruv-1", CurrentMatches, tvdbSeriesId: 42, episodeTitle: "Annar");
        await cut.WaitForStateAsync(() => cut.FindAll(".dialog-spinner-container").Count == 0);

        // Assert
        ActionLabels(cut).ShouldBe(["Remove match", "Match", "Cancel"]);
    }
}
