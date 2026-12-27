using System.Collections.Concurrent;

using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs;
using Ruvarr.Programs.Commands.MatchProgram;
using Ruvarr.Programs.Commands.RefreshProgram;
using Ruvarr.Programs.Events;
using Ruvarr.Programs.Queries.GetProgram;
using Ruvarr.Programs.Queries.GetProgramEpisodes;
using Ruvarr.Programs.Queries.SearchTvdbSeries;
using Ruvarr.Settings;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.ProgramDetailTests;

public sealed class SubscribesBeforeFirstLoad : BunitContext
{
    private readonly Ruvarr.UnitTests.Activity.ActivityHarness _activity = new();
    private readonly SubscriptionRecorder _broadcaster = new();
    private IReadOnlyCollection<Type> _subscribedWhenLoading = [];

    public SubscribesBeforeFirstLoad()
    {
        Services.AddSingleton(new ProgramRefreshNotifier(TimeProvider.System));
        Services.AddSingleton(_activity.Monitor);
        Services.AddSingleton<IDomainEventBroadcaster>(_broadcaster);
        ISettingsStore settings = Substitute.For<ISettingsStore>();
        settings.Current.Returns(RuvarrSettings.Empty);
        Services.AddSingleton(settings);

        IRequestHandler<GetProgramQuery, ProgramSummary?> programHandler =
            Substitute.For<IRequestHandler<GetProgramQuery, ProgramSummary?>>();
        programHandler.Handle(Arg.Any<GetProgramQuery>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _subscribedWhenLoading = _broadcaster.Subscribed.ToArray();
            return Task.FromResult<ProgramSummary?>(null);
        });
        IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> episodesHandler =
            Substitute.For<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();
        episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<List<EpisodeSummary>>([]));

        Services.AddTransient(_ => programHandler);
        Services.AddTransient(_ => episodesHandler);
        Services.AddTransient(_ => Substitute.For<IRequestHandler<RefreshProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<MatchProgramCommand>>());
        Services.AddTransient(_ => Substitute.For<IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>>());
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    public static TheoryData<Type> ReloadEvents =>
    [
        typeof(EpisodeMatchedEvent),
        typeof(EpisodeSonarrStatusChangedEvent),
        typeof(EpisodeNumbersChangedEvent),
        typeof(EpisodeUnmatchedEvent),
        typeof(MovieRadarrStatusChangedEvent),
        typeof(ProgramMatchedTvdbEvent),
        typeof(ProgramMatchedTmdbEvent),
    ];

    [Theory]
    [MemberData(nameof(ReloadEvents))]
    public void SubscribesToAReloadEvent_BeforeLoadingTheProgram(Type eventType)
    {
        // Act
        Render<ProgramDetail>(parameters => parameters.Add(p => p.RuvId, 42));

        // Assert
        _subscribedWhenLoading.ShouldContain(eventType);
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _activity.DisposeAsync();
    }

    private sealed class SubscriptionRecorder : IDomainEventBroadcaster
    {
        private readonly DomainEventBroadcaster _inner = new();

        public ConcurrentQueue<Type> Subscribed { get; } = new();

        public void Publish<TEvent>(TEvent @event) where TEvent : class => _inner.Publish(@event);

        public IAsyncEnumerable<TEvent> Subscribe<TEvent>(CancellationToken cancellationToken) where TEvent : class
        {
            Subscribed.Enqueue(typeof(TEvent));
            return _inner.Subscribe<TEvent>(cancellationToken);
        }
    }
}
