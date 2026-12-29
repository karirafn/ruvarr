using Bunit;

using Microsoft.AspNetCore.Components.Web;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Programs.Commands.MatchEpisode;
using Ruvarr.Programs.Components;
using Ruvarr.Programs.Queries.GetEpisodeMatchSuggestion;
using Ruvarr.Programs.Queries.GetMatchedTvdbEpisodeIds;
using Ruvarr.Programs.Queries.GetTvdbSeriesEpisodes;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.MatchEpisodeDialogTests;

public sealed class MatchedGrouping : BunitContext
{
    private static readonly IReadOnlyList<TvdbSeriesEpisode> Episodes =
    [
        new(TvdbId: 100, Name: "Pilot", SeasonNumber: 1, EpisodeNumber: 1),
        new(TvdbId: 101, Name: "Second", SeasonNumber: 1, EpisodeNumber: 2),
        new(TvdbId: 102, Name: "Third", SeasonNumber: 1, EpisodeNumber: 3),
    ];

    private readonly IRequestHandler<GetMatchedTvdbEpisodeIdsQuery, IReadOnlySet<int>> _matchedIdsHandler =
        Substitute.For<IRequestHandler<GetMatchedTvdbEpisodeIdsQuery, IReadOnlySet<int>>>();
    private readonly IRequestHandler<MatchEpisodeCommand> _matchEpisodeHandler =
        Substitute.For<IRequestHandler<MatchEpisodeCommand>>();

    public MatchedGrouping()
    {
        IRequestHandler<GetTvdbSeriesEpisodesQuery, IReadOnlyList<TvdbSeriesEpisode>> episodesHandler =
            Substitute.For<IRequestHandler<GetTvdbSeriesEpisodesQuery, IReadOnlyList<TvdbSeriesEpisode>>>();
        episodesHandler.Handle(Arg.Any<GetTvdbSeriesEpisodesQuery>(), Arg.Any<CancellationToken>()).Returns(Episodes);
        IRequestHandler<GetEpisodeMatchSuggestionQuery, EpisodeMatchSuggestion?> suggestionHandler =
            Substitute.For<IRequestHandler<GetEpisodeMatchSuggestionQuery, EpisodeMatchSuggestion?>>();
        suggestionHandler.Handle(Arg.Any<GetEpisodeMatchSuggestionQuery>(), Arg.Any<CancellationToken>())
            .Returns(new EpisodeMatchSuggestion(null, DefaultSeason: 1, DeclaredSeasons: []));

        Services.AddTransient(_ => episodesHandler);
        Services.AddTransient(_ => suggestionHandler);
        Services.AddTransient(_ => _matchedIdsHandler);
        Services.AddTransient(_ => _matchEpisodeHandler);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private async Task<IRenderedComponent<MatchEpisodeDialog>> OpenAsync() =>
        await OpenAsync(Render<MatchEpisodeDialog>());

    private static async Task<IRenderedComponent<MatchEpisodeDialog>> OpenAsync(IRenderedComponent<MatchEpisodeDialog> cut)
    {
        await cut.Instance.OpenAsync("ruv-1", currentMatches: [], tvdbSeriesId: 42, episodeTitle: "þáttur 9");
        await cut.WaitForStateAsync(() => cut.FindAll("input[role=combobox]").Count == 1);
        await cut.Find("input[role=combobox]").ClickAsync();
        return cut;
    }

    [Fact]
    public async Task ListsMatchedEpisodesUnderTheirOwnHeading()
    {
        // Arrange
        _matchedIdsHandler.Handle(Arg.Any<GetMatchedTvdbEpisodeIdsQuery>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<int> { 100 });

        // Act
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync();

        // Assert
        cut.FindAll(".episode-combobox-group").Select(h => h.TextContent.Trim()).ShouldBe(["Unmatched", "Already matched"]);
        cut.FindAll("[role=option]")[^1].TextContent.ShouldContain("Pilot");
    }

    [Fact]
    public async Task AsksForTheMatchedEpisodesOfTheSeriesAndTheEditedEpisode()
    {
        // Arrange
        _matchedIdsHandler.Handle(Arg.Any<GetMatchedTvdbEpisodeIdsQuery>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<int>());

        // Act
        await OpenAsync();

        // Assert
        await _matchedIdsHandler.Received(1).Handle(new GetMatchedTvdbEpisodeIdsQuery(42, "ruv-1"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhenReadingMatchedEpisodesFails_ShowsTheUngroupedList()
    {
        // Arrange
        _matchedIdsHandler.Handle(Arg.Any<GetMatchedTvdbEpisodeIdsQuery>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("db down"));

        // Act
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync();

        // Assert
        cut.FindAll(".episode-combobox-group").Count.ShouldBe(0);
        cut.FindAll("[role=option]").Count.ShouldBe(3);
    }

    [Fact]
    public async Task WhenReopenedAfterANewMatch_GroupsByTheMatchesReadOnTheSecondOpen()
    {
        // Arrange
        _matchedIdsHandler.Handle(Arg.Any<GetMatchedTvdbEpisodeIdsQuery>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<int>(), new HashSet<int> { 101 });
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync();
        cut.FindAll(".episode-combobox-group").Count.ShouldBe(0);
        await cut.Find("dialog").TriggerEventAsync("onclose", EventArgs.Empty);

        // Act
        await OpenAsync(cut);

        // Assert
        cut.FindAll(".episode-combobox-group").Select(h => h.TextContent.Trim()).ShouldBe(["Unmatched", "Already matched"]);
        cut.FindAll("[role=option]")[^1].TextContent.ShouldContain("Second");
        await _matchedIdsHandler.Received(2).Handle(Arg.Any<GetMatchedTvdbEpisodeIdsQuery>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AnAlreadyMatchedEpisode_CanBeSelectedAndSubmitted()
    {
        // Arrange
        _matchedIdsHandler.Handle(Arg.Any<GetMatchedTvdbEpisodeIdsQuery>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<int> { 100 });
        _matchEpisodeHandler.Handle(Arg.Any<MatchEpisodeCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);
        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync();
        await cut.FindAll("[role=option]")[^1].TriggerEventAsync("onmousedown", new MouseEventArgs());

        // Act
        await cut.Find(".dialog-button--primary").ClickAsync();

        // Assert
        await _matchEpisodeHandler.Received(1).Handle(
            Arg.Is<MatchEpisodeCommand>(c => c.RuvId == "ruv-1" && c.TvdbIds.Count == 1 && c.TvdbIds[0] == 100),
            Arg.Any<CancellationToken>());
    }
}
