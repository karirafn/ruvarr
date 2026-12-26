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

using Shouldly;

namespace Ruvarr.UnitTests.LibraryCheck;

public sealed class LibraryCheckServiceTests : IAsyncDisposable
{
    private const int SonarrSeriesId = 42;

    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly IRuvStreamInspector _streamInspector = Substitute.For<IRuvStreamInspector>();
    private readonly IFfmpegService _ffmpeg = Substitute.For<IFfmpegService>();
    private readonly string _framesDirectory = FakeEdgeFrames.NewDirectory();
    private readonly LibraryCheckFrames _frames;
    private readonly IDomainEventBroadcaster _broadcaster = Substitute.For<IDomainEventBroadcaster>();
    private readonly TaskCompletionSource _sonarrAnswers = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ServiceProvider _services;
    private readonly LibraryCheckService _sut;

    public LibraryCheckServiceTests()
    {
        _frames = FakeEdgeFrames.Store(_framesDirectory);
        string databaseName = Guid.NewGuid().ToString();
        _services = new ServiceCollection()
            .AddDbContext<RuvarrDbContext>(o => o.UseInMemoryDatabase(databaseName))
            .AddSingleton(_sonarr)
            .AddSingleton(_streamInspector)
            .AddSingleton(_ffmpeg)
            .AddSingleton(_frames)
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddScoped<LibraryChecker>()
            .AddScoped<LibraryReplacer>()
            .BuildServiceProvider();
        _sut = new LibraryCheckService(
            _services.GetRequiredService<IServiceScopeFactory>(), _frames, _broadcaster, NullLogger<LibraryCheckService>.Instance);

        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>()).Returns(async call =>
        {
            await _sonarrAnswers.Task.WaitAsync(call.ArgAt<CancellationToken>(0));
            return new Result<IReadOnlyList<Series>>(new[] { SonarrSeriesBuilder.Build(id: SonarrSeriesId, tvdbId: 5000) });
        });
        _sonarr.GetEpisodesAsync(SonarrSeriesId, Arg.Any<CancellationToken>()).Returns(new[]
        {
            new SonarrEpisode(301, SonarrSeriesId, 101, 1, 1, true, true, 1001,
                new SonarrEpisodeFile(1001, "RUV", new SonarrMediaInfo("23:45", "1920x1080"))),
        });
        _sonarr.GetMediaManagementConfigAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<SonarrMediaManagementConfig>(new SonarrMediaManagementConfig("/recycle")));
        _streamInspector.ReadStreamDurationAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns(1428);
        _streamInspector.ReadStreamFormatAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .Returns(StreamFormat.FromVariant((1920, 1080), "avc1.640028"));
        _ffmpeg.MeasureEdgesWithFramesAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call => FakeEdgeFrames.Write(
            call.ArgAt<string>(1),
            new EdgeMeasurements(
            [2.0], [new Silence(1.5, 2.5)], 0.1, [5.0], [new Silence(4.0, 5.1)])));
    }

    public async ValueTask DisposeAsync()
    {
        _sonarrAnswers.TrySetResult();
        await _sut.StopAsync(CancellationToken.None);
        _sut.Dispose();
        await _services.DisposeAsync();
        FakeEdgeFrames.DeleteDirectory(_framesDirectory);
    }

    private async Task SeedAsync()
    {
        await using AsyncServiceScope scope = _services.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).WithMultipleEpisodes().Build();
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(5000).Build());
        program.TryAddEpisode("ep1", new Uri("http://ruv.test/ep1.m3u8"), "Episode 1", "", DateTime.UtcNow, TimeSpan.FromSeconds(1419));
        program.Episodes[0].Match(101, 1, 1, SonarrStatuses.NotTracked, MatchOrigin.Automatic);
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void SecondCheckWhileOneRuns_DoesNotStart()
    {
        // Arrange
        _sut.TryStart().ShouldBeTrue();
        string runId = _sut.Current.RunId;

        // Act
        bool started = _sut.TryStart();

        // Assert
        started.ShouldBeFalse();
        _sut.Current.RunId.ShouldBe(runId);
    }

    [Fact]
    public async Task FinishedCheck_KeepsItsRowsAndReportsThroughTheBroadcaster()
    {
        // Arrange
        await SeedAsync();

        // Act
        _sut.TryStart();
        _sonarrAnswers.SetResult();
        await Poll.UntilAsync(() => _sut.Current is LibraryCheckState.Finished);

        // Assert
        LibraryCheckState.Finished finished = _sut.Current.ShouldBeOfType<LibraryCheckState.Finished>();
        finished.TotalCount.ShouldBe(1);
        finished.Rows.ShouldHaveSingleItem().EpisodeRuvId.ShouldBe("ep1");
        _broadcaster.Received().Publish(Arg.Is<LibraryCheckChangedEvent>(e => e.State is LibraryCheckState.Running));
        _broadcaster.Received().Publish(Arg.Is<LibraryCheckChangedEvent>(e => e.State is LibraryCheckState.Finished));
    }

    [Fact]
    public async Task StoppedCheck_EndsAsStoppedAndANewOneCanStart()
    {
        // Arrange
        _sut.TryStart();

        // Act
        _sut.Stop();
        await Poll.UntilAsync(() => _sut.Current is LibraryCheckState.Stopped);

        // Assert
        _sut.TryStart().ShouldBeTrue();
    }

    [Fact]
    public async Task SonarrUnreachable_FailsTheCheckWithNoRows()
    {
        // Arrange
        await SeedAsync();
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Series>>(SonarrErrors.Unreachable));

        // Act
        _sut.TryStart();
        await Poll.UntilAsync(() => _sut.Current is LibraryCheckState.Failed);

        // Assert
        _sut.Current.Rows.ShouldBeEmpty();
    }

    [Fact]
    public async Task QueuedRows_AreRemovedFromTheResults()
    {
        // Arrange
        await SeedAsync();
        _sut.TryStart();
        _sonarrAnswers.SetResult();
        await Poll.UntilAsync(() => _sut.Current is LibraryCheckState.Finished);

        // Act
        LibraryReplaceOutcome outcome = await _sut.ReplaceAsync(["ep1"], TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<LibraryReplaceOutcome.Queued>().Rows.Count.ShouldBe(1);
        _sut.Current.Rows.ShouldBeEmpty();
    }

    private async Task<LibraryCheckRow> GivenAFinishedCheckAsync()
    {
        await SeedAsync();
        _sut.TryStart();
        _sonarrAnswers.TrySetResult();
        await Poll.UntilAsync(() => _sut.Current is LibraryCheckState.Finished);
        return _sut.Current.Rows.ShouldHaveSingleItem();
    }

    private bool FrameExists(LibraryCheckFrameId id) => File.Exists(_frames.PathOf(id));

    [Fact]
    public async Task FinishedCheck_KeepsThePicturesOfItsRows()
    {
        // Act
        LibraryCheckRow row = await GivenAFinishedCheckAsync();

        // Assert
        row.FrameIds.Count().ShouldBe(4);
        row.FrameIds.ShouldAllBe(id => FrameExists(id));
    }

    [Fact]
    public async Task QueuedRows_TheirPicturesAreDeleted()
    {
        // Arrange
        LibraryCheckRow row = await GivenAFinishedCheckAsync();

        // Act
        await _sut.ReplaceAsync(["ep1"], TestContext.Current.CancellationToken);

        // Assert
        row.FrameIds.ShouldNotBeEmpty();
        row.FrameIds.ShouldAllBe(id => !FrameExists(id));
    }

    [Fact]
    public async Task RowsLeftUnticked_KeepTheirPictures()
    {
        // Arrange
        LibraryCheckRow row = await GivenAFinishedCheckAsync();

        // Act
        await _sut.ReplaceAsync([], TestContext.Current.CancellationToken);

        // Assert
        row.FrameIds.ShouldAllBe(id => FrameExists(id));
    }

    [Fact]
    public async Task NewCheck_DeletesThePicturesOfTheLastOne()
    {
        // Arrange
        LibraryCheckRow row = await GivenAFinishedCheckAsync();

        // Act
        _sut.TryStart().ShouldBeTrue();

        // Assert
        row.FrameIds.ShouldNotBeEmpty();
        row.FrameIds.ShouldAllBe(id => !FrameExists(id));
    }

    [Fact]
    public async Task Startup_DeletesThePicturesLeftOnDisk()
    {
        // Arrange: frames from before a restart, whose results were kept only in memory.
        string leftOver = Path.Combine(Directory.CreateDirectory(_framesDirectory).FullName, $"{Guid.NewGuid():N}.jpg");
        await File.WriteAllTextAsync(leftOver, "picture", TestContext.Current.CancellationToken);

        // Act
        await _sut.StartAsync(TestContext.Current.CancellationToken);

        // Assert
        File.Exists(leftOver).ShouldBeFalse();
    }

    [Fact]
    public async Task FailedCheck_DeletesThePicturesOfTheRowsItDrops()
    {
        // Arrange: the first file is listed with pictures, then reading the second fails unexpectedly.
        await SeedAsync();
        await using (AsyncServiceScope scope = _services.CreateAsyncScope())
        {
            RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
            RuvProgram program = await dbContext.Set<RuvProgram>().Include(p => p.Episodes).SingleAsync(TestContext.Current.CancellationToken);
            program.TryAddEpisode("ep2", new Uri("http://ruv.test/ep2.m3u8"), "Episode 2", "", DateTime.UtcNow, TimeSpan.FromSeconds(1419));
            program.Episodes[^1].Match(102, 1, 2, SonarrStatuses.NotTracked, MatchOrigin.Automatic);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        _sonarr.GetEpisodesAsync(SonarrSeriesId, Arg.Any<CancellationToken>()).Returns(new[]
        {
            new SonarrEpisode(301, SonarrSeriesId, 101, 1, 1, true, true, 1001,
                new SonarrEpisodeFile(1001, "RUV", new SonarrMediaInfo("23:45", "1920x1080"))),
            new SonarrEpisode(302, SonarrSeriesId, 102, 1, 2, true, true, 1002,
                new SonarrEpisodeFile(1002, "RUV", new SonarrMediaInfo("23:45", "1920x1080"))),
        });
        _streamInspector.ReadStreamDurationAsync(new Uri("http://ruv.test/ep2.m3u8"), Arg.Any<CancellationToken>())
            .Returns<double?>(_ => throw new InvalidOperationException("unexpected"));

        bool? picturesExistWhenFailed = null;
        _broadcaster
            .When(b => b.Publish(Arg.Is<LibraryCheckChangedEvent>(e => e.State is LibraryCheckState.Failed)))
            .Do(_ => picturesExistWhenFailed = Directory.Exists(_framesDirectory));

        // Act
        _sut.TryStart();
        _sonarrAnswers.SetResult();
        await Poll.UntilAsync(() => _sut.Current is LibraryCheckState.Failed);

        // Assert: the pictures are gone by the time anyone can see the run failed.
        picturesExistWhenFailed.ShouldBe(false);
    }
}
