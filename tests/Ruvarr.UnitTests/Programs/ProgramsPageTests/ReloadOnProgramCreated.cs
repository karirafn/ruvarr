using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Commands.MatchProgram;
using Ruvarr.Programs.Commands.RefreshProgram;
using Ruvarr.Programs.Events;
using Ruvarr.Programs.Filters;
using Ruvarr.Programs.Queries.GetPrograms;
using Ruvarr.Programs.Queries.SearchTvdbSeries;
using Ruvarr.Testing.Builders;
using Ruvarr.Testing.Logging;

using Shouldly;

using ProgramsPage = Ruvarr.Programs.Programs;

namespace Ruvarr.UnitTests.Programs.ProgramsPageTests;

public sealed class ReloadOnProgramCreated : BunitContext
{
    private readonly Ruvarr.UnitTests.Activity.ActivityHarness _activity = new();
    private readonly DomainEventBroadcaster _broadcaster = new();
    private readonly RecordingLogger<ProgramsPage> _logger = new();
    private readonly IStreamingRequestHandler<GetProgramsQuery, ProgramSummary> _programsHandler =
        Substitute.For<IStreamingRequestHandler<GetProgramsQuery, ProgramSummary>>();

    public ReloadOnProgramCreated()
    {
        Services.AddSingleton(new ProgramRefreshNotifier(TimeProvider.System));
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(_activity.Monitor);
        Services.AddSingleton<IDomainEventBroadcaster>(_broadcaster);
        Services.AddSingleton(new ProgramsFilterState());
        Services.AddSingleton<ILogger<ProgramsPage>>(_logger);
        Services.AddTransient(_ => _programsHandler);
        Services.AddTransient(_ => Substitute.For<IRequestHandler<RefreshProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<MatchProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>());
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public async Task ReloadsOnTheNextEvent_AndLogsOneWarning_AfterAReloadFails()
    {
        // Arrange
        GivenQueries(Yield(Program("Before")), Throwing(), Yield(Program("After")));
        IRenderedComponent<ProgramsPage> cut = await RenderWithAsync("Before");

        // Act
        PublishProgramCreated();
        PublishProgramCreated();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find("a.program-link").TextContent.ShouldBe("After"));
        _logger.Entries.ShouldBe([(LogLevel.Warning, "Failed to handle ProgramCreatedEvent")]);
    }

    [Fact]
    public async Task KeepsThePrograms_WhileAnEventReloadRuns()
    {
        // Arrange
        TaskCompletionSource never = new();
        GivenQueries(Yield(Program("Before")), Pending(never.Task));
        IRenderedComponent<ProgramsPage> cut = await RenderWithAsync("Before");

        // Act
        PublishProgramCreated();
        await Poll.UntilAsync(() => _programsHandler.ReceivedCalls().Count() == 2);

        // Assert
        cut.Find("a.program-link").TextContent.ShouldBe("Before");
        cut.FindAll(".spinner").ShouldBeEmpty();
    }

    [Fact]
    public async Task KeepsThePrograms_AfterAnEventReloadFails()
    {
        // Arrange
        GivenQueries(Yield(Program("Before")), Throwing());
        IRenderedComponent<ProgramsPage> cut = await RenderWithAsync("Before");

        // Act
        PublishProgramCreated();
        await Poll.UntilAsync(() => _logger.Entries.Count == 1);

        // Assert
        cut.Find("a.program-link").TextContent.ShouldBe("Before");
        cut.FindAll(".spinner").ShouldBeEmpty();
    }

    [Fact]
    public async Task KeepsThePrograms_WhileAFilterChangeReloads()
    {
        // Arrange
        TaskCompletionSource query = new();
        GivenQueries(Yield(Program("Before")), Pending(query.Task));
        IRenderedComponent<ProgramsPage> cut = await RenderWithAsync("Before");

        // Act
        Task change = cut.Find("select[aria-label='Monitored filter']").ChangeAsync(new() { Value = MonitoredFilter.Monitored.ToString() });
        await Poll.UntilAsync(() => _programsHandler.ReceivedCalls().Count() == 2);

        // Assert
        cut.Find("a.program-link").TextContent.ShouldBe("Before");
        cut.FindAll(".spinner").ShouldBeEmpty();
        query.SetResult();
        await change;
    }

    private async Task<IRenderedComponent<ProgramsPage>> RenderWithAsync(string programName)
    {
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();
        await cut.WaitForAssertionAsync(() => cut.Find("a.program-link").TextContent.ShouldBe(programName));
        return cut;
    }

    private void GivenQueries(IAsyncEnumerable<ProgramSummary> first, params IAsyncEnumerable<ProgramSummary>[] rest) =>
        _programsHandler.Handle(Arg.Any<GetProgramsQuery>(), Arg.Any<CancellationToken>()).Returns(first, rest);

    private void PublishProgramCreated() =>
        _broadcaster.Publish(new ProgramCreatedEvent(new RuvProgramBuilder().Build()));

    private static ProgramSummary Program(string name) => new(
        Channel: "RÚV",
        ProgramName: name,
        ProgramRuvId: 42,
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

    private static async IAsyncEnumerable<ProgramSummary> Yield(ProgramSummary program)
    {
        await Task.Yield();
        yield return program;
    }

    private static async IAsyncEnumerable<ProgramSummary> Throwing()
    {
        await Task.FromException(new InvalidOperationException("database down"));
        yield break;
    }

    private static async IAsyncEnumerable<ProgramSummary> Pending(Task wait)
    {
        await wait;
        yield break;
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _activity.DisposeAsync();
    }
}
