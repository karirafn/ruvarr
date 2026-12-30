using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Activity;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs;
using Ruvarr.Programs.Commands.RefreshProgram;
using Ruvarr.Programs.Queries.GetProgram;
using Ruvarr.Programs.Queries.GetProgramEpisodes;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;
using Ruvarr.UnitTests.Activity;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.ProgramDetailTests;

public sealed class EpisodeStripReload : BunitContext
{
    private const int ProgramRuvId = 42;

    private readonly ActivityHarness _h = new();
    private readonly IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> _episodesHandler =
        Substitute.For<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();

    public EpisodeStripReload()
    {
        Services.AddSingleton(new ProgramRefreshNotifier(TimeProvider.System));
        Services.AddSingleton(_h.Monitor);
        Services.AddSingleton<IDomainEventBroadcaster>(_h.Broadcaster);
        ISettingsStore settings = Substitute.For<ISettingsStore>();
        settings.Current.Returns(RuvarrSettings.Empty);
        Services.AddSingleton(settings);

        IRequestHandler<GetProgramQuery, ProgramSummary?> programHandler = Substitute.For<IRequestHandler<GetProgramQuery, ProgramSummary?>>();
        programHandler.Handle(Arg.Any<GetProgramQuery>(), Arg.Any<CancellationToken>()).Returns(Program());
        Services.AddTransient(_ => programHandler);
        Services.AddTransient(_ => _episodesHandler);
        Services.AddTransient(_ => Substitute.For<IRequestHandler<RefreshProgramCommand>>());
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public async Task ShowsTheCountAndStripInTheHeader()
    {
        // Arrange
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>())
            .Returns(Episodes(LibraryStatus.Missing));

        // Act
        IRenderedComponent<ProgramDetail> cut = Render<ProgramDetail>(parameters => parameters.Add(p => p.RuvId, ProgramRuvId));

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find(".program-header .episode-strip__count").TextContent.ShouldBe("2 of 3 episodes"));
        cut.FindAll(".program-header .episode-strip__bar .episode-strip__segment").Count.ShouldBe(3);
    }

    [Fact]
    public async Task FollowsTheEpisodeReload_WhenADownloadOfThisProgramChanges()
    {
        // Arrange
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>())
            .Returns(Episodes(LibraryStatus.Missing), Episodes(LibraryStatus.InLibraryViaRuvarr));
        IRenderedComponent<ProgramDetail> cut = Render<ProgramDetail>(parameters => parameters.Add(p => p.RuvId, ProgramRuvId));
        await cut.WaitForAssertionAsync(() => Totals(cut).ShouldBe("2 missing · 1 not on RÚV"));

        // Act
        _h.Broadcaster.Publish(new DownloadCompletedEvent(ItemOf(ProgramRuvId)));

        // Assert
        await cut.WaitForAssertionAsync(() => Totals(cut).ShouldBe("2 in library · 1 not on RÚV"));
    }

    [Fact]
    public async Task FillsTheDownloadingSegment_FromActivityMonitor()
    {
        // Arrange
        DownloadQueueItem item = ItemOf(ProgramRuvId);
        _h.StartDownload(item, streamSeconds: 100);
        _h.Downloads.ReportProgress(new FfmpegProgressData(420, TimeSpan.FromSeconds(42)));
        _h.Monitor.OnDownloadProgress();
        _h.Time.Advance(ActivityMonitor.VisibleAfter);
        await ActivityHarness.WaitForAsync(() => _h.Monitor.Current.Download as DownloadRunning);
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>())
            .Returns(Episodes(LibraryStatus.Downloading));

        // Act
        IRenderedComponent<ProgramDetail> cut = Render<ProgramDetail>(parameters => parameters.Add(p => p.RuvId, ProgramRuvId));

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.Find(".episode-strip__bar .episode-strip__segment--downloading").GetAttribute("style").ShouldBe("--fill: 42%;"));
    }

    private static string Totals(IRenderedComponent<ProgramDetail> cut) =>
        cut.Find(".episode-strip__totals").TextContent.Trim();

    private static DownloadQueueItem ItemOf(int programRuvId) => new DownloadQueueItemBuilder()
        .WithEpisode(new RuvEpisodeBuilder().WithProgram(new RuvProgramBuilder().WithRuvId(programRuvId).Build()).Build())
        .Build();

    private static Task<List<EpisodeSummary>> Episodes(LibraryStatus status) => Task.FromResult<List<EpisodeSummary>>(
    [
        Episode(1, status),
        Episode(3, status),
    ]);

    private static EpisodeSummary Episode(int number, LibraryStatus status) => new(
        $"Þáttur {number} af 3", $"ep{number}", "", [], new DateTime(2026, 1, number, 0, 0, 0, DateTimeKind.Utc), null, TimeSpan.FromMinutes(7), null,
        new LibraryStatusView(status), RuvEpisodeNumber: number);

    private static ProgramSummary Program() => new(
        Channel: "RÚV",
        ProgramName: "Refurinn Pablo",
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
        EpisodeCount: 2,
        ManualSeasons: [],
        ParsedSeasonToken: null,
        ParsedSeasonNumber: null,
        IsMovieCandidate: false,
        ForeignName: null,
        RuvRuntimeMinutes: null,
        TmdbMovieId: null,
        StatedSeasonLength: 3);

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _h.DisposeAsync();
    }
}
