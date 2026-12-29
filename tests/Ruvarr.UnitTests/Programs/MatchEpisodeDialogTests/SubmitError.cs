using Bunit;

using Microsoft.AspNetCore.Components;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Programs.Commands.MatchEpisode;
using Ruvarr.Programs.Components;
using Ruvarr.Programs.Queries.GetEpisodeMatchSuggestion;
using Ruvarr.Programs.Queries.GetTvdbSeriesEpisodes;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.MatchEpisodeDialogTests;

public sealed class SubmitError : BunitContext
{
    private const string FailureText = "Failed to match episode. Please try again.";

    private static readonly IReadOnlyList<TvdbSeriesEpisode> Episodes =
    [
        new(TvdbId: 100, Name: "Pilot", SeasonNumber: 1, EpisodeNumber: 1),
        new(TvdbId: 101, Name: "Second", SeasonNumber: 1, EpisodeNumber: 2),
    ];

    private readonly IRequestHandler<MatchEpisodeCommand> _matchHandler =
        Substitute.For<IRequestHandler<MatchEpisodeCommand>>();
    private readonly IRequestHandler<GetTvdbSeriesEpisodesQuery, IReadOnlyList<TvdbSeriesEpisode>> _episodesHandler =
        Substitute.For<IRequestHandler<GetTvdbSeriesEpisodesQuery, IReadOnlyList<TvdbSeriesEpisode>>>();
    private int _completed;

    public SubmitError()
    {
        _episodesHandler
            .Handle(Arg.Any<GetTvdbSeriesEpisodesQuery>(), Arg.Any<CancellationToken>())
            .Returns(Episodes);

        IRequestHandler<GetEpisodeMatchSuggestionQuery, EpisodeMatchSuggestion?> suggestionHandler =
            Substitute.For<IRequestHandler<GetEpisodeMatchSuggestionQuery, EpisodeMatchSuggestion?>>();
        suggestionHandler
            .Handle(Arg.Any<GetEpisodeMatchSuggestionQuery>(), Arg.Any<CancellationToken>())
            .Returns(new EpisodeMatchSuggestion(new SuggestedEpisode(100, MatchSuggestionReason.EpisodeNumber), DefaultSeason: 1, DeclaredSeasons: []));

        Services.AddTransient(_ => _episodesHandler);
        Services.AddTransient(_ => _matchHandler);
        Services.AddTransient(_ => suggestionHandler);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private async Task<IRenderedComponent<MatchEpisodeDialog>> OpenAsync()
    {
        IRenderedComponent<MatchEpisodeDialog> cut = Render<MatchEpisodeDialog>(p =>
            p.Add(c => c.OnMatchComplete, EventCallback.Factory.Create(this, () => _completed++)));
        await cut.Instance.OpenAsync("ruv-1", currentMatches: [], tvdbSeriesId: 42, episodeTitle: "þáttur 1");
        await cut.WaitForStateAsync(() => cut.FindAll("input[role=combobox]").Count == 1);
        return cut;
    }

    private static async Task ClickMatchAsync(IRenderedComponent<MatchEpisodeDialog> cut) =>
        await cut.Find(".dialog-button--primary").ClickAsync();

    private int CloseCalls() => JSInterop.Invocations.Count(i => i.Identifier == "closeDialog");

    [Fact]
    public async Task WhenHandlerReturnsFailure_KeepsDialogOpenWithSelectionAndShowsDescription()
    {
        _matchHandler.Handle(Arg.Any<MatchEpisodeCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Failure(new RuvarrError("Tvdb.EpisodeNotFound", "TVDB is down.")));
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync();

        await ClickMatchAsync(cut);

        cut.Find("p.dialog-error[role=alert]").TextContent.ShouldBe("TVDB is down.");
        cut.FindAll("input[role=combobox]").Count.ShouldBe(1);
        cut.Find("input[role=combobox]").GetAttribute("value").ShouldNotBeNull().ShouldContain("S01E01");
        CloseCalls().ShouldBe(0);
        _completed.ShouldBe(0);
    }

    [Fact]
    public async Task WhenHandlerThrows_KeepsSelectionAndShowsGenericText()
    {
        _matchHandler.Handle(Arg.Any<MatchEpisodeCommand>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync();

        await ClickMatchAsync(cut);

        cut.Find("p.dialog-error").TextContent.ShouldBe(FailureText);
        cut.Find("input[role=combobox]").GetAttribute("value").ShouldNotBeNull().ShouldContain("S01E01");
        CloseCalls().ShouldBe(0);
    }

    [Fact]
    public async Task WhenHandlerThrowsOperationCanceled_ShowsErrorAndEnablesMatchAgain()
    {
        _matchHandler.Handle(Arg.Any<MatchEpisodeCommand>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException());
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync();

        await ClickMatchAsync(cut);

        cut.Find("p.dialog-error").TextContent.ShouldBe(FailureText);
        cut.Find(".dialog-button--primary").HasAttribute("disabled").ShouldBeFalse();
    }

    [Fact]
    public async Task SubmitError_IsDirectlyAboveDialogActions()
    {
        _matchHandler.Handle(Arg.Any<MatchEpisodeCommand>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync();

        await ClickMatchAsync(cut);

        cut.Find(".dialog-actions").PreviousElementSibling.ShouldNotBeNull().ClassList.ShouldContain("dialog-error");
    }

    [Fact]
    public async Task WhenRetrySucceeds_ClearsErrorClosesAndCompletesOnce()
    {
        _matchHandler.Handle(Arg.Any<MatchEpisodeCommand>(), Arg.Any<CancellationToken>())
            .Returns(
                _ => Task.FromException<RuvarrResult>(new InvalidOperationException("boom")),
                _ => Task.FromResult(RuvarrResult.Success));
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync();
        await ClickMatchAsync(cut);
        cut.FindAll("p.dialog-error").Count.ShouldBe(1);

        await ClickMatchAsync(cut);

        cut.FindAll("p.dialog-error").Count.ShouldBe(0);
        CloseCalls().ShouldBe(1);
        _completed.ShouldBe(1);
    }

    [Fact]
    public async Task WhenDialogClosedAndReopened_ShowsNoError()
    {
        _matchHandler.Handle(Arg.Any<MatchEpisodeCommand>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync();
        await ClickMatchAsync(cut);

        await cut.Find("dialog").TriggerEventAsync("onclose", EventArgs.Empty);
        await cut.Instance.OpenAsync("ruv-1", currentMatches: [], tvdbSeriesId: 42, episodeTitle: "þáttur 1");

        cut.FindAll("p.dialog-error").Count.ShouldBe(0);
    }

    [Fact]
    public async Task WhenEpisodesFailToLoad_ReplacesFieldsWithLoadError()
    {
        _episodesHandler.Handle(Arg.Any<GetTvdbSeriesEpisodesQuery>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));
        IRenderedComponent<MatchEpisodeDialog> cut = Render<MatchEpisodeDialog>();

        await cut.Instance.OpenAsync("ruv-1", currentMatches: [], tvdbSeriesId: 42, episodeTitle: "x");
        await cut.WaitForStateAsync(() => cut.FindAll("p.dialog-error").Count == 1);

        cut.Find("p.dialog-error").TextContent.ShouldBe("Failed to load episodes. Please try again.");
        cut.FindAll("input[role=combobox]").Count.ShouldBe(0);
    }
}
