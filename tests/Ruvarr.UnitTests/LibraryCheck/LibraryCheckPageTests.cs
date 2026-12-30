using AngleSharp.Dom;

using Bunit;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.LibraryCheck;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;
using Ruvarr.UnitTests.Activity;

using Shouldly;

namespace Ruvarr.UnitTests.LibraryCheck;

public sealed class LibraryCheckPageTests : BunitContext
{
    private const int EnglishProgramId = 3;

    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly IRuvStreamInspector _streamInspector = Substitute.For<IRuvStreamInspector>();
    private readonly IFfmpegService _ffmpeg = Substitute.For<IFfmpegService>();
    private readonly string _framesDirectory = FakeEdgeFrames.NewDirectory();
    private readonly LibraryCheckFrames _frames;

    // A 2 s start cut and no end cut.
    private EdgeMeasurements _measurements = new([2.0], [new Silence(1.5, 2.5)], 0.1, [], []);
    private readonly ActivityHarness _h = new();
    private readonly ServiceProvider _backend;
    private readonly LibraryCheckService _checks;

    public LibraryCheckPageTests()
    {
        _frames = FakeEdgeFrames.Store(_framesDirectory);
        string databaseName = Guid.NewGuid().ToString();
        _backend = new ServiceCollection()
            .AddDbContext<RuvarrDbContext>(o => o.UseInMemoryDatabase(databaseName))
            .AddSingleton(_sonarr)
            .AddSingleton(_streamInspector)
            .AddSingleton(_ffmpeg)
            .AddSingleton(_frames)
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddScoped<LibraryChecker>()
            .AddScoped<LibraryReplacer>()
            .BuildServiceProvider();
        _checks = new LibraryCheckService(
            _backend.GetRequiredService<IServiceScopeFactory>(), _frames, _h.Broadcaster, NullLogger<LibraryCheckService>.Instance);

        Services.AddSingleton(_checks);
        Services.AddSingleton(_h.Monitor);
        Services.AddSingleton<IDomainEventBroadcaster>(_h.Broadcaster);
        Services.AddSingleton(_sonarr);

        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>()).Returns(new[]
        {
            SonarrSeriesBuilder.Build(id: 41, tvdbId: 5001),
            SonarrSeriesBuilder.Build(id: 42, tvdbId: 5002),
        });
        _sonarr.GetEpisodesAsync(41, Arg.Any<CancellationToken>()).Returns(new[] { InSonarr(41, 101, 1), InSonarr(41, 102, 2) });
        _sonarr.GetEpisodesAsync(42, Arg.Any<CancellationToken>()).Returns(new[] { InSonarr(42, 201, 1) });
        _streamInspector.ReadStreamDurationAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns(1428);
        _streamInspector.ReadStreamFormatAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .Returns(StreamFormat.FromVariant((1920, 1080), "avc1.640028"));
        _ffmpeg.MeasureEdgesWithFramesAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call => FakeEdgeFrames.Write(
            call.ArgAt<string>(1),
            _measurements));
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _checks.StopAsync(CancellationToken.None);
        _checks.Dispose();
        await _backend.DisposeAsync();
        FakeEdgeFrames.DeleteDirectory(_framesDirectory);
        await _h.DisposeAsync();
    }

    private static SonarrEpisode InSonarr(int seriesId, int tvdbId, int number) => new(
        300 + tvdbId, seriesId, tvdbId, 1, number, true, true, 1000 + tvdbId,
        new SonarrEpisodeFile(1000 + tvdbId, "RUV", new SonarrMediaInfo("23:45", "1920x1080")));

    // Two episodes of Eplabær and one of Töfratú, each with a 2 s start cut.
    private async Task GivenAFinishedCheckAsync()
    {
        await using (AsyncServiceScope scope = _backend.CreateAsyncScope())
        {
            RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
            dbContext.Set<RuvProgram>().Add(Program(1, "Eplabær", 5001, (101, "Skrímslið"), (102, "Galdurinn")));
            dbContext.Set<RuvProgram>().Add(Program(2, "Töfratú", 5002, (201, "Jólakósý")));
            await dbContext.SaveChangesAsync(Xunit.TestContext.Current.CancellationToken);
        }

        _checks.TryStart();
        await Poll.UntilAsync(() => _checks.Current is LibraryCheckState.Finished);
    }

    private static RuvProgram Program(int ruvId, string name, int tvdbSeriesId, params (int TvdbId, string Title)[] episodes)
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(ruvId).WithName(name).WithMultipleEpisodes().Build();
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(tvdbSeriesId).Build());
        foreach ((int tvdbId, string title) in episodes)
        {
            program.TryAddEpisode($"ep{(ruvId == EnglishProgramId ? "-english" : "")}{tvdbId}", new Uri($"http://ruv.test/{tvdbId}.m3u8"), title, "", DateTime.UtcNow, TimeSpan.FromSeconds(1419));
            program.Episodes[^1].Match(tvdbId, 1, tvdbId % 100, SonarrStatuses.NotTracked, MatchOrigin.Automatic);
        }

        return program;
    }

    private static IElement Confirm(IRenderedComponent<LibraryCheckPage> cut) => cut.Find(".library-check__confirm");

    [Fact]
    public void BeforeAnyCheck_OffersToStartOne()
    {
        // Act
        IRenderedComponent<LibraryCheckPage> cut = Render<LibraryCheckPage>();

        // Assert
        cut.Find(".library-check__start").TextContent.ShouldBe("Check library");
        cut.Find("a.library-check__back").GetAttribute("href").ShouldBe("/downloads");
        cut.Find(".library-check__intro").TextContent.ShouldBe(
            "Compare the episodes in Sonarr with RÚV's streams to find files with extra seconds from the program before or after, with picture missing after earlier trimming, or with English subtitles burned into the picture. Nothing is replaced until you confirm.");
    }

    [Fact]
    public async Task FinishedCheck_GroupsTickedRowsByShowWithCutsAndEndDates()
    {
        // Arrange
        await GivenAFinishedCheckAsync();

        // Act
        IRenderedComponent<LibraryCheckPage> cut = Render<LibraryCheckPage>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.FindAll(".library-check__show-name").Select(e => e.TextContent).ShouldBe(["Eplabær", "Töfratú"]);
            IReadOnlyList<IElement> rows = cut.FindAll(".library-check__row");
            rows.Count.ShouldBe(3);
            rows.ShouldAllBe(r => r.QuerySelector("input")!.HasAttribute("checked"));
            rows[0].QuerySelector("b")!.TextContent.ShouldBe("S01E01");
            rows[0].TextContent.ShouldContain("Skrímslið");
            rows[0].TextContent.ShouldContain("No end date on RÚV");
            rows[0].TextContent.ShouldContain("2.0 s removed");
            rows[0].TextContent.ShouldContain("End unchanged");
            Confirm(cut).TextContent.ShouldBe("Replace 3 episodes");
            Confirm(cut).HasAttribute("disabled").ShouldBeFalse();
        });
    }

    [Fact]
    public async Task FileWithEnglishSubtitles_IsShownUnderThePlainProgramWithItsNoteAndUnchangedEnds()
    {
        // Arrange
        _measurements = new([], [], 0.1, [], []);
        await using (AsyncServiceScope scope = _backend.CreateAsyncScope())
        {
            RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
            RuvProgram english = Program(EnglishProgramId, "Töfratú (with English subtitles)", 5002, (201, "Christmas"));
            dbContext.Set<RuvProgram>().Add(english);
            dbContext.Set<DownloadQueueItem>().Add(new DownloadQueueItemBuilder().WithEpisode(english.Episodes[0]).Downloaded().Build());
            await dbContext.SaveChangesAsync(Xunit.TestContext.Current.CancellationToken);
        }

        await GivenAFinishedCheckAsync();

        // Act
        IRenderedComponent<LibraryCheckPage> cut = Render<LibraryCheckPage>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.Find(".library-check__show-name").TextContent.ShouldBe("Töfratú");
            IElement row = cut.FindAll(".library-check__row").ShouldHaveSingleItem();
            row.QuerySelector(".library-check__text p")!.TextContent.ShouldBe("No end date on RÚV. Replaces English subtitles");
            row.QuerySelectorAll(".library-check__none").Select(e => e.TextContent).ShouldBe(["Start unchanged", "End unchanged"]);
        });
    }

    [Fact]
    public void NothingFoundText_NamesEveryReason() =>
        LibraryCheckPage.NothingFoundText(12).ShouldBe(
            "No extra seconds, missing picture or replaceable English subtitles found in the 12 episodes RÚV still has.");

    [Fact]
    public async Task UntickingAShow_UnticksItsEpisodes()
    {
        // Arrange
        await GivenAFinishedCheckAsync();
        IRenderedComponent<LibraryCheckPage> cut = Render<LibraryCheckPage>();
        await cut.WaitForAssertionAsync(() => cut.FindAll(".library-check__row").Count.ShouldBe(3));

        // Act
        await cut.Find(".library-check__summary input").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = false });

        // Assert
        cut.FindAll(".library-check__row--off").Count.ShouldBe(2);
        Confirm(cut).TextContent.ShouldBe("Replace 1 episode");
    }

    [Fact]
    public async Task NothingTicked_DisablesTheConfirmButton()
    {
        // Arrange
        await GivenAFinishedCheckAsync();
        IRenderedComponent<LibraryCheckPage> cut = Render<LibraryCheckPage>();
        await cut.WaitForAssertionAsync(() => cut.FindAll(".library-check__row").Count.ShouldBe(3));

        // Act
        for (int i = 0; i < 2; i++)
        {
            await cut.FindAll(".library-check__summary input")[i].ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = false });
        }

        // Assert
        Confirm(cut).HasAttribute("disabled").ShouldBeTrue();
    }

    [Fact]
    public async Task Confirming_QueuesTheTickedEpisodesAndSaysHowMany()
    {
        // Arrange
        await GivenAFinishedCheckAsync();
        IRenderedComponent<LibraryCheckPage> cut = Render<LibraryCheckPage>();
        await cut.WaitForAssertionAsync(() => Confirm(cut).HasAttribute("disabled").ShouldBeFalse());

        // Act
        await Confirm(cut).ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        // Assert
        cut.Find(".library-check__outcome").TextContent.ShouldBe("Queued 3 episodes.");
        _checks.Current.Rows.ShouldBeEmpty();
    }

    [Fact]
    public async Task Confirming_ExplainsWhatSonarrDoesWithTheOldFilesAndShowsNoWarning()
    {
        // Arrange
        await GivenAFinishedCheckAsync();

        // Act
        IRenderedComponent<LibraryCheckPage> cut = Render<LibraryCheckPage>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            Confirm(cut).HasAttribute("disabled").ShouldBeFalse();
            cut.Find(".library-check__confirm-row p").TextContent.ShouldBe(
                "3 of 3 selected. Each one is downloaded again, trimmed and imported by Sonarr. Sonarr deletes the old files, or moves them to its recycle bin if one is set.");
            cut.FindAll("[role=alert]").ShouldBeEmpty();
        });
    }

    [Theory]
    [InlineData(1, 0, 0, "Queued 1 episode.")]
    [InlineData(0, 0, 3, "Queued 0 episodes. 3 skipped because Sonarr couldn't be reached.")]
    [InlineData(0, 2, 0, "Queued 0 episodes. 2 skipped because the file or its downloads changed. Check again to see them.")]
    [InlineData(1, 2, 3, "Queued 1 episode. 2 skipped because the file or its downloads changed. Check again to see them. 3 skipped because Sonarr couldn't be reached.")]
    public void OutcomeText_NamesEachKindOfSkip(int queued, int changed, int unreadable, string expected)
    {
        // Arrange
        LibraryCheckRow row = new("ep1", 1, "Eplabær", "S01E01", "Episode 1", 2.0, 3.0, LibraryCheckReason.Leftovers, null, 42, [301], EpisodeFileId: 1001, LibrarySeconds: 1425);
        List<LibraryCheckRow> rows = [.. Enumerable.Repeat(row, queued)];

        // Act
        string text = LibraryCheckPage.OutcomeText(new LibraryReplaceOutcome(rows, changed, unreadable));

        // Assert
        text.ShouldBe(expected);
    }

    [Fact]
    public async Task StartCut_ShowsTheRemovedPictureGreyThenTheKeptOne()
    {
        // Arrange
        await GivenAFinishedCheckAsync();
        LibraryCheckRow row = _checks.Current.Rows.Single(r => r.EpisodeRuvId == "ep101");

        // Act
        IRenderedComponent<LibraryCheckPage> cut = Render<LibraryCheckPage>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IReadOnlyList<IElement> figures = cut.FindAll(".library-check__row")[0].QuerySelectorAll("figure").ToList();
            figures.Select(f => f.ClassList.Contains("library-check__frame--gone")).ShouldBe([true, false]);
            figures.Select(f => f.QuerySelector("figcaption")!.TextContent).ShouldBe(["2.0 s removed", "New start"]);
            figures.Select(f => f.QuerySelector("img")!.GetAttribute("src")).ShouldBe([
                $"/library-check/frames/{row.StartFrames!.Removed}",
                $"/library-check/frames/{row.StartFrames.Kept}",
            ]);
            figures.Select(f => f.QuerySelector("img")!.GetAttribute("alt")).ShouldBe([
                "Eplabær S01E01: picture before the start cut, removed",
                "Eplabær S01E01: picture after the start cut, kept",
            ]);
        });
    }

    [Fact]
    public async Task EndCut_ShowsTheKeptPictureThenTheRemovedOne()
    {
        // Arrange: a 3 s end cut as well.
        _measurements = _measurements with { EndSceneCuts = [5.0], EndSilences = [new Silence(4.0, 5.1)] };
        await GivenAFinishedCheckAsync();

        // Act
        IRenderedComponent<LibraryCheckPage> cut = Render<LibraryCheckPage>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement endPair = cut.FindAll(".library-check__row")[0].QuerySelectorAll(".library-check__pair")[1];
            endPair.QuerySelectorAll("figcaption").Select(c => c.TextContent).ShouldBe(["New end", "3.0 s removed"]);
            endPair.QuerySelectorAll("figure").Select(f => f.ClassList.Contains("library-check__frame--gone")).ShouldBe([false, true]);
            endPair.QuerySelectorAll("img").Select(i => i.GetAttribute("alt")).ShouldBe([
                "Eplabær S01E01: picture before the end cut, kept",
                "Eplabær S01E01: picture after the end cut, removed",
            ]);
            cut.FindAll(".library-check__none").ShouldBeEmpty();
        });
    }

    [Fact]
    public async Task EndWithoutACut_SaysItIsUnchangedInsteadOfPictures()
    {
        // Arrange
        await GivenAFinishedCheckAsync();

        // Act
        IRenderedComponent<LibraryCheckPage> cut = Render<LibraryCheckPage>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement row = cut.FindAll(".library-check__row")[0];
            row.QuerySelectorAll(".library-check__pair").Length.ShouldBe(1);
            row.QuerySelector(".library-check__none")!.TextContent.ShouldBe("End unchanged");
        });
    }

    [Fact]
    public async Task PictureThatCouldNotBeRead_ShowsTheCutLengthWithoutIt()
    {
        // Arrange
        _ffmpeg.MeasureEdgesWithFramesAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => new EdgeFrames(_measurements, WindowFrames.None, WindowFrames.None));
        await GivenAFinishedCheckAsync();

        // Act
        IRenderedComponent<LibraryCheckPage> cut = Render<LibraryCheckPage>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            IElement row = cut.FindAll(".library-check__row")[0];
            row.QuerySelectorAll("img").ShouldBeEmpty();
            row.QuerySelectorAll("figcaption").Select(c => c.TextContent).ShouldBe(["2.0 s removed", "New start"]);
        });
    }
}
