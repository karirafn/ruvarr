using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs;
using Ruvarr.Programs.Commands.MatchProgram;
using Ruvarr.Programs.Commands.RefreshProgram;
using Ruvarr.Programs.Commands.RemoveProgramMatch;
using Ruvarr.Programs.Events;
using Ruvarr.Programs.Queries.GetProgram;
using Ruvarr.Programs.Queries.GetProgramEpisodes;
using Ruvarr.Programs.Queries.SearchTvdbSeries;
using Ruvarr.Settings;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.ProgramDetailTests;

public sealed class ReloadOnProgramUnmatched : BunitContext
{
    private const int ProgramRuvId = 42;

    private readonly Ruvarr.UnitTests.Activity.ActivityHarness _activity = new();
    private readonly DomainEventBroadcaster _broadcaster = new();
    private readonly IRequestHandler<GetProgramQuery, ProgramSummary?> _programHandler =
        Substitute.For<IRequestHandler<GetProgramQuery, ProgramSummary?>>();
    private readonly IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> _episodesHandler =
        Substitute.For<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();
    private readonly IRequestHandler<RefreshProgramCommand> _refreshHandler =
        Substitute.For<IRequestHandler<RefreshProgramCommand>>();
    private readonly IRequestHandler<RemoveProgramMatchCommand> _removeHandler =
        Substitute.For<IRequestHandler<RemoveProgramMatchCommand>>();

    public ReloadOnProgramUnmatched()
    {
        Services.AddSingleton(new ProgramRefreshNotifier(TimeProvider.System));
        Services.AddSingleton(_activity.Monitor);
        Services.AddSingleton<IDomainEventBroadcaster>(_broadcaster);
        ISettingsStore settings = Substitute.For<ISettingsStore>();
        settings.Current.Returns(RuvarrSettings.Empty);
        Services.AddSingleton(settings);

        _programHandler.Handle(Arg.Any<GetProgramQuery>(), Arg.Any<CancellationToken>())
            .Returns(Matched(), Unmatched());
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>()).Returns([]);
        _removeHandler.Handle(Arg.Any<RemoveProgramMatchCommand>(), Arg.Any<CancellationToken>()).Returns(RuvarrResult.Success);
        IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>> search =
            Substitute.For<IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>();
        search.Handle(Arg.Any<SearchTvdbSeriesQuery>(), Arg.Any<CancellationToken>()).Returns((IReadOnlyList<TvdbSeriesSuggestion>)[]);
        Services.AddTransient(_ => _programHandler);
        Services.AddTransient(_ => _episodesHandler);
        Services.AddTransient(_ => _refreshHandler);
        Services.AddTransient(_ => _removeHandler);
        Services.AddTransient(_ => Substitute.For<IRequestHandler<MatchProgramCommand>>());
        Services.AddTransient(_ => search);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public async Task ReloadsTheProgramAndItsEpisodes_WithoutRequestingARefresh_AfterTheMatchIsRemoved()
    {
        // Arrange
        IRenderedComponent<ProgramDetail> cut = await RenderMatchedAsync();
        await cut.FindAll("button.action-button").Single(b => b.TextContent.Trim() == "Fix Match").ClickAsync();
        await cut.WaitForAssertionAsync(() => cut.FindAll(".dialog-actions button").Any(b => b.TextContent.Trim() == "Remove match").ShouldBeTrue());
        await ClickActionAsync(cut, "Remove match");

        // Act
        await ClickActionAsync(cut, "Confirm remove");

        // Assert
        await _removeHandler.Received(1).Handle(new RemoveProgramMatchCommand(ProgramRuvId), Arg.Any<CancellationToken>());
        await cut.WaitForAssertionAsync(() => cut.FindAll("button.action-button").Any(b => b.TextContent.Trim() == "Match").ShouldBeTrue());
        _episodesHandler.ReceivedCalls().Count().ShouldBe(2);
        await _refreshHandler.DidNotReceive().Handle(Arg.Any<RefreshProgramCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReloadsTheProgram_WhenItsMatchIsRemovedElsewhere()
    {
        // Arrange
        IRenderedComponent<ProgramDetail> cut = await RenderMatchedAsync();

        // Act
        _broadcaster.Publish(new ProgramUnmatchedEvent(ProgramRuvId, "Ófærð"));

        // Assert
        await cut.WaitForAssertionAsync(() => cut.FindAll("button.action-button").Any(b => b.TextContent.Trim() == "Match").ShouldBeTrue());
        await _refreshHandler.DidNotReceive().Handle(Arg.Any<RefreshProgramCommand>(), Arg.Any<CancellationToken>());
    }

    private async Task<IRenderedComponent<ProgramDetail>> RenderMatchedAsync()
    {
        IRenderedComponent<ProgramDetail> cut = Render<ProgramDetail>(parameters => parameters.Add(p => p.RuvId, ProgramRuvId));
        await cut.WaitForAssertionAsync(() => cut.FindAll("button.action-button").Any(b => b.TextContent.Trim() == "Fix Match").ShouldBeTrue());
        return cut;
    }

    private static Task ClickActionAsync(IRenderedComponent<ProgramDetail> cut, string label) =>
        cut.FindAll(".dialog-actions button").Single(b => b.TextContent.Trim() == label).ClickAsync();

    private static ProgramSummary Matched() => Unmatched() with { SeriesName = "Trapped", TvdbSeriesId = 247897 };

    private static ProgramSummary Unmatched() => new(
        Channel: "RÚV",
        ProgramName: "Ófærð",
        ProgramRuvId: ProgramRuvId,
        IsMonitored: false,
        HasMissingEpisodes: false,
        SeriesName: null,
        TvdbUrl: null,
        TvdbSeriesId: null,
        RuvUrl: null,
        EpisodeMatchStatus: EpisodeMatchStatus.NoneMatched,
        ImageUrl: null,
        IsMovieMatch: false,
        Description: null,
        EpisodeCount: 0,
        ManualSeasons: [],
        ParsedSeasonToken: null,
        ParsedSeasonNumber: null,
        IsMovieCandidate: false,
        ForeignName: null,
        RuvRuntimeMinutes: null,
        TmdbMovieId: null,
        IsLeftUnmatched: true);

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _activity.DisposeAsync();
    }
}
