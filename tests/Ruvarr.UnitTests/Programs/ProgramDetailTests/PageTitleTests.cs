using Bunit;

using Microsoft.AspNetCore.Components.Web;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs;
using Ruvarr.Settings;
using Ruvarr.Programs.Commands.RefreshProgram;
using Ruvarr.Programs.Queries.GetProgram;
using Ruvarr.Programs.Queries.GetProgramEpisodes;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.ProgramDetailTests;

public sealed class PageTitleTests : BunitContext
{
    private readonly Ruvarr.UnitTests.Activity.ActivityHarness _activity = new();

    private const int ProgramRuvId = 42;

    private readonly List<EpisodeSummary> _episodes = [];
    private readonly ISettingsStore _settings = Substitute.For<ISettingsStore>();
    private readonly IRequestHandler<GetProgramQuery, ProgramSummary?> _programHandler =
        Substitute.For<IRequestHandler<GetProgramQuery, ProgramSummary?>>();

    public PageTitleTests()
    {
        Services.AddSingleton(new ProgramRefreshNotifier(TimeProvider.System));
        Services.AddSingleton(_activity.Monitor);

        IDomainEventBroadcaster broadcaster = Substitute.For<IDomainEventBroadcaster>();
        broadcaster
            .Subscribe<QueueChangedEvent<ProgramRefreshQueueItemSummary>>(Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<QueueChangedEvent<ProgramRefreshQueueItemSummary>>());
        broadcaster
            .Subscribe<Ruvarr.Downloads.Events.DownloadCompletedEvent>(Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<Ruvarr.Downloads.Events.DownloadCompletedEvent>());
        broadcaster
            .Subscribe<Ruvarr.Programs.Events.EpisodeMatchedEvent>(Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<Ruvarr.Programs.Events.EpisodeMatchedEvent>());
        broadcaster
            .Subscribe<Ruvarr.Programs.Events.ProgramMatchedTvdbEvent>(Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<Ruvarr.Programs.Events.ProgramMatchedTvdbEvent>());
        broadcaster
            .Subscribe<Ruvarr.Programs.Events.ProgramMatchedTmdbEvent>(Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<Ruvarr.Programs.Events.ProgramMatchedTmdbEvent>());
        Services.AddSingleton(broadcaster);
        _settings.Current.Returns(new RuvarrSettings { RadarrBaseAddress = "http://radarr", RadarrApiKey = "key" });
        Services.AddSingleton(_settings);

        Services.AddTransient(_ => _programHandler);

        IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> episodesHandler =
            Substitute.For<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();
        episodesHandler
            .Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>())
            .Returns(_ => _episodes);
        Services.AddTransient(_ => episodesHandler);
        Services.AddTransient(_ => Substitute.For<IRequestHandler<RefreshProgramCommand>>());

        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private void GivenProgram() =>
        _programHandler
            .Handle(Arg.Any<GetProgramQuery>(), Arg.Any<CancellationToken>())
            .Returns(new ProgramSummary(
                Channel: "RÚV",
                ProgramName: "Stone-fjölskyldan",
                ProgramRuvId: ProgramRuvId,
                IsMonitored: false,
                HasMissingEpisodes: false,
                SeriesName: null,
                TvdbUrl: null,
                TvdbSeriesId: null,
                RuvUrl: new Uri("https://www.ruv.is/sjonvarp/spila/stone/42"),
                EpisodeMatchStatus: EpisodeMatchStatus.NoneMatched,
                ImageUrl: null,
                IsMovieMatch: false,
                Description: null,
                EpisodeCount: 1,
                ManualSeasons: [],
                ParsedSeasonToken: null,
                ParsedSeasonNumber: null,
                IsMovieCandidate: false,
                ForeignName: null,
                RuvRuntimeMinutes: 99,
                TmdbMovieId: null,
                TmdbTitle: null,
                TmdbYear: null,
                RadarrStatus: null));

    [Fact]
    public void ShowsProgramNameOnceLoaded()
    {
        // Arrange
        GivenProgram();
        IRenderedComponent<HeadOutlet> head = Render<HeadOutlet>();

        // Act
        Render<ProgramDetail>(parameters => parameters.Add(p => p.RuvId, ProgramRuvId));

        // Assert
        head.WaitForAssertion(() => head.Find("title").TextContent.ShouldBe("Stone-fjölskyldan · Ruvarr"));
    }

    [Fact]
    public void ShowsProgramWhileLoading()
    {
        // Arrange
        TaskCompletionSource<ProgramSummary?> pending = new();
        _programHandler
            .Handle(Arg.Any<GetProgramQuery>(), Arg.Any<CancellationToken>())
            .Returns(_ => pending.Task);
        IRenderedComponent<HeadOutlet> head = Render<HeadOutlet>();

        // Act
        Render<ProgramDetail>(parameters => parameters.Add(p => p.RuvId, ProgramRuvId));

        // Assert
        head.WaitForAssertion(() => head.Find("title").TextContent.ShouldBe("Program · Ruvarr"));
    }

    [Fact]
    public void ShowsProgramNotFoundWhenMissing()
    {
        // Arrange
        _programHandler
            .Handle(Arg.Any<GetProgramQuery>(), Arg.Any<CancellationToken>())
            .Returns((ProgramSummary?)null);
        IRenderedComponent<HeadOutlet> head = Render<HeadOutlet>();

        // Act
        Render<ProgramDetail>(parameters => parameters.Add(p => p.RuvId, ProgramRuvId));

        // Assert
        head.WaitForAssertion(() => head.Find("title").TextContent.ShouldBe("Program not found · Ruvarr"));
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _activity.DisposeAsync();
    }
}
