using Bunit;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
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

    private readonly IRequestHandler<GetMatchedTvdbEpisodeIdsQuery, IReadOnlySet<int>> _matchedHandler =
        Substitute.For<IRequestHandler<GetMatchedTvdbEpisodeIdsQuery, IReadOnlySet<int>>>();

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
        Services.AddTransient(_ => _matchedHandler);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private async Task<IRenderedComponent<MatchEpisodeDialog>> OpenAsync()
    {
        IRenderedComponent<MatchEpisodeDialog> cut = Render<MatchEpisodeDialog>();
        await cut.Instance.OpenAsync("ruv-1", currentMatches: [], tvdbSeriesId: 42, episodeTitle: "þáttur 9");
        await cut.WaitForStateAsync(() => cut.FindAll("input[role=combobox]").Count == 1);
        await cut.Find("input[role=combobox]").ClickAsync();
        return cut;
    }

    [Fact]
    public async Task ListsMatchedEpisodesUnderTheirOwnHeading()
    {
        _matchedHandler.Handle(Arg.Any<GetMatchedTvdbEpisodeIdsQuery>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<int> { 100 });

        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync();

        cut.FindAll(".episode-combobox-group").Select(h => h.TextContent.Trim()).ShouldBe(["Unmatched", "Already matched"]);
        cut.FindAll("[role=option]")[^1].TextContent.ShouldContain("Pilot");
    }

    [Fact]
    public async Task AsksForTheMatchedEpisodesOfTheSeriesAndTheEditedEpisode()
    {
        _matchedHandler.Handle(Arg.Any<GetMatchedTvdbEpisodeIdsQuery>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<int>());

        await OpenAsync();

        await _matchedHandler.Received(1).Handle(new GetMatchedTvdbEpisodeIdsQuery(42, "ruv-1"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhenReadingMatchedEpisodesFails_ShowsTheUngroupedList()
    {
        _matchedHandler.Handle(Arg.Any<GetMatchedTvdbEpisodeIdsQuery>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("db down"));

        IRenderedComponent<MatchEpisodeDialog> cut = await OpenAsync();

        cut.FindAll(".episode-combobox-group").Count.ShouldBe(0);
        cut.FindAll("[role=option]").Count.ShouldBe(3);
    }
}
