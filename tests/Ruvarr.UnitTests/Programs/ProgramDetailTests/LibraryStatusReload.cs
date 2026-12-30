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

public sealed class LibraryStatusReload : BunitContext
{
    private const int ProgramRuvId = 42;

    private readonly ActivityHarness _h = new();
    private readonly IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> _episodesHandler =
        Substitute.For<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();

    public LibraryStatusReload()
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

    public static TheoryData<string> DownloadEvents => ["started", "completed", "failed", "retry-scheduled", "dismissed"];

    [Theory]
    [MemberData(nameof(DownloadEvents))]
    public async Task ReloadsTheEpisodes_WhenADownloadOfThisProgramChanges(string kind)
    {
        // Arrange
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>()).Returns(
            Episodes(new LibraryStatusView(LibraryStatus.Missing)), Episodes(new LibraryStatusView(LibraryStatus.Pending)));
        IRenderedComponent<ProgramDetail> cut = await RenderAsync("Missing");

        // Act
        Publish(kind, ItemOf(ProgramRuvId));

        // Assert
        await cut.WaitForAssertionAsync(() => StatusTitle(cut).ShouldBe("Pending"));
    }

    [Fact]
    public async Task IgnoresADownloadOfAnotherProgram()
    {
        // Arrange
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>()).Returns(
            Episodes(new LibraryStatusView(LibraryStatus.Missing)), Episodes(new LibraryStatusView(LibraryStatus.Pending)));
        IRenderedComponent<ProgramDetail> cut = await RenderAsync("Missing");

        // Act
        Publish("started", ItemOf(programRuvId: 7));
        await Task.Delay(ReloadThrottle.Window * 3, Xunit.TestContext.Current.CancellationToken);

        // Assert
        StatusTitle(cut).ShouldBe("Missing");
    }

    [Fact]
    public async Task ShowsTheWholePercentOfARunningDownload_FromActivityMonitor()
    {
        // Arrange
        DownloadQueueItem item = ItemOf(ProgramRuvId);
        _h.StartDownload(item, streamSeconds: 100);
        _h.Downloads.ReportProgress(new FfmpegProgressData(420, TimeSpan.FromSeconds(42)));
        _h.Monitor.OnDownloadProgress();
        _h.Time.Advance(ActivityMonitor.VisibleAfter);
        await ActivityHarness.WaitForAsync(() => _h.Monitor.Current.Download as DownloadRunning);
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>())
            .Returns(Episodes(new LibraryStatusView(LibraryStatus.Downloading)));

        // Act
        IRenderedComponent<ProgramDetail> cut = await RenderAsync("Downloading 42%");

        // Assert
        StatusTitle(cut).ShouldBe("Downloading 42%");
    }

    [Fact]
    public async Task ShowsFinishingUp_FromActivityMonitor_OnceTheFileHasArrived()
    {
        // Arrange
        _h.StartDownload(ItemOf(ProgramRuvId), streamSeconds: 100);
        _h.FinishDownload();
        _h.Time.Advance(ActivityMonitor.VisibleAfter);
        await ActivityHarness.WaitForAsync(() => _h.Monitor.Current.Download as DownloadFinishing);
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>())
            .Returns(Episodes(new LibraryStatusView(LibraryStatus.Downloading)));

        // Act
        IRenderedComponent<ProgramDetail> cut = await RenderAsync("Finishing up");

        // Assert
        StatusTitle(cut).ShouldBe("Finishing up");
    }

    private async Task<IRenderedComponent<ProgramDetail>> RenderAsync(string expectedTitle)
    {
        IRenderedComponent<ProgramDetail> cut = Render<ProgramDetail>(parameters => parameters.Add(p => p.RuvId, ProgramRuvId));
        await cut.WaitForAssertionAsync(() => StatusTitle(cut).ShouldBe(expectedTitle));
        return cut;
    }

    private static string? StatusTitle(IRenderedComponent<ProgramDetail> cut) =>
        cut.Find(".episodes-table tbody tr .library-status").GetAttribute("title");

    private void Publish(string kind, DownloadQueueItem item)
    {
        switch (kind)
        {
            case "started": _h.Broadcaster.Publish(new DownloadStartedEvent(item)); break;
            case "completed": _h.Broadcaster.Publish(new DownloadCompletedEvent(item)); break;
            case "failed": _h.Broadcaster.Publish(new DownloadFailedEvent(item)); break;
            case "retry-scheduled": _h.Broadcaster.Publish(new DownloadRetryScheduledEvent(item)); break;
            case "dismissed": _h.Broadcaster.Publish(new DownloadDismissedEvent(item, item.Kind)); break;
            default: throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    private static DownloadQueueItem ItemOf(int programRuvId) => new DownloadQueueItemBuilder()
        .WithEpisode(new RuvEpisodeBuilder().WithProgram(new RuvProgramBuilder().WithRuvId(programRuvId).Build()).Build())
        .Build();

    private static Task<List<EpisodeSummary>> Episodes(LibraryStatusView status) => Task.FromResult<List<EpisodeSummary>>(
    [
        new EpisodeSummary("Þáttur", "ep1", "", [], new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), null, TimeSpan.FromMinutes(30), null, status),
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
        await _h.DisposeAsync();
    }
}
