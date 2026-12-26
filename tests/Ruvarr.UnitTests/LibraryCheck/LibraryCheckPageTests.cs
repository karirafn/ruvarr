using AngleSharp.Dom;

using Bunit;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Ruvarr.Abstractions;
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
    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly IRuvStreamInspector _streamInspector = Substitute.For<IRuvStreamInspector>();
    private readonly IFfmpegService _ffmpeg = Substitute.For<IFfmpegService>();
    private readonly string _framesDirectory = FakeEdgeFrames.NewDirectory();
    private readonly LibraryCheckFrames _frames;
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
        GivenRecycleBin("/recycle");
        _streamInspector.ReadStreamDurationAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns(1428);
        _streamInspector.ReadStreamFormatAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .Returns(StreamFormat.FromVariant((1920, 1080), "avc1.640028"));
        _ffmpeg.MeasureEdgesWithFramesAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call => FakeEdgeFrames.Write(
            call.ArgAt<string>(1),
            new EdgeMeasurements(
            [2.0], [new Silence(1.5, 2.5)], 0.1, [], [])));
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

    private void GivenRecycleBin(string? folder) =>
        _sonarr.GetMediaManagementConfigAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<SonarrMediaManagementConfig>(new SonarrMediaManagementConfig(folder)));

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
            program.TryAddEpisode($"ep{tvdbId}", new Uri($"http://ruv.test/{tvdbId}.m3u8"), title, "", DateTime.UtcNow, TimeSpan.FromSeconds(1419));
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
            rows[0].TextContent.ShouldContain("Start: 2.0 s removed");
            rows[0].TextContent.ShouldContain("End unchanged");
            Confirm(cut).TextContent.ShouldBe("Replace 3 episodes");
            Confirm(cut).HasAttribute("disabled").ShouldBeFalse();
        });
    }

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
    public async Task RecycleBinOff_DisablesTheConfirmButtonAndSaysWhy()
    {
        // Arrange
        await GivenAFinishedCheckAsync();
        GivenRecycleBin("");

        // Act
        IRenderedComponent<LibraryCheckPage> cut = Render<LibraryCheckPage>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            Confirm(cut).HasAttribute("disabled").ShouldBeTrue();
            cut.Find(".library-check__warn").TextContent.ShouldContain("Turn on Sonarr's recycle bin first.");
        });
    }

    [Fact]
    public async Task RecycleBinUnreadable_DisablesTheConfirmButtonAndSaysWhy()
    {
        // Arrange
        await GivenAFinishedCheckAsync();
        _sonarr.GetMediaManagementConfigAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<SonarrMediaManagementConfig>(SonarrErrors.Unreachable));

        // Act
        IRenderedComponent<LibraryCheckPage> cut = Render<LibraryCheckPage>();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            Confirm(cut).HasAttribute("disabled").ShouldBeTrue();
            cut.Find(".library-check__warn").TextContent.ShouldContain("Can't read Sonarr's recycle bin setting.");
        });
    }

    [Fact]
    public async Task RecycleBinTurnedOffBeforeConfirming_QueuesNothingAndSaysWhy()
    {
        // Arrange
        await GivenAFinishedCheckAsync();
        IRenderedComponent<LibraryCheckPage> cut = Render<LibraryCheckPage>();
        await cut.WaitForAssertionAsync(() => Confirm(cut).HasAttribute("disabled").ShouldBeFalse());
        GivenRecycleBin(null);

        // Act
        await Confirm(cut).ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        // Assert
        cut.Find(".library-check__warn").TextContent.ShouldContain("Turn on Sonarr's recycle bin first.");
        _checks.Current.Rows.Count.ShouldBe(3);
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
}
