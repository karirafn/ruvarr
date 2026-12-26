using Bunit;

using Microsoft.AspNetCore.Components;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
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

public sealed class EpisodeFilterStateLifetime : BunitContext
{
    private const int ProgramRuvId = 42;

    private readonly ActivityHarness _h = new();
    private readonly IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>> _episodesHandler =
        Substitute.For<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>>();

    public EpisodeFilterStateLifetime()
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
    public async Task SortAndSearchSurviveALiveReload()
    {
        // Arrange
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>())
            .Returns(Episodes(LibraryStatus.Missing), Episodes(LibraryStatus.Pending));
        IRenderedComponent<ProgramDetail> cut = await RenderAsync();
        ClickTitleHeader(cut);
        ClickTitleHeader(cut);
        await cut.Find("input.filter-search").InputAsync(new ChangeEventArgs { Value = "Þáttur 1" });

        // Act
        _h.Broadcaster.Publish(new DownloadStartedEvent(ItemOfThisProgram()));

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.Find("tbody tr .library-status").GetAttribute("title").ShouldBe("Pending"));
        cut.Find("input.filter-search").GetAttribute("value").ShouldBe("Þáttur 1");
        cut.Find("thead th[aria-sort]").GetAttribute("aria-sort").ShouldBe("descending");
        Titles(cut).ShouldBe(["Þáttur 12", "Þáttur 11", "Þáttur 10", "Þáttur 1"]);
    }

    [Fact]
    public async Task ANewProgramPageStartsWithNoSortSearchOrFilter()
    {
        // Arrange
        _episodesHandler.Handle(Arg.Any<GetProgramEpisodesQuery>(), Arg.Any<CancellationToken>())
            .Returns(_ => Episodes(LibraryStatus.Missing));
        IRenderedComponent<ProgramDetail> left = await RenderAsync();
        ClickTitleHeader(left);
        await left.Find("input.filter-search").InputAsync(new ChangeEventArgs { Value = "Þáttur 1" });
        await DisposeComponentsAsync();

        // Act
        IRenderedComponent<ProgramDetail> reopened = await RenderAsync();

        // Assert
        reopened.Find("input.filter-search").GetAttribute("value").ShouldBeNullOrEmpty();
        reopened.FindAll("thead th[aria-sort]").ShouldBeEmpty();
        Titles(reopened).Length.ShouldBe(12);
    }

    private async Task<IRenderedComponent<ProgramDetail>> RenderAsync()
    {
        IRenderedComponent<ProgramDetail> cut = Render<ProgramDetail>(parameters => parameters.Add(p => p.RuvId, ProgramRuvId));
        await cut.WaitForAssertionAsync(() => cut.FindAll(".episodes-table tbody tr").Count.ShouldBe(12));
        return cut;
    }

    private static void ClickTitleHeader(IRenderedComponent<ProgramDetail> cut) =>
        cut.FindAll("thead th button.list-sort").Single(b => b.TextContent.Trim().StartsWith("Title", StringComparison.Ordinal)).Click();

    private static string[] Titles(IRenderedComponent<ProgramDetail> cut) =>
        [.. cut.FindAll("tbody tr td.col-title").Select(td => td.TextContent.Trim())];

    private static DownloadQueueItem ItemOfThisProgram() => new DownloadQueueItemBuilder()
        .WithEpisode(new RuvEpisodeBuilder().WithProgram(new RuvProgramBuilder().WithRuvId(ProgramRuvId).Build()).Build())
        .Build();

    private static Task<List<EpisodeSummary>> Episodes(LibraryStatus status) => Task.FromResult<List<EpisodeSummary>>(
    [
        .. Enumerable.Range(1, 12).Select(i => new EpisodeSummary(
            $"Þáttur {i}", $"ep{i}", "", [], new DateTime(2026, 1, i, 0, 0, 0, DateTimeKind.Utc), null, TimeSpan.FromMinutes(30), null,
            new LibraryStatusView(status))),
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
