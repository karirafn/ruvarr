using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Activity;
using Ruvarr.Contracts;
using Ruvarr.ProgramRefreshQueue;
using Ruvarr.Programs;
using Ruvarr.Programs.Commands.RefreshProgram;
using Ruvarr.Programs.Queries.GetProgram;
using Ruvarr.Programs.Queries.GetProgramEpisodes;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Testing.Logging;
using Ruvarr.UnitTests.Activity;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.ProgramDetailTests;

public sealed class RefreshWhileProcessing : BunitContext
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly ActivityHarness _activity = new();
    private readonly RecordingLogger<ProgramDetail> _logger = new();
    private const int ProgramRuvId = 42;
    private const string ProgramName = "Kastljós";

    private readonly ProgramRefreshNotifier _refreshNotifier;
    private readonly ActivityHarness.RecordingBroadcaster _broadcaster;
    private ProgramSummary? _program;
    private List<EpisodeSummary> _episodes = [];
    private bool _loadsFail;

    public RefreshWhileProcessing()
    {
        // The page reads the same RÚV sync queue the refresh run follows.
        _refreshNotifier = _activity.Sync;
        Services.AddSingleton(_refreshNotifier);
        Services.AddSingleton(_activity.Monitor);
        Services.AddSingleton<ILogger<ProgramDetail>>(_logger);

        _broadcaster = _activity.Broadcaster;
        Services.AddSingleton<IDomainEventBroadcaster>(_broadcaster);
        Ruvarr.Settings.ISettingsStore settings = Substitute.For<Ruvarr.Settings.ISettingsStore>();
        settings.Current.Returns(Ruvarr.Settings.RuvarrSettings.Empty);
        Services.AddSingleton(settings);

        _program = new(
            Channel: "RÚV",
            ProgramName: ProgramName,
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

        IRequestHandler<GetProgramQuery, ProgramSummary?> programHandler =
            Substitute.For<IRequestHandler<GetProgramQuery, ProgramSummary?>>();
        programHandler
            .Handle(Arg.Any<GetProgramQuery>(), Arg.Any<CancellationToken>())
            .Returns(_ => _loadsFail ? throw new InvalidOperationException("The database is unavailable") : _program);
        Services.AddTransient(_ => programHandler);

        IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> episodesHandler =
            Substitute.For<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();
        episodesHandler
            .Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>())
            .Returns(_ => _loadsFail ? throw new InvalidOperationException("The database is unavailable") : _episodes);
        Services.AddTransient(_ => episodesHandler);

        IRequestHandler<RefreshProgramCommand> refreshHandler =
            Substitute.For<IRequestHandler<RefreshProgramCommand>>();
        refreshHandler
            .Handle(Arg.Any<RefreshProgramCommand>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Success);
        Services.AddTransient(_ => refreshHandler);

        Services.AddTransient<IRequestHandler<Ruvarr.Programs.Commands.MatchProgram.MatchProgramCommand>>(
            _ => Substitute.For<IRequestHandler<Ruvarr.Programs.Commands.MatchProgram.MatchProgramCommand>>());
        Services.AddTransient<IRequestHandler<Ruvarr.Programs.Queries.SearchTvdbSeries.SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>(
            _ => Substitute.For<IRequestHandler<Ruvarr.Programs.Queries.SearchTvdbSeries.SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>());

        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public async Task WhenProgramIsProcessing_RendersSpinner_AndNoRefreshButton()
    {
        // Arrange — seed Processing state; broadcast a QueueChangedEvent so WatchRefreshQueueAsync reads it
        _refreshNotifier.Enqueue(ProgramRuvId, ProgramName);
        _refreshNotifier.MarkProcessing(ProgramRuvId);
        EmitOneQueueChangedEvent();

        // Act
        IRenderedComponent<ProgramDetail> cut = Render<ProgramDetail>(parameters =>
            parameters.Add(p => p.RuvId, ProgramRuvId));

        // Wait for WatchRefreshQueueAsync to process the event and call StateHasChanged
        await cut.WaitForStateAsync(() => cut.FindAll("[aria-label='Refreshing']").Count > 0);

        // Assert — Spinner (Refreshing) is shown; clickable Refresh button is gated away
        cut.FindAll("[aria-label='Refreshing']").Count.ShouldBeGreaterThan(0);
        cut.FindAll("button[title='Refresh program']").Count.ShouldBe(0);
    }

    [Fact]
    public async Task WhenProgramIsPending_RendersClock_AndNoRefreshButton()
    {
        // Arrange
        _refreshNotifier.Enqueue(ProgramRuvId, ProgramName);
        EmitOneQueueChangedEvent();

        // Act
        IRenderedComponent<ProgramDetail> cut = Render<ProgramDetail>(parameters =>
            parameters.Add(p => p.RuvId, ProgramRuvId));

        await cut.WaitForStateAsync(() => cut.FindAll("[aria-label='Pending']").Count > 0);

        // Assert — Clock (Pending) is shown; clickable Refresh button is gated away
        cut.FindAll("[aria-label='Pending']").Count.ShouldBeGreaterThan(0);
        cut.FindAll("button[title='Refresh program']").Count.ShouldBe(0);
    }

    [Fact]
    public void WhenProgramIsNotQueued_RendersRefreshButton()
    {
        // Arrange — notifier is empty; program is absent from the queue

        // Act
        IRenderedComponent<ProgramDetail> cut = Render<ProgramDetail>(parameters =>
            parameters.Add(p => p.RuvId, ProgramRuvId));

        // Assert — clickable Refresh button is shown; no processing or queued feedback
        cut.FindAll("button[title='Refresh program']").Count.ShouldBe(1);
        cut.FindAll("[aria-label='Refreshing']").Count.ShouldBe(0);
        cut.FindAll("[aria-label='Pending']").Count.ShouldBe(0);
    }

    [Fact]
    public async Task AfterTheRuvSync_WhileTheTvdbLookupIsQueued_ShowsTheSpinner()
    {
        // Arrange
        await _activity.SeedProgramAsync(ProgramRuvId, ProgramName, matched: true, "a", "b");
        IRenderedComponent<ProgramDetail> cut = RenderPage();
        await RefreshAsync(cut, ProgramRuvId);

        // Act
        _refreshNotifier.MarkComplete(ProgramRuvId);
        _broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());

        // Assert
        await cut.WaitForAssertionAsync(() => cut.FindAll("[aria-label='Refreshing']").ShouldNotBeEmpty(), Timeout);
        cut.FindAll("button[title='Refresh program']").ShouldBeEmpty();
    }

    [Fact]
    public async Task FromTheClickToTheLastStep_NeverShowsTheRefreshButton()
    {
        // Arrange
        await _activity.SeedProgramAsync(ProgramRuvId, ProgramName, matched: true, "a", "b");
        IRenderedComponent<ProgramDetail> cut = RenderPage();
        bool clicked = false;
        bool sawRefreshButton = false;
        cut.OnMarkupUpdated += (_, _) => sawRefreshButton |= clicked && cut.Markup.Contains("title=\"Refresh program\"", StringComparison.Ordinal);

        // Act
        clicked = true;
        await cut.Find("button[title='Refresh program']").ClickAsync(new());
        await _activity.RefreshAsync(ProgramRuvId);
        // The click already shows the clock, so nothing on the page marks the run's broadcast arriving.
        await Task.Delay(200, Xunit.TestContext.Current.CancellationToken);
        _refreshNotifier.MarkComplete(ProgramRuvId);
        _broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());
        await cut.WaitForAssertionAsync(() => cut.FindAll("[aria-label='Refreshing']").ShouldNotBeEmpty(), Timeout);
        await Task.Delay(200, Xunit.TestContext.Current.CancellationToken);
        bool sawBeforeTheLastStep = sawRefreshButton;
        FinishEpisodeLookup();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.FindAll("button[title='Refresh program']").ShouldHaveSingleItem(), Timeout);
        sawBeforeTheLastStep.ShouldBeFalse();
    }

    [Fact]
    public async Task SeriesMatchedByTheRefresh_StaysBusyUntilTheEpisodeLookupIsDone()
    {
        // Arrange
        await _activity.SeedProgramAsync(ProgramRuvId, ProgramName, matched: false, "a", "b");
        IRenderedComponent<ProgramDetail> cut = RenderPage();
        await RefreshAsync(cut, ProgramRuvId);
        _activity.CompleteSync(ProgramRuvId);
        _broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());

        // Act: the series match queues the episode lookup before the series lookup completes.
        _activity.EpisodeLookups.Enqueue(ProgramRuvId, ProgramName);
        _activity.CompleteSeriesLookup(ProgramRuvId);
        _activity.Time.Advance(ActivityMonitor.ThrottleInterval);

        // Assert
        await Task.Delay(200, Xunit.TestContext.Current.CancellationToken);
        cut.FindAll("[aria-label='Refreshing']").ShouldNotBeEmpty();
        FinishEpisodeLookup();
        await cut.WaitForAssertionAsync(() => cut.FindAll("button[title='Refresh program']").ShouldHaveSingleItem(), Timeout);
    }

    [Fact]
    public async Task OpenedDuringTheTvdbLookup_FirstRenderWithDataShowsTheSpinner()
    {
        // Arrange
        await _activity.SeedProgramAsync(ProgramRuvId, ProgramName, matched: true, "a", "b");
        await _activity.RefreshAsync(ProgramRuvId);
        _activity.CompleteSync(ProgramRuvId);

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderPage();

        // Assert
        cut.FindAll("[aria-label='Refreshing']").ShouldNotBeEmpty();
        cut.FindAll("button[title='Refresh program']").ShouldBeEmpty();
    }

    [Fact]
    public void OpenedWhileQueuedForTheRuvSync_FirstRenderWithDataShowsTheClock()
    {
        // Arrange
        _refreshNotifier.Enqueue(ProgramRuvId, ProgramName);

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderPage();

        // Assert
        cut.FindAll("[aria-label='Pending']").ShouldNotBeEmpty();
    }

    [Fact]
    public async Task InATvdbQueueOnlyForABackgroundLookup_ShowsTheRefreshButton()
    {
        // Arrange
        _activity.EpisodeLookups.Enqueue(ProgramRuvId, ProgramName);
        _activity.Monitor.OnQueueChanged();

        // Act
        IRenderedComponent<ProgramDetail> cut = RenderPage();

        // Assert
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);
        cut.FindAll("button[title='Refresh program']").ShouldHaveSingleItem();
    }

    [Fact]
    public async Task RefreshFinished_ReloadsTheProgramAndEpisodes_BeforeTheButtonReturns()
    {
        // Arrange
        await _activity.SeedProgramAsync(ProgramRuvId, ProgramName, matched: true, "a", "b");
        IRenderedComponent<ProgramDetail> cut = RenderPage();
        await RefreshAsync(cut, ProgramRuvId);
        _activity.CompleteSync(ProgramRuvId);
        _broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());
        await cut.WaitForAssertionAsync(() => cut.FindAll("[aria-label='Refreshing']").ShouldNotBeEmpty(), Timeout);
        bool buttonBeforeData = false;
        cut.OnMarkupUpdated += (_, _) =>
        {
            string markup = cut.Markup;
            buttonBeforeData |= markup.Contains("title=\"Refresh program\"", StringComparison.Ordinal)
                && !(markup.Contains("Kastljós á TVDB", StringComparison.Ordinal) && markup.Contains("Fyrsti þáttur", StringComparison.Ordinal));
        };
        _program = _program! with { SeriesName = "Kastljós á TVDB" };
        _episodes = [Episode("Fyrsti þáttur")];

        // Act
        FinishEpisodeLookup();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.FindAll("button[title='Refresh program']").ShouldHaveSingleItem(), Timeout);
        cut.Find(".series-name").TextContent.ShouldBe("Kastljós á TVDB");
        cut.Markup.ShouldContain("Fyrsti þáttur");
        buttonBeforeData.ShouldBeFalse();
    }

    [Fact]
    public async Task RefreshFinished_WhenTheReloadFails_LogsAWarning_KeepsTheData_AndTheButtonReturns()
    {
        // Arrange
        await _activity.SeedProgramAsync(ProgramRuvId, ProgramName, matched: true, "a", "b");
        _episodes = [Episode("Fyrsti þáttur")];
        IRenderedComponent<ProgramDetail> cut = RenderPage();
        await RefreshAsync(cut, ProgramRuvId);
        _activity.CompleteSync(ProgramRuvId);
        _loadsFail = true;

        // Act
        FinishEpisodeLookup();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.FindAll("button[title='Refresh program']").ShouldHaveSingleItem(), Timeout);
        _logger.Entries.ShouldContain(e => e.Level == LogLevel.Warning);
        cut.Find("h1").TextContent.ShouldBe(ProgramName);
        cut.Markup.ShouldContain("Fyrsti þáttur");
    }

    [Fact]
    public async Task RefreshEndedWithAFailedStep_TheButtonReturns()
    {
        // Arrange
        await _activity.SeedProgramAsync(ProgramRuvId, ProgramName, matched: true, "a", "b");
        IRenderedComponent<ProgramDetail> cut = RenderPage();
        await RefreshAsync(cut, ProgramRuvId);
        _activity.CompleteSync(ProgramRuvId);
        _activity.RefreshFailures.Record(ProgramRuvId, RefreshStep.Tvdb);

        // Act
        FinishEpisodeLookup();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.FindAll("button[title='Refresh program']").ShouldHaveSingleItem(), Timeout);
    }

    [Fact]
    public async Task ProgramDeletedByTheRefresh_ShowsProgramNotFound()
    {
        // Arrange
        await _activity.SeedProgramAsync(ProgramRuvId, ProgramName, matched: false, "a");
        IRenderedComponent<ProgramDetail> cut = RenderPage();
        await RefreshAsync(cut, ProgramRuvId);
        _program = null;

        // Act
        _activity.CompleteSync(ProgramRuvId);
        _activity.Time.Advance(ActivityMonitor.ThrottleInterval);

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find(".empty-state").TextContent.ShouldContain("Program not found."), Timeout);
        cut.FindAll(".spinner").ShouldBeEmpty();
    }

    private IRenderedComponent<ProgramDetail> RenderPage() =>
        Render<ProgramDetail>(parameters => parameters.Add(p => p.RuvId, ProgramRuvId));

    // The page learns of the run from the monitor's broadcast, on its own event loop.
    // The page learns of the run from the monitor's broadcast, on its own event loop. Nothing but that
    // broadcast makes the page read the queue, so the clock shows once the page has seen the run.
    private async Task RefreshAsync(IRenderedComponent<ProgramDetail> cut, int ruvId)
    {
        await _activity.RefreshAsync(ruvId);
        await cut.WaitForAssertionAsync(() => cut.FindAll("[aria-label='Pending']").ShouldNotBeEmpty(), Timeout);
    }

    private void FinishEpisodeLookup()
    {
        _activity.CompleteEpisodeLookup(ProgramRuvId);
        _activity.Time.Advance(ActivityMonitor.ThrottleInterval);
    }

    private static EpisodeSummary Episode(string title) =>
        new(title, "ep1", string.Empty, [], new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), null, TimeSpan.FromMinutes(30), null);

    private void EmitOneQueueChangedEvent() =>
        _broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _activity.DisposeAsync();
    }
}
