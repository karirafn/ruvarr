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

public sealed class SubscribesBeforeFirstLoad : BunitContext
{
    private readonly Ruvarr.UnitTests.Activity.ActivityHarness _activity = new();
    [Fact]
    public async Task SubscribesToEveryReloadEvent_BeforeTheFirstQuery()
    {
        // Arrange
        List<string> order = [];
        IDomainEventBroadcaster broadcaster = Substitute.For<IDomainEventBroadcaster>();
        broadcaster.Subscribe<ProgramMatchedTvdbEvent>(Arg.Any<CancellationToken>())
            .Returns(_ => Record<ProgramMatchedTvdbEvent>(order, "subscribe"));
        broadcaster.Subscribe<ProgramMatchedTmdbEvent>(Arg.Any<CancellationToken>())
            .Returns(_ => Record<ProgramMatchedTmdbEvent>(order, "subscribe"));
        broadcaster.Subscribe<ProgramUnmatchedEvent>(Arg.Any<CancellationToken>())
            .Returns(_ => Record<ProgramUnmatchedEvent>(order, "subscribe"));
        broadcaster.Subscribe<EpisodeMatchedEvent>(Arg.Any<CancellationToken>())
            .Returns(_ => Record<EpisodeMatchedEvent>(order, "subscribe"));
        broadcaster.Subscribe<EpisodeUnmatchedEvent>(Arg.Any<CancellationToken>())
            .Returns(_ => Record<EpisodeUnmatchedEvent>(order, "subscribe"));
        broadcaster.Subscribe<ProgramMonitoredStatusChangedEvent>(Arg.Any<CancellationToken>())
            .Returns(_ => Record<ProgramMonitoredStatusChangedEvent>(order, "subscribe"));
        broadcaster.Subscribe<ProgramMissingEpisodesChangedEvent>(Arg.Any<CancellationToken>())
            .Returns(_ => Record<ProgramMissingEpisodesChangedEvent>(order, "subscribe"));

        IStreamingRequestHandler<GetProgramsQuery, ProgramSummary> handler =
            Substitute.For<IStreamingRequestHandler<GetProgramsQuery, ProgramSummary>>();
        handler.Handle(Arg.Any<GetProgramsQuery>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                lock (order)
                {
                    order.Add("query");
                }

                return AsyncEnumerable.Empty<ProgramSummary>();
            });

        Services.AddSingleton(new ProgramRefreshNotifier(TimeProvider.System));
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(_activity.Monitor);
        Services.AddSingleton(broadcaster);
        Services.AddSingleton(new ProgramsFilterState());
        Services.AddTransient(_ => handler);
        Services.AddTransient(_ => Substitute.For<IRequestHandler<RefreshProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<MatchProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>());
        JSInterop.Mode = JSRuntimeMode.Loose;

        // Act
        Render<ProgramsPage>();
        await Poll.UntilAsync(() => { lock (order) { return order.Contains("query"); } });

        // Assert
        order.IndexOf("query").ShouldBe(7);
        order.Count(x => x == "subscribe").ShouldBe(7);
    }

    private static IAsyncEnumerable<TEvent> Record<TEvent>(List<string> order, string entry) where TEvent : class
    {
        lock (order)
        {
            order.Add(entry);
        }

        return AsyncEnumerable.Empty<TEvent>();
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _activity.DisposeAsync();
    }
}
