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

using Shouldly;

using ProgramsPage = Ruvarr.Programs.Programs;

namespace Ruvarr.UnitTests.Programs.ProgramsPageTests;

public sealed class FilterSelection : BunitContext
{
    private readonly Ruvarr.UnitTests.Activity.ActivityHarness _activity = new();
    private readonly IStreamingRequestHandler<GetProgramsQuery, ProgramSummary> _programsHandler =
        Substitute.For<IStreamingRequestHandler<GetProgramsQuery, ProgramSummary>>();

    private readonly ProgramsFilterState _filterState = new();

    public FilterSelection()
    {
        Services.AddSingleton(new ProgramRefreshNotifier(TimeProvider.System));
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(_activity.Monitor);
        IDomainEventBroadcaster broadcaster = Substitute.For<IDomainEventBroadcaster>();
        broadcaster.Subscribe<QueueChangedEvent<ProgramRefreshQueueItemSummary>>(Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<QueueChangedEvent<ProgramRefreshQueueItemSummary>>());
        broadcaster.Subscribe<ProgramCreatedEvent>(Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<ProgramCreatedEvent>());
        Services.AddSingleton(broadcaster);
        Services.AddSingleton(_filterState);

        _programsHandler.Handle(Arg.Any<GetProgramsQuery>(), Arg.Any<CancellationToken>())
            .Returns(_ => AsyncEnumerable.Empty<ProgramSummary>());
        Services.AddTransient(_ => _programsHandler);
        Services.AddTransient(_ => Substitute.For<IRequestHandler<RefreshProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<MatchProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>());
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public void ChoosingAMonitoredValue_QueriesOnceWithThatFilter_AndKeepsItInTheFilterState()
    {
        // Arrange
        IRenderedComponent<ProgramsPage> cut = Render<ProgramsPage>();
        cut.WaitForElement("select[aria-label='Monitored filter']");
        cut.WaitForAssertion(() => _programsHandler.ReceivedCalls().ShouldNotBeEmpty());
        _programsHandler.ClearReceivedCalls();

        // Act
        cut.Find("select[aria-label='Monitored filter']").Change(MonitoredFilter.NotMonitored.ToString());

        // Assert
        cut.WaitForAssertion(() =>
        {
            _programsHandler.ReceivedCalls().Count().ShouldBe(1);
            _programsHandler.Received(1).Handle(Arg.Is<GetProgramsQuery>(q => q.IsMonitored == false), Arg.Any<CancellationToken>());
            _filterState.FilterMonitored.ShouldBe(MonitoredFilter.NotMonitored);
            cut.Find("select[aria-label='Monitored filter']").ParentElement!.ClassList.ShouldContain("filter-chip--active");
        });
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _activity.DisposeAsync();
    }
}
