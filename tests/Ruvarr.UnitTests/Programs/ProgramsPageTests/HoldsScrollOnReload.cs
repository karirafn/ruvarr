using Bunit;

using Microsoft.JSInterop;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Components.Lists;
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

public sealed class HoldsScrollOnReload : BunitContext
{
    private readonly Ruvarr.UnitTests.Activity.ActivityHarness _activity = new();
    private readonly DomainEventBroadcaster _broadcaster = new();
    private readonly IStreamingRequestHandler<GetProgramsQuery, ProgramSummary> _programsHandler =
        Substitute.For<IStreamingRequestHandler<GetProgramsQuery, ProgramSummary>>();

    public HoldsScrollOnReload()
    {
        Services.AddSingleton(new ProgramRefreshNotifier(TimeProvider.System));
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(_activity.Monitor);
        Services.AddSingleton<IDomainEventBroadcaster>(_broadcaster);
        Services.AddSingleton(new ProgramsFilterState());
        Services.AddSingleton<ILogger<ProgramsPage>>(new RecordingLogger<ProgramsPage>());
        Services.AddTransient(_ => _programsHandler);
        Services.AddTransient(_ => Substitute.For<IRequestHandler<RefreshProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<MatchProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>());
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public async Task ShiftsDownOneRow_WhenAProgramIsAddedAboveTheScreen()
    {
        // Arrange
        GivenQueries([1, 2, 3, 4], [1, 9, 2, 3, 4]);
        GivenRowsOnScreen("3", "4");
        IRenderedComponent<ProgramsPage> cut = await RenderWithRowsAsync(4);

        // Act
        PublishProgramCreated();

        // Assert
        await cut.WaitForAssertionAsync(() => RowIds(cut).ShouldBe(["1", "9", "2", "3", "4"]));
        (await ShiftsAsync()).ShouldBe([ListRow.Height]);
    }

    [Fact]
    public async Task ShiftsUpOneRow_WhenAProgramIsRemovedAboveTheScreen()
    {
        // Arrange
        GivenQueries([1, 2, 3, 4], [1, 3, 4]);
        GivenRowsOnScreen("3", "4");
        IRenderedComponent<ProgramsPage> cut = await RenderWithRowsAsync(4);

        // Act
        PublishProgramCreated();

        // Assert
        await cut.WaitForAssertionAsync(() => RowIds(cut).ShouldBe(["1", "3", "4"]));
        (await ShiftsAsync()).ShouldBe([-ListRow.Height]);
    }

    [Fact]
    public async Task FollowsTheFirstRowOnScreen_WhenRowsAboveAreReSorted()
    {
        // Arrange
        GivenQueries([1, 2, 3, 4], [2, 3, 1, 4]);
        GivenRowsOnScreen("3", "4");
        IRenderedComponent<ProgramsPage> cut = await RenderWithRowsAsync(4);

        // Act
        PublishProgramCreated();

        // Assert
        await cut.WaitForAssertionAsync(() => RowIds(cut).ShouldBe(["2", "3", "1", "4"]));
        (await ShiftsAsync()).ShouldBe([-ListRow.Height]);
    }

    [Fact]
    public async Task ShiftsBeforeTheNewRowsRender()
    {
        // Arrange
        GivenQueries([1, 2, 3, 4], [1, 9, 2, 3, 4]);
        GivenRowsOnScreen("3", "4");
        JSRuntimeInvocationHandler shift = JSInterop.SetupVoid("shiftListOnRender", _ => true);
        IRenderedComponent<ProgramsPage> cut = await RenderWithRowsAsync(4);

        // Act
        PublishProgramCreated();
        await Poll.UntilAsync(() => shift.Invocations.Count == 1);

        // Assert
        RowIds(cut).ShouldBe(["1", "2", "3", "4"]);
        shift.SetVoidResult();
        await cut.WaitForAssertionAsync(() => RowIds(cut).ShouldBe(["1", "9", "2", "3", "4"]));
    }

    [Fact]
    public async Task DoesNotShift_WhenAFilterChangeReloads()
    {
        // Arrange
        GivenQueries([1, 2, 3, 4], [1, 9, 2, 3, 4]);
        GivenRowsOnScreen("3", "4");
        IRenderedComponent<ProgramsPage> cut = await RenderWithRowsAsync(4);

        // Act
        await cut.Find("select[aria-label='Monitored filter']").ChangeAsync(new() { Value = MonitoredFilter.Monitored.ToString() });

        // Assert
        await cut.WaitForAssertionAsync(() => RowIds(cut).ShouldBe(["1", "9", "2", "3", "4"]));
        (await ShiftsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task ReloadsWithoutShifting_WhenTheRowsOnScreenAreUnknown()
    {
        // Arrange
        GivenQueries([1, 2, 3, 4], [1, 9, 2, 3, 4]);
        IRenderedComponent<ProgramsPage> cut = await RenderWithRowsAsync(4);

        // Act
        PublishProgramCreated();

        // Assert
        await cut.WaitForAssertionAsync(() => RowIds(cut).ShouldBe(["1", "9", "2", "3", "4"]));
        (await ShiftsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task ReloadsWithoutShifting_WhenReadingTheRowsOnScreenFails()
    {
        // Arrange
        GivenQueries([1, 2, 3, 4], [1, 9, 2, 3, 4]);
        JSInterop.Setup<string[]>("listRowsOnScreen", _ => true).SetException(new JSException("script bug"));
        IRenderedComponent<ProgramsPage> cut = await RenderWithRowsAsync(4);

        // Act
        PublishProgramCreated();

        // Assert
        await cut.WaitForAssertionAsync(() => RowIds(cut).ShouldBe(["1", "9", "2", "3", "4"]));
        (await ShiftsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Reloads_WhenTheShiftFails()
    {
        // Arrange
        GivenQueries([1, 2, 3, 4], [1, 9, 2, 3, 4]);
        GivenRowsOnScreen("3", "4");
        JSInterop.SetupVoid("shiftListOnRender", _ => true).SetException(new JSException("script bug"));
        IRenderedComponent<ProgramsPage> cut = await RenderWithRowsAsync(4);

        // Act
        PublishProgramCreated();

        // Assert
        await cut.WaitForAssertionAsync(() => RowIds(cut).ShouldBe(["1", "9", "2", "3", "4"]));
    }

    private async Task<IRenderedComponent<ProgramsPage>> RenderWithRowsAsync(int count)
    {
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();
        await cut.WaitForAssertionAsync(() => RowIds(cut).Length.ShouldBe(count));
        return cut;
    }

    private static string[] RowIds(IRenderedComponent<ProgramsPage> cut) =>
        [.. cut.FindAll(".list-table tbody tr[data-id]").Select(r => r.GetAttribute("data-id")!)];

    private void GivenRowsOnScreen(params string[] ids) =>
        JSInterop.Setup<string[]>("listRowsOnScreen", i => i.Arguments.Count == 1 && Equals(i.Arguments[0], ListRow.Height)).SetResult(ids);

    // Virtualize keeps calling JS on the renderer's thread after a render, and bUnit records those calls in
    // a list that is not thread-safe, so the invocations are read on the renderer's dispatcher.
    private Task<object?[]> ShiftsAsync() =>
        Renderer.Dispatcher.InvokeAsync(() => (object?[])[.. JSInterop.Invocations.Where(i => i.Identifier == "shiftListOnRender").Select(i => i.Arguments[0])]);

    private void GivenQueries(int[] first, int[] second) =>
        _programsHandler.Handle(Arg.Any<GetProgramsQuery>(), Arg.Any<CancellationToken>())
            .Returns(Yield(first), Yield(second));

    private void PublishProgramCreated() =>
        _broadcaster.Publish(new ProgramCreatedEvent(new RuvProgramBuilder().Build()));

    private static ProgramSummary Program(int ruvId) => new(
        Channel: "RÚV",
        ProgramName: $"Program {ruvId}",
        ProgramRuvId: ruvId,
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

    private static async IAsyncEnumerable<ProgramSummary> Yield(int[] ids)
    {
        await Task.Yield();
        foreach (int id in ids)
        {
            yield return Program(id);
        }
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _activity.DisposeAsync();
    }
}
