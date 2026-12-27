using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs;
using Ruvarr.Programs.Commands.MatchProgram;
using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Commands.RefreshProgram;
using Ruvarr.Programs.Events;
using Ruvarr.Programs.Queries.GetProgram;
using Ruvarr.Programs.Queries.GetProgramEpisodes;
using Ruvarr.Programs.Queries.SearchTvdbSeries;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;
using Ruvarr.Testing.Logging;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.ProgramDetailTests;

public sealed class ReloadOnEpisodeMatched : BunitContext
{
    private readonly Ruvarr.UnitTests.Activity.ActivityHarness _activity = new();

    private const int ProgramRuvId = 42;

    // ProgramDetail skips a match event that arrives within 200 ms of its last reload.
    private static readonly TimeSpan PastTheThrottle = TimeSpan.FromMilliseconds(300);

    private readonly DomainEventBroadcaster _broadcaster = new();
    private readonly RecordingLogger<ProgramDetail> _logger = new();
    private readonly IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> _episodesHandler =
        Substitute.For<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();

    private readonly IRequestHandler<GetProgramQuery, ProgramSummary?> _programHandler =
        Substitute.For<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

    public ReloadOnEpisodeMatched()
    {
        Services.AddSingleton(new ProgramRefreshNotifier(TimeProvider.System));
        Services.AddSingleton(_activity.Monitor);
        Services.AddSingleton<IDomainEventBroadcaster>(_broadcaster);
        Services.AddSingleton<ILogger<ProgramDetail>>(_logger);
        ISettingsStore settings = Substitute.For<ISettingsStore>();
        settings.Current.Returns(RuvarrSettings.Empty);
        Services.AddSingleton(settings);

        _programHandler.Handle(Arg.Any<GetProgramQuery>(), Arg.Any<CancellationToken>()).Returns(Program());
        Services.AddTransient(_ => _programHandler);
        Services.AddTransient(_ => _episodesHandler);
        Services.AddTransient(_ => Substitute.For<IRequestHandler<RefreshProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<MatchProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>());
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public async Task ReloadsOnTheNextMatch_AndLogsOneWarning_AfterAReloadFails()
    {
        // Arrange
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>()).Returns(
            Episodes("Before"), Failed(), Episodes("After"));
        IRenderedComponent<ProgramDetail> cut = await RenderWithAsync("Before");
        PublishEpisodeMatched();
        await Poll.UntilAsync(() => _logger.Entries.Count == 1);
        await Task.Delay(PastTheThrottle, Xunit.TestContext.Current.CancellationToken);

        // Act
        PublishEpisodeMatched();

        // Assert
        await cut.WaitForAssertionAsync(() => EpisodeRow(cut).ShouldContain("After"));
        _logger.Entries.ShouldBe([(LogLevel.Warning, "Failed to handle EpisodeMatchedEvent")]);
    }

    [Fact]
    public async Task ReloadsTheEpisodes_WhenAnEpisodeOfThisProgramChangesSonarrStatus()
    {
        // Arrange
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>()).Returns(
            Episodes("Before"), Episodes("After"));
        IRenderedComponent<ProgramDetail> cut = await RenderWithAsync("Before");

        // Act
        _broadcaster.Publish(new EpisodeSonarrStatusChangedEvent(EpisodeOf(ProgramRuvId)));

        // Assert
        await cut.WaitForAssertionAsync(() => EpisodeRow(cut).ShouldContain("After"));
    }

    [Fact]
    public async Task ReloadsTheEpisodes_WhenAnEpisodeOfThisProgramChangesNumbers()
    {
        // Arrange
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>()).Returns(
            Episodes("Before"), Episodes("After"));
        IRenderedComponent<ProgramDetail> cut = await RenderWithAsync("Before");

        // Act
        _broadcaster.Publish(new EpisodeNumbersChangedEvent(EpisodeOf(ProgramRuvId)));

        // Assert
        await cut.WaitForAssertionAsync(() => EpisodeRow(cut).ShouldContain("After"));
    }

    [Fact]
    public async Task ReloadsTheEpisodes_WhenAnEpisodeOfThisProgramIsUnmatched()
    {
        // Arrange
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>()).Returns(
            Episodes("Before"), Episodes("After"));
        IRenderedComponent<ProgramDetail> cut = await RenderWithAsync("Before");

        // Act
        _broadcaster.Publish(new EpisodeUnmatchedEvent(EpisodeOf(ProgramRuvId)));

        // Assert
        await cut.WaitForAssertionAsync(() => EpisodeRow(cut).ShouldContain("After"));
    }

    [Fact]
    public async Task IgnoresAnUnmatch_OfAnotherProgram()
    {
        // Arrange
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>()).Returns(
            Episodes("Before"), Episodes("After"));
        IRenderedComponent<ProgramDetail> cut = await RenderWithAsync("Before");

        // Act
        _broadcaster.Publish(new EpisodeUnmatchedEvent(EpisodeOf(ProgramRuvId + 1)));
        await Task.Delay(PastTheThrottle, Xunit.TestContext.Current.CancellationToken);

        // Assert
        EpisodeRow(cut).ShouldContain("Before");
        _episodesHandler.ReceivedCalls().Count().ShouldBe(1);
    }

    [Fact]
    public async Task IgnoresASonarrStatusChange_OfAnotherProgram()
    {
        // Arrange
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>()).Returns(
            Episodes("Before"), Episodes("After"));
        IRenderedComponent<ProgramDetail> cut = await RenderWithAsync("Before");

        // Act
        _broadcaster.Publish(new EpisodeSonarrStatusChangedEvent(EpisodeOf(ProgramRuvId + 1)));
        await Task.Delay(PastTheThrottle, Xunit.TestContext.Current.CancellationToken);

        // Assert
        EpisodeRow(cut).ShouldContain("Before");
        _episodesHandler.ReceivedCalls().Count().ShouldBe(1);
    }

    [Fact]
    public async Task ReloadsTheProgram_WhenItsMovieChangesRadarrStatus()
    {
        // Arrange
        ProgramSummary movieProgram = Program() with { TmdbMovieId = 603 };
        _programHandler.Handle(Arg.Any<GetProgramQuery>(), Arg.Any<CancellationToken>()).Returns(
            movieProgram, movieProgram with { ProgramName = "Reloaded" });
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>()).Returns(Episodes("Before"));
        IRenderedComponent<ProgramDetail> cut = await RenderWithAsync("Before");

        // Act
        _broadcaster.Publish(new MovieRadarrStatusChangedEvent(new TmdbMovieBuilder().WithId(603).Build()));

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("Reloaded"));
    }

    [Fact]
    public async Task IgnoresARadarrStatusChange_OfAnotherMovie()
    {
        // Arrange
        ProgramSummary movieProgram = Program() with { TmdbMovieId = 603 };
        _programHandler.Handle(Arg.Any<GetProgramQuery>(), Arg.Any<CancellationToken>()).Returns(movieProgram);
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>()).Returns(Episodes("Before"));
        await RenderWithAsync("Before");

        // Act
        _broadcaster.Publish(new MovieRadarrStatusChangedEvent(new TmdbMovieBuilder().WithId(604).Build()));
        await Task.Delay(PastTheThrottle, Xunit.TestContext.Current.CancellationToken);

        // Assert
        _programHandler.ReceivedCalls().Count().ShouldBe(1);
    }

    [Fact]
    public async Task KeepsTheEpisodes_WhileAMatchReloadRuns()
    {
        // Arrange
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>()).Returns(
            Episodes("Before"), new TaskCompletionSource<List<EpisodeSummary>>().Task);
        IRenderedComponent<ProgramDetail> cut = await RenderWithAsync("Before");

        // Act
        PublishEpisodeMatched();
        await Poll.UntilAsync(() => _episodesHandler.ReceivedCalls().Count() == 2);

        // Assert
        EpisodeRow(cut).ShouldContain("Before");
        cut.FindAll(".spinner").ShouldBeEmpty();
    }

    [Fact]
    public async Task KeepsTheEpisodes_AfterAMatchReloadFails()
    {
        // Arrange
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>()).Returns(
            Episodes("Before"), Failed());
        IRenderedComponent<ProgramDetail> cut = await RenderWithAsync("Before");

        // Act
        PublishEpisodeMatched();
        await Poll.UntilAsync(() => _logger.Entries.Count == 1);

        // Assert
        EpisodeRow(cut).ShouldContain("Before");
        cut.FindAll(".spinner").ShouldBeEmpty();
    }

    [Fact]
    public async Task LogsNothing_WhenThePageIsDisposedWhileAMatchReloadRuns()
    {
        // Arrange
        TaskCompletionSource<List<EpisodeSummary>> reload = new();
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>()).Returns(
            Episodes("Before"), reload.Task);
        await RenderWithAsync("Before");
        PublishEpisodeMatched();
        await Poll.UntilAsync(() => _episodesHandler.ReceivedCalls().Count() == 2);

        // Act
        await DisposeComponentsAsync();
        reload.SetException(new ObjectDisposedException("scope"));
        await Task.Delay(PastTheThrottle, Xunit.TestContext.Current.CancellationToken);

        // Assert
        _logger.Entries.ShouldBeEmpty();
    }

    private async Task<IRenderedComponent<ProgramDetail>> RenderWithAsync(string episodeTitle)
    {
        IRenderedComponent<ProgramDetail> cut = Render<ProgramDetail>(parameters => parameters.Add(p => p.RuvId, ProgramRuvId));
        await cut.WaitForAssertionAsync(() => EpisodeRow(cut).ShouldContain(episodeTitle));
        return cut;
    }

    private static string EpisodeRow(IRenderedComponent<ProgramDetail> cut) =>
        cut.Find(".episodes-table tbody tr").TextContent;

    private void PublishEpisodeMatched() =>
        _broadcaster.Publish(new EpisodeMatchedEvent(new RuvEpisodeBuilder()
            .WithProgram(new RuvProgramBuilder().WithRuvId(ProgramRuvId).Build())
            .Build()));

    private static RuvEpisode EpisodeOf(int programRuvId) => new RuvEpisodeBuilder()
        .WithProgram(new RuvProgramBuilder().WithRuvId(programRuvId).Build())
        .Build();

    private static Task<List<EpisodeSummary>> Failed() =>
        Task.FromException<List<EpisodeSummary>>(new InvalidOperationException("database down"));

    private static Task<List<EpisodeSummary>> Episodes(string title) => Task.FromResult<List<EpisodeSummary>>(
    [
        new EpisodeSummary(
            EpisodeTitle: title,
            EpisodeRuvId: "ep1",
            EpisodeDescription: "",
            TvdbMatches: [],
            FirstRun: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            RuvUrl: null,
            Duration: TimeSpan.FromMinutes(30),
            SonarrStatus: null),
    ]);

    private static ProgramSummary Program() => new(
        Channel: "RÚV",
        ProgramName: "Kastljós",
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
        TmdbMovieId: null);

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _activity.DisposeAsync();
    }
}
