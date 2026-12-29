using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Activity;
using Ruvarr.Contracts;
using Ruvarr.ProgramRefreshQueue;
using Ruvarr.Programs.Commands.RefreshProgram;
using Ruvarr.Programs.Events;
using Ruvarr.Programs.Filters;
using Ruvarr.Programs.Queries.GetPrograms;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Testing.Logging;
using Ruvarr.UnitTests.Activity;

using Shouldly;

using ProgramsPage = Ruvarr.Programs.Programs;

namespace Ruvarr.UnitTests.Programs.ProgramsPageTests;

public sealed class RefreshWhileProcessing : BunitContext
{
    private readonly Ruvarr.UnitTests.Activity.ActivityHarness _activity = new();
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private const int ProgramRuvId = 42;
    private const int OtherRuvId = 43;
    private const string ProgramName = "Kastljós";

    private readonly ProgramRefreshNotifier _refreshNotifier;
    private readonly ActivityHarness.RecordingBroadcaster _broadcaster;

    private readonly RecordingLogger<ProgramsPage> _logger = new();
    private List<ProgramSummary> _programs;
    private bool _loadsFail;
    private int _loads;

    public RefreshWhileProcessing()
    {
        // The page reads the same RÚV sync queue the refresh run follows.
        _refreshNotifier = _activity.Sync;
        Services.AddSingleton(_refreshNotifier);
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(_activity.Monitor);
        Services.AddSingleton<ILogger<ProgramsPage>>(_logger);

        _broadcaster = _activity.Broadcaster;
        Services.AddSingleton<IDomainEventBroadcaster>(_broadcaster);

        Services.AddSingleton(new ProgramsFilterState());

        ProgramSummary program = new(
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
        _programs = [program];

        IStreamingRequestHandler<GetProgramsQuery, ProgramSummary> programsHandler =
            Substitute.For<IStreamingRequestHandler<GetProgramsQuery, ProgramSummary>>();
        programsHandler
            .Handle(Arg.Any<GetProgramsQuery>(), Arg.Any<CancellationToken>())
            .Returns(_ => Load());
        Services.AddTransient(_ => programsHandler);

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
        // Arrange — seed Processing state; broadcast a QueueChangedEvent so WatchAsync reads it
        _refreshNotifier.Enqueue(ProgramRuvId, ProgramName);
        _refreshNotifier.MarkProcessing(ProgramRuvId);
        EmitOneQueueChangedEvent();

        // Act
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();

        // Wait for program list to load and WatchAsync to process the event
        await cut.WaitForStateAsync(() => cut.FindAll("[aria-label='Refreshing']").Count > 0);

        // Assert — Spinner (Refreshing) is shown; clickable Refresh button is gated away for this item
        cut.FindAll("[aria-label='Refreshing']").Count.ShouldBeGreaterThan(0);
        cut.FindAll("button[title='Refresh']").Count.ShouldBe(0);
    }

    [Fact]
    public async Task WhenProgramIsPending_RendersClock_AndNoRefreshButton()
    {
        // Arrange
        _refreshNotifier.Enqueue(ProgramRuvId, ProgramName);
        EmitOneQueueChangedEvent();

        // Act
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();

        await cut.WaitForStateAsync(() => cut.FindAll("[aria-label='Pending']").Count > 0);

        // Assert — Clock (Pending) is shown; clickable Refresh button is gated away
        cut.FindAll("[aria-label='Pending']").Count.ShouldBeGreaterThan(0);
        cut.FindAll("button[title='Refresh']").Count.ShouldBe(0);
    }

    [Fact]
    public async Task WhenProgramIsNotQueued_RendersRefreshButton()
    {
        // Arrange — notifier is empty; program is absent from the queue

        // Act
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();

        // Wait for the program list to load
        await cut.WaitForStateAsync(() => cut.FindAll("button[title='Refresh']").Count > 0);

        // Assert — clickable Refresh button is shown; no processing or queued feedback
        cut.FindAll("button[title='Refresh']").Count.ShouldBe(1);
        cut.FindAll("[aria-label='Refreshing']").Count.ShouldBe(0);
        cut.FindAll("[aria-label='Pending']").Count.ShouldBe(0);
    }

    [Fact]
    public async Task AfterTheRuvSync_WhileTheTvdbLookupIsQueued_ShowsTheSpinner()
    {
        // Arrange
        await _activity.SeedProgramAsync(ProgramRuvId, ProgramName, matched: true, "a", "b");
        IRenderedComponent<ProgramsPage> cut = RenderPage();
        await RefreshAsync(cut, ProgramRuvId);

        // Act
        _refreshNotifier.MarkComplete(ProgramRuvId);
        _broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());

        // Assert
        await cut.WaitForAssertionAsync(() => cut.FindAll("[aria-label='Refreshing']").ShouldNotBeEmpty(), Timeout);
        cut.FindAll("button[title='Refresh']").ShouldBeEmpty();
    }

    [Fact]
    public async Task OpenedDuringTheTvdbLookup_FirstRenderWithDataShowsTheSpinner()
    {
        // Arrange
        await _activity.SeedProgramAsync(ProgramRuvId, ProgramName, matched: true, "a", "b");
        await _activity.RefreshAsync(ProgramRuvId);
        _activity.CompleteSync(ProgramRuvId);

        // Act
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();
        // Virtualize renders the table before its rows, so the first render with data is the first with a row.
        await cut.WaitForElementAsync(".list-table tbody tr");

        // Assert
        cut.FindAll("[aria-label='Refreshing']").ShouldNotBeEmpty();
        cut.FindAll("button[title='Refresh']").ShouldBeEmpty();
    }

    [Fact]
    public async Task InATvdbQueueOnlyForABackgroundLookup_ShowsTheRefreshButton()
    {
        // Arrange
        _activity.SeriesLookups.Enqueue(ProgramRuvId, ProgramName);
        _activity.Monitor.OnQueueChanged();

        // Act
        IRenderedComponent<ProgramsPage> cut = RenderPage();

        // Assert
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);
        cut.FindAll("button[title='Refresh']").ShouldHaveSingleItem();
    }

    [Fact]
    public async Task SeveralProgramsRefreshing_EachButtonReturnsWhenItsProgramIsFinished()
    {
        // Arrange
        _programs.Add(_programs[0] with { ProgramRuvId = OtherRuvId, ProgramName = "Landinn" });
        await _activity.SeedProgramAsync(ProgramRuvId, ProgramName, matched: false, "a");
        await _activity.SeedProgramAsync(OtherRuvId, "Landinn", matched: false, "b");
        IRenderedComponent<ProgramsPage> cut = RenderPage();
        await RefreshAsync(cut, ProgramRuvId);
        await RefreshAsync(cut, OtherRuvId);

        // Act
        _activity.CompleteSync(ProgramRuvId);
        _broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());

        // Assert
        await cut.WaitForAssertionAsync(() => RowActions(cut, ProgramRuvId).QuerySelector("button[title='Refresh']").ShouldNotBeNull(), Timeout);
        RowActions(cut, OtherRuvId).QuerySelector("button[title='Refresh']").ShouldBeNull();
    }

    [Fact]
    public async Task RefreshFinished_ReloadsTheList_BeforeTheButtonReturns()
    {
        // Arrange
        await _activity.SeedProgramAsync(ProgramRuvId, ProgramName, matched: true, "a", "b");
        IRenderedComponent<ProgramsPage> cut = RenderPage();
        await RefreshAsync(cut, ProgramRuvId);
        _activity.CompleteSync(ProgramRuvId);
        _broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());
        await cut.WaitForAssertionAsync(() => cut.FindAll("[aria-label='Refreshing']").ShouldNotBeEmpty(), Timeout);
        bool buttonBeforeData = false;
        cut.OnMarkupUpdated += (_, _) =>
        {
            string markup = cut.Markup;
            buttonBeforeData |= markup.Contains("title=\"Refresh\"", StringComparison.Ordinal)
                && !markup.Contains("Kastljós á TVDB", StringComparison.Ordinal);
        };
        _programs = [_programs[0] with { SeriesName = "Kastljós á TVDB" }];

        // Act
        FinishEpisodeLookup();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.FindAll("button[title='Refresh']").ShouldHaveSingleItem(), Timeout);
        cut.Find(".list-match").TextContent.ShouldContain("Kastljós á TVDB");
        buttonBeforeData.ShouldBeFalse();
    }

    [Fact]
    public async Task RefreshFinished_ReloadsTheList_WhenAThrottledReloadHasJustRun()
    {
        // Arrange
        await _activity.SeedProgramAsync(ProgramRuvId, ProgramName, matched: true, "a", "b");
        IRenderedComponent<ProgramsPage> cut = RenderPage();
        await RefreshAsync(cut, ProgramRuvId);
        _activity.CompleteSync(ProgramRuvId);
        int loadsBefore = Volatile.Read(ref _loads);
        _broadcaster.Publish(new ProgramMonitoredStatusChangedEvent(ProgramRuvId, true));
        await cut.WaitForAssertionAsync(() => Volatile.Read(ref _loads).ShouldBeGreaterThan(loadsBefore), Timeout);
        _programs = [_programs[0] with { SeriesName = "Kastljós á TVDB" }];

        // Act
        FinishEpisodeLookup();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find(".list-match").TextContent.ShouldContain("Kastljós á TVDB"), Timeout);
    }

    [Fact]
    public async Task RefreshFinished_WhenTheReloadFails_LogsAWarning_KeepsTheList_AndTheButtonReturns()
    {
        // Arrange
        await _activity.SeedProgramAsync(ProgramRuvId, ProgramName, matched: true, "a", "b");
        IRenderedComponent<ProgramsPage> cut = RenderPage();
        await RefreshAsync(cut, ProgramRuvId);
        _activity.CompleteSync(ProgramRuvId);
        _loadsFail = true;

        // Act
        FinishEpisodeLookup();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.FindAll("button[title='Refresh']").ShouldHaveSingleItem(), Timeout);
        _logger.Entries.ShouldContain(e => e.Level == LogLevel.Warning);
        cut.Find(".program-link").TextContent.ShouldBe(ProgramName);
    }

    [Fact]
    public async Task RefreshEndedWithAFailedStep_TheButtonReturns()
    {
        // Arrange
        await _activity.SeedProgramAsync(ProgramRuvId, ProgramName, matched: true, "a", "b");
        IRenderedComponent<ProgramsPage> cut = RenderPage();
        await RefreshAsync(cut, ProgramRuvId);
        _activity.CompleteSync(ProgramRuvId);
        _activity.RefreshFailures.Record(ProgramRuvId, RefreshStep.Tvdb);

        // Act
        FinishEpisodeLookup();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.FindAll("button[title='Refresh']").ShouldHaveSingleItem(), Timeout);
    }

    private IRenderedComponent<ProgramsPage> RenderPage()
    {
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();
        cut.WaitForElement(".list-table");
        return cut;
    }

    private static AngleSharp.Dom.IElement RowActions(IRenderedComponent<ProgramsPage> cut, int ruvId) =>
        cut.FindAll(".list-table tbody tr").Single(r => r.QuerySelector($"a[href='/program/{ruvId}']") is not null);

    // The page learns of the run from the monitor's broadcast, on its own event loop. Nothing but that
    // broadcast makes the page read the queue, so the row's clock shows once the page has seen the run.
    private async Task RefreshAsync(IRenderedComponent<ProgramsPage> cut, int ruvId)
    {
        await _activity.RefreshAsync(ruvId);
        await cut.WaitForAssertionAsync(() => RowActions(cut, ruvId).QuerySelector("[aria-label='Pending']").ShouldNotBeNull(), Timeout);
    }

    private void FinishEpisodeLookup()
    {
        _activity.CompleteEpisodeLookup(ProgramRuvId);
        _activity.Time.Advance(ActivityMonitor.ThrottleInterval);
    }

    private async IAsyncEnumerable<ProgramSummary> Load()
    {
        await Task.Yield();
        Interlocked.Increment(ref _loads);
        if (_loadsFail)
        {
            throw new InvalidOperationException("The database is unavailable");
        }

        foreach (ProgramSummary program in _programs)
        {
            yield return program;
        }
    }

    private void EmitOneQueueChangedEvent() =>
        _broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _activity.DisposeAsync();
    }
}
