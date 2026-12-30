using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

using Ruvarr.Abstractions;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.LibraryCheck;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.LibraryCheck;

public sealed class LibraryCheckerTests : IDisposable
{
    private const int TvdbSeriesId = 5000;
    private const int SonarrSeriesId = 42;

    // Listed 1719 s and streamed 1728 s; a library file of 23:45 (1425 s) is compared against a 1419 s listing below.
    private static readonly TimeSpan Listed = TimeSpan.FromSeconds(1419);
    private const double StreamSeconds = 1428;
    private const string LeftoverRunTime = "23:45";

    private static readonly EdgeMeasurements Leftovers = new(
        StartSceneCuts: [2.0],
        StartSilences: [new Silence(1.5, 2.5)],
        StartMotion: 0.1,
        EndSceneCuts: [5.0],
        EndSilences: [new Silence(4.0, 5.1)]);

    private readonly ISonarrClient _sonarr = Substitute.For<ISonarrClient>();
    private readonly IRuvStreamInspector _streamInspector = Substitute.For<IRuvStreamInspector>();
    private readonly IFfmpegService _ffmpeg = Substitute.For<IFfmpegService>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly string _databaseName = Guid.NewGuid().ToString();
    private readonly string _framesDirectory = FakeEdgeFrames.NewDirectory();
    private readonly LibraryCheckFrames _frames;

    public LibraryCheckerTests()
    {
        _frames = FakeEdgeFrames.Store(_framesDirectory);
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new[] { SonarrSeriesBuilder.Build(id: SonarrSeriesId, tvdbId: TvdbSeriesId) });
        _streamInspector.ReadStreamDurationAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns(StreamSeconds);
        _streamInspector.ReadStreamFormatAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .Returns(StreamFormat.FromVariant((1920, 1080), "avc1.640028"));
        GivenMeasurements(Leftovers);
    }

    public void Dispose() => FakeEdgeFrames.DeleteDirectory(_framesDirectory);

    private void GivenMeasurements(EdgeMeasurements measurements) =>
        _ffmpeg.MeasureEdgesWithFramesAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => FakeEdgeFrames.Write(call.ArgAt<string>(1), measurements));

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>().UseInMemoryDatabase(_databaseName).Options,
        _serviceProvider);

    private static RuvProgram Program()
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(1).WithName("Eplabær").WithMultipleEpisodes().Build();
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(TvdbSeriesId).Build());
        return program;
    }

    private static RuvEpisode Episode(RuvProgram program, string ruvId, params int[] tvdbIds)
    {
        program.TryAddEpisode(ruvId, new Uri($"http://ruv.test/{ruvId}.m3u8"), $"Episode {ruvId}", "", DateTime.UtcNow, Listed);
        RuvEpisode episode = program.Episodes[^1];
        episode.MatchMultiple(
            [.. tvdbIds.Select((id, i) => TvdbEpisode.Create(id, 1, i + 1))],
            SonarrStatuses.NotTracked,
            MatchOrigin.Automatic);
        return episode;
    }

    private async Task SeedAsync(RuvProgram program, params DownloadQueueItem[] items)
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        dbContext.Set<RuvProgram>().Add(program);
        dbContext.Set<DownloadQueueItem>().AddRange(items);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static SonarrEpisode InSonarr(int tvdbId, int fileId, string runTime = LeftoverRunTime, string resolution = "1920x1080", string? releaseGroup = "RUV", int number = 1) => new(
        Id: 200 + tvdbId, SeriesId: SonarrSeriesId, TvdbId: tvdbId, SeasonNumber: 1, EpisodeNumber: number,
        HasFile: true, Monitored: true, EpisodeFileId: fileId,
        EpisodeFile: new SonarrEpisodeFile(fileId, releaseGroup, new SonarrMediaInfo(runTime, resolution)));

    private void GivenSonarrEpisodes(params SonarrEpisode[] episodes) =>
        _sonarr.GetEpisodesAsync(SonarrSeriesId, Arg.Any<CancellationToken>()).Returns(episodes);

    private string FrameText(LibraryCheckFrameId? id) => File.ReadAllText(_frames.PathOf(id!.Value));

    private async Task<List<LibraryCheckRow>> CheckAllAsync()
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        LibraryChecker sut = new(dbContext, _sonarr, _streamInspector, _ffmpeg, _frames, NullLogger<LibraryChecker>.Instance);
        Result<IReadOnlyList<LibraryFile>> files = await sut.ListFilesAsync(TestContext.Current.CancellationToken);
        List<LibraryCheckRow> rows = [];
        foreach (LibraryFile file in files.FromResult())
        {
            if (await sut.CheckAsync(file, TestContext.Current.CancellationToken) is { } row)
            {
                rows.Add(row);
            }
        }

        return rows;
    }

    [Fact]
    public async Task FileWithLeftovers_IsListedWithItsCutsInSeconds()
    {
        // Arrange
        RuvProgram program = Program();
        Episode(program, "ep1", 101);
        await SeedAsync(program);
        GivenSonarrEpisodes(InSonarr(101, 1001));

        // Act
        List<LibraryCheckRow> rows = await CheckAllAsync();

        // Assert
        LibraryCheckRow row = rows.ShouldHaveSingleItem();
        row.ShouldSatisfyAllConditions(
            () => row.EpisodeRuvId.ShouldBe("ep1"),
            () => row.ProgramName.ShouldBe("Eplabær"),
            () => row.Label.ShouldBe("S01E01"),
            () => row.StartCut.ShouldBe(2.0),
            () => row.EndCut.ShouldBe(3.0),
            () => row.Reason.ShouldBe(LibraryCheckReason.Leftovers),
            () => row.EpisodeFileId.ShouldBe(1001),
            () => row.LibrarySeconds.ShouldBe(1425),
            () => row.SonarrEpisodeIds.ShouldBe([301]));
    }

    [Fact]
    public async Task FileWithLeftovers_KeepsThePicturesOnEachSideOfEachCut()
    {
        // Arrange: a 2 s start cut and a 3 s end cut, which lies 5 s into the end window.
        RuvProgram program = Program();
        Episode(program, "ep1", 101);
        await SeedAsync(program);
        GivenSonarrEpisodes(InSonarr(101, 1001));

        // Act
        LibraryCheckRow row = (await CheckAllAsync()).ShouldHaveSingleItem();

        // Assert
        row.ShouldSatisfyAllConditions(
            () => FrameText(row.StartFrames!.Removed).ShouldBe("start 14"),
            () => FrameText(row.StartFrames!.Kept).ShouldBe("start 27"),
            () => FrameText(row.EndFrames!.Kept).ShouldBe("end 41"),
            () => FrameText(row.EndFrames!.Removed).ShouldBe("end 58"));
    }

    [Fact]
    public async Task Measuring_LeavesOnlyTheKeptPicturesOnDisk()
    {
        // Arrange
        RuvProgram program = Program();
        Episode(program, "ep1", 101);
        await SeedAsync(program);
        GivenSonarrEpisodes(InSonarr(101, 1001));

        // Act
        LibraryCheckRow row = (await CheckAllAsync()).ShouldHaveSingleItem();

        // Assert
        Directory.EnumerateDirectories(_framesDirectory).ShouldBeEmpty();
        Directory.EnumerateFiles(_framesDirectory).Select(Path.GetFileName)
            .ShouldBe(row.FrameIds.Select(id => $"{id}.jpg"), ignoreOrder: true);
        row.FrameIds.Count().ShouldBe(4);
    }

    [Fact]
    public async Task EndWithoutACut_HasNoPictures()
    {
        // Arrange
        RuvProgram program = Program();
        Episode(program, "ep1", 101);
        await SeedAsync(program);
        GivenSonarrEpisodes(InSonarr(101, 1001));
        GivenMeasurements(Leftovers with { EndSilences = [] });

        // Act
        LibraryCheckRow row = (await CheckAllAsync()).ShouldHaveSingleItem();

        // Assert
        row.EndCut.ShouldBeNull();
        row.EndFrames.ShouldBeNull();
        row.StartFrames.ShouldNotBeNull();
    }

    [Fact]
    public async Task MissingFrame_ListsTheCutWithoutThatPicture()
    {
        // Arrange
        RuvProgram program = Program();
        Episode(program, "ep1", 101);
        await SeedAsync(program);
        GivenSonarrEpisodes(InSonarr(101, 1001));
        _ffmpeg.MeasureEdgesWithFramesAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                EdgeFrames written = FakeEdgeFrames.Write(call.ArgAt<string>(1), Leftovers);
                File.Delete(written.Start.Nearest(1.4)!);
                return written;
            });

        // Act
        LibraryCheckRow row = (await CheckAllAsync()).ShouldHaveSingleItem();

        // Assert
        row.StartCut.ShouldBe(2.0);
        row.StartFrames.ShouldBe(new CutFrames(null, row.StartFrames!.Kept));
        FrameText(row.StartFrames.Kept).ShouldBe("start 27");
    }

    [Fact]
    public async Task PicturesThatCannotBeTaken_MeasuresAgainWithoutThemAndListsTheCuts()
    {
        // Arrange
        RuvProgram program = Program();
        Episode(program, "ep1", 101);
        await SeedAsync(program);
        GivenSonarrEpisodes(InSonarr(101, 1001));
        _ffmpeg.MeasureEdgesWithFramesAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new FfmpegProcessException(1, ["Error while opening encoder"]));
        _ffmpeg.MeasureEdgesAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns(Leftovers);

        // Act
        LibraryCheckRow row = (await CheckAllAsync()).ShouldHaveSingleItem();

        // Assert
        row.ShouldSatisfyAllConditions(
            () => row.StartCut.ShouldBe(2.0),
            () => row.EndCut.ShouldBe(3.0),
            () => row.StartFrames.ShouldBe(new CutFrames(null, null)),
            () => row.EndFrames.ShouldBe(new CutFrames(null, null)));
    }

    [Fact]
    public async Task Checking_FetchesOnlyTheEdgesOfTheStream()
    {
        // Arrange
        RuvProgram program = Program();
        Episode(program, "ep1", 101);
        await SeedAsync(program);
        GivenSonarrEpisodes(InSonarr(101, 1001));

        // Act
        await CheckAllAsync();

        // Assert
        await _ffmpeg.Received(1).MeasureEdgesWithFramesAsync(new Uri("http://ruv.test/ep1.m3u8"), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _ffmpeg.DidNotReceive().MeasureEdgesAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>());
        await _ffmpeg.DidNotReceive().DownloadAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<FfmpegProgressData>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FileAsLongAsTheListing_IsLeftOutWithoutMeasuring()
    {
        // Arrange
        RuvProgram program = Program();
        Episode(program, "ep1", 101);
        await SeedAsync(program);
        GivenSonarrEpisodes(InSonarr(101, 1001, runTime: "23:39"));

        // Act & Assert
        (await CheckAllAsync()).ShouldBeEmpty();
        await _ffmpeg.DidNotReceive().MeasureEdgesWithFramesAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FileMissingPictureAfterOldTrimming_IsListedAsARepairEvenWithoutACut()
    {
        // Arrange
        RuvProgram program = Program();
        RuvEpisode episode = Episode(program, "ep1", 101);
        await SeedAsync(program, new DownloadQueueItemBuilder().WithEpisode(episode).Downloaded().Build());
        GivenSonarrEpisodes(InSonarr(101, 1001, runTime: "23:35"));
        GivenMeasurements(Leftovers with { StartSilences = [], EndSilences = [] });

        // Act
        List<LibraryCheckRow> rows = await CheckAllAsync();

        // Assert
        LibraryCheckRow row = rows.ShouldHaveSingleItem();
        row.ShouldSatisfyAllConditions(
            () => row.Reason.ShouldBe(LibraryCheckReason.MissingPicture),
            () => row.StartCut.ShouldBeNull(),
            () => row.EndCut.ShouldBeNull());
    }

    [Fact]
    public async Task FileMissingPictureFromAnotherReleaseGroup_IsLeftOut()
    {
        // Arrange
        RuvProgram program = Program();
        RuvEpisode episode = Episode(program, "ep1", 101);
        await SeedAsync(program, new DownloadQueueItemBuilder().WithEpisode(episode).Downloaded().Build());
        GivenSonarrEpisodes(InSonarr(101, 1001, runTime: "23:35", releaseGroup: "NTb"));

        // Act & Assert
        (await CheckAllAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task RuvResolutionLowerThanTheFiles_IsLeftOut()
    {
        // Arrange
        RuvProgram program = Program();
        Episode(program, "ep1", 101);
        await SeedAsync(program);
        GivenSonarrEpisodes(InSonarr(101, 1001));
        _streamInspector.ReadStreamFormatAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
            .Returns(StreamFormat.FromVariant((1280, 720), "avc1.640028"));

        // Act & Assert
        (await CheckAllAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task RuvResolutionUnknown_IsLeftOut()
    {
        // Arrange
        RuvProgram program = Program();
        Episode(program, "ep1", 101);
        await SeedAsync(program);
        GivenSonarrEpisodes(InSonarr(101, 1001));
        _streamInspector.ReadStreamFormatAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns(StreamFormat.Unknown);

        // Act & Assert
        (await CheckAllAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task EpisodeWithAnUnfinishedDownload_IsLeftOut()
    {
        // Arrange
        RuvProgram program = Program();
        RuvEpisode episode = Episode(program, "ep1", 101);
        await SeedAsync(program, new DownloadQueueItemBuilder().WithEpisode(episode).Failed("x").Build());
        GivenSonarrEpisodes(InSonarr(101, 1001));

        // Act & Assert
        (await CheckAllAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task MisplacedFile_IsLeftOut()
    {
        // Arrange: 101 was imported at E01, Sonarr now lists 101 at E02 and 102 at E01 over 101's RUV file.
        RuvProgram program = Program();
        RuvEpisode mover = Episode(program, "ep1", 101);
        Episode(program, "ep2", 102);
        DownloadQueueItem imported = DownloadQueueItem.Create(mover);
        imported.MarkDownloading();
        imported.MarkImportRequested([new ImportedEpisode(101, 1, 1)]);
        imported.RecordTrim(9, 0, 0);
        imported.MarkDownloaded();
        imported.ClearAwaitingImport();
        await SeedAsync(program, imported);
        GivenSonarrEpisodes(InSonarr(101, 1002, number: 2), InSonarr(102, 1001, number: 1));

        // Act
        List<LibraryCheckRow> rows = await CheckAllAsync();

        // Assert
        rows.Select(r => r.EpisodeFileId).ShouldBe([1002]);
    }

    [Fact]
    public async Task StreamThatCannotBeRead_IsSkippedAndTheCheckGoesOn()
    {
        // Arrange
        RuvProgram program = Program();
        Episode(program, "ep1", 101);
        Episode(program, "ep2", 102);
        await SeedAsync(program);
        GivenSonarrEpisodes(InSonarr(101, 1001), InSonarr(102, 1002, number: 2));
        _ffmpeg.MeasureEdgesWithFramesAsync(new Uri("http://ruv.test/ep1.m3u8"), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new FfmpegProcessException(1, ["403 Forbidden"]));
        _ffmpeg.MeasureEdgesAsync(new Uri("http://ruv.test/ep1.m3u8"), Arg.Any<CancellationToken>())
            .ThrowsAsync(new FfmpegProcessException(1, ["403 Forbidden"]));

        // Act
        List<LibraryCheckRow> rows = await CheckAllAsync();

        // Assert
        rows.Select(r => r.EpisodeRuvId).ShouldBe(["ep2"]);
    }

    [Fact]
    public async Task PlaylistThatCannotBeRead_IsLeftOut()
    {
        // Arrange
        RuvProgram program = Program();
        Episode(program, "ep1", 101);
        await SeedAsync(program);
        GivenSonarrEpisodes(InSonarr(101, 1001));
        _streamInspector.ReadStreamDurationAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns((double?)null);

        // Act & Assert
        (await CheckAllAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task FileWithoutARunTime_IsLeftOut()
    {
        // Arrange
        RuvProgram program = Program();
        Episode(program, "ep1", 101);
        await SeedAsync(program);
        GivenSonarrEpisodes(InSonarr(101, 1001, runTime: ""));

        // Act & Assert
        (await CheckAllAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task SonarrEpisodeLinkedToSeveralRuvEpisodes_UsesTheOneWithTheNewestCompleteDownload()
    {
        // Arrange
        RuvProgram program = Program();
        Episode(program, "closest", 101);
        RuvEpisode downloaded = Episode(program, "downloaded", 101);
        await SeedAsync(program, new DownloadQueueItemBuilder().WithEpisode(downloaded).Downloaded().Build());
        GivenSonarrEpisodes(InSonarr(101, 1001));
        _streamInspector.ReadStreamDurationAsync(new Uri("http://ruv.test/downloaded.m3u8"), Arg.Any<CancellationToken>()).Returns(1500);

        // Act
        List<LibraryCheckRow> rows = await CheckAllAsync();

        // Assert: the 1500 s stream is too long to trim, so the chosen episode lists nothing.
        rows.ShouldBeEmpty();
        await _ffmpeg.DidNotReceive().MeasureEdgesWithFramesAsync(new Uri("http://ruv.test/closest.m3u8"), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SonarrEpisodeLinkedToSeveralRuvEpisodesWithoutDownloads_UsesTheClosestStreamLength()
    {
        // Arrange
        RuvProgram program = Program();
        Episode(program, "far", 101);
        Episode(program, "near", 101);
        await SeedAsync(program);
        GivenSonarrEpisodes(InSonarr(101, 1001));
        _streamInspector.ReadStreamDurationAsync(new Uri("http://ruv.test/far.m3u8"), Arg.Any<CancellationToken>()).Returns(1600);

        // Act
        List<LibraryCheckRow> rows = await CheckAllAsync();

        // Assert
        rows.ShouldHaveSingleItem().EpisodeRuvId.ShouldBe("near");
    }

    [Fact]
    public async Task RuvEpisodeLinkedToSeveralSonarrEpisodesOfOneFile_IsOneRow()
    {
        // Arrange
        RuvProgram program = Program();
        Episode(program, "ep1", 101, 102);
        await SeedAsync(program);
        GivenSonarrEpisodes(InSonarr(101, 1001), InSonarr(102, 1001, number: 2));

        // Act
        List<LibraryCheckRow> rows = await CheckAllAsync();

        // Assert
        LibraryCheckRow row = rows.ShouldHaveSingleItem();
        row.Label.ShouldBe("S01E01E02");
        row.SonarrEpisodeIds.ShouldBe([301, 302]);
    }

    [Fact]
    public async Task RuvEpisodeLinkedToSonarrEpisodesWithDifferentFiles_IsLeftOut()
    {
        // Arrange
        RuvProgram program = Program();
        Episode(program, "ep1", 101, 102);
        await SeedAsync(program);
        GivenSonarrEpisodes(InSonarr(101, 1001), InSonarr(102, 1002, number: 2));

        // Act & Assert
        (await CheckAllAsync()).ShouldBeEmpty();
    }

    private static RuvProgram EnglishProgram()
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(2).WithName("Eplabær (with English subtitles)").WithMultipleEpisodes().Build();
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(TvdbSeriesId).Build());
        return program;
    }

    private static DownloadQueueItem Imported(RuvEpisode episode)
    {
        DownloadQueueItem item = DownloadQueueItem.Create(episode);
        item.MarkDownloading();
        item.RecordTrim(9, 0, 0);
        item.MarkDownloaded();
        return item;
    }

    private async Task SeedVersionsAsync(RuvProgram plain, RuvProgram english, params DownloadQueueItem[] items)
    {
        using RuvarrDbContext dbContext = CreateDbContext();
        dbContext.Set<RuvProgram>().AddRange(plain, english);
        dbContext.Set<DownloadQueueItem>().AddRange(items);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    // A library file of 23:39 is as long as the listing, so it has neither leftovers nor missing picture.
    private const string PlainRunTime = "23:39";

    [Theory]
    [InlineData("RUV")]
    [InlineData(null)]
    public async Task EnglishFileWithAPlainVersion_IsListedForThePlainEpisodeEvenWithoutACut(string? releaseGroup)
    {
        // Arrange
        RuvProgram plain = Program();
        Episode(plain, "plain", 101);
        RuvProgram english = EnglishProgram();
        DownloadQueueItem download = Imported(Episode(english, "english", 101));
        await SeedVersionsAsync(plain, english, download);
        GivenSonarrEpisodes(InSonarr(101, 1001, PlainRunTime, releaseGroup: releaseGroup));
        GivenMeasurements(Leftovers with { StartSilences = [], EndSilences = [] });

        // Act
        LibraryCheckRow row = (await CheckAllAsync()).ShouldHaveSingleItem();

        // Assert
        row.ShouldSatisfyAllConditions(
            () => row.EpisodeRuvId.ShouldBe("plain"),
            () => row.ProgramName.ShouldBe("Eplabær"),
            () => row.Reason.ShouldBe(LibraryCheckReason.EnglishSubtitles),
            () => row.StartCut.ShouldBeNull(),
            () => row.EndCut.ShouldBeNull());
    }

    [Theory]
    [InlineData("23:45")]
    [InlineData("23:35")]
    public async Task EnglishFileWithLeftoversOrMissingPicture_IsListedForEnglishSubtitlesWithThePlainStreamsCuts(string runTime)
    {
        // Arrange
        RuvProgram plain = Program();
        Episode(plain, "plain", 101);
        RuvProgram english = EnglishProgram();
        RuvEpisode englishEpisode = Episode(english, "english", 101);
        await SeedVersionsAsync(plain, english, new DownloadQueueItemBuilder().WithEpisode(englishEpisode).Downloaded().Build());
        GivenSonarrEpisodes(InSonarr(101, 1001, runTime));

        // Act
        LibraryCheckRow row = (await CheckAllAsync()).ShouldHaveSingleItem();

        // Assert
        row.ShouldSatisfyAllConditions(
            () => row.EpisodeRuvId.ShouldBe("plain"),
            () => row.Reason.ShouldBe(LibraryCheckReason.EnglishSubtitles),
            () => row.StartCut.ShouldBe(2.0),
            () => row.EndCut.ShouldBe(3.0),
            () => FrameText(row.StartFrames!.Kept).ShouldBe("start 27"));
        await _ffmpeg.Received(1).MeasureEdgesWithFramesAsync(new Uri("http://ruv.test/plain.m3u8"), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EnglishFileWhosePlainStreamTheTrimmingRuleSkips_IsListedWithoutMeasuring()
    {
        // Arrange
        RuvProgram plain = Program();
        Episode(plain, "plain", 101);
        RuvProgram english = EnglishProgram();
        await SeedVersionsAsync(plain, english, Imported(Episode(english, "english", 101)));
        GivenSonarrEpisodes(InSonarr(101, 1001, PlainRunTime));
        _streamInspector.ReadStreamDurationAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns(1500);

        // Act & Assert
        (await CheckAllAsync()).ShouldHaveSingleItem().Reason.ShouldBe(LibraryCheckReason.EnglishSubtitles);
        await _ffmpeg.DidNotReceive().MeasureEdgesWithFramesAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EnglishFileWhoseEnglishStreamCannotBeRead_IsStillListed()
    {
        // Arrange
        RuvProgram plain = Program();
        Episode(plain, "plain", 101);
        RuvProgram english = EnglishProgram();
        await SeedVersionsAsync(plain, english, Imported(Episode(english, "english", 101)));
        GivenSonarrEpisodes(InSonarr(101, 1001, PlainRunTime));
        _streamInspector.ReadStreamDurationAsync(new Uri("http://ruv.test/english.m3u8"), Arg.Any<CancellationToken>()).Returns((double?)null);

        // Act & Assert
        (await CheckAllAsync()).ShouldHaveSingleItem().EpisodeRuvId.ShouldBe("plain");
    }

    [Fact]
    public async Task EnglishFileWhosePlainVersionAlsoCoversAnotherFile_IsLeftOut()
    {
        // Arrange
        RuvProgram plain = Program();
        Episode(plain, "plain", 101, 102);
        RuvProgram english = EnglishProgram();
        await SeedVersionsAsync(plain, english, Imported(Episode(english, "english", 101)));
        GivenSonarrEpisodes(InSonarr(101, 1001), InSonarr(102, 1002, number: 2));

        // Act & Assert: replacing would also overwrite the other file, so nothing is proposed.
        (await CheckAllAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task SeveralPlainVersions_ProposesTheEarliestFirstRunThatQualifies()
    {
        // Arrange: the two earliest are passed over for their stream.
        RuvProgram plain = Program();
        foreach ((string ruvId, int day) in new[] { ("latest", 4), ("qualifying", 3), ("low", 2), ("unreadable", 1) })
        {
            plain.TryAddEpisode(ruvId, new Uri($"http://ruv.test/{ruvId}.m3u8"), ruvId, "", new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc), Listed);
            plain.Episodes[^1].Match(101, 1, 1, SonarrStatuses.NotTracked, MatchOrigin.Automatic);
        }

        RuvProgram english = EnglishProgram();
        await SeedVersionsAsync(plain, english, Imported(Episode(english, "english", 101)));
        GivenSonarrEpisodes(InSonarr(101, 1001, PlainRunTime));
        _streamInspector.ReadStreamDurationAsync(new Uri("http://ruv.test/unreadable.m3u8"), Arg.Any<CancellationToken>()).Returns((double?)null);
        _streamInspector.ReadStreamFormatAsync(new Uri("http://ruv.test/low.m3u8"), Arg.Any<CancellationToken>())
            .Returns(StreamFormat.FromVariant((1280, 720), "avc1.640028"));

        // Act & Assert
        (await CheckAllAsync()).ShouldHaveSingleItem().EpisodeRuvId.ShouldBe("qualifying");
    }

    [Theory]
    [InlineData(1280, 720)]
    [InlineData(null, null)]
    public async Task EnglishFileWhosePlainStreamHasLowerOrUnknownResolution_IsLeftOut(int? width, int? height)
    {
        // Arrange: the leftover length would list the English version, which can be read in full resolution.
        RuvProgram plain = Program();
        Episode(plain, "plain", 101);
        RuvProgram english = EnglishProgram();
        await SeedVersionsAsync(plain, english, Imported(Episode(english, "english", 101)));
        GivenSonarrEpisodes(InSonarr(101, 1001));
        _streamInspector.ReadStreamFormatAsync(new Uri("http://ruv.test/plain.m3u8"), Arg.Any<CancellationToken>())
            .Returns(width is { } w && height is { } h ? StreamFormat.FromVariant((w, h), "avc1.640028") : StreamFormat.Unknown);

        // Act & Assert
        (await CheckAllAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task EnglishFileWhosePlainStreamCannotBeRead_IsLeftOut()
    {
        // Arrange
        RuvProgram plain = Program();
        Episode(plain, "plain", 101);
        RuvProgram english = EnglishProgram();
        await SeedVersionsAsync(plain, english, Imported(Episode(english, "english", 101)));
        GivenSonarrEpisodes(InSonarr(101, 1001));
        _streamInspector.ReadStreamDurationAsync(new Uri("http://ruv.test/plain.m3u8"), Arg.Any<CancellationToken>()).Returns((double?)null);

        // Act & Assert
        (await CheckAllAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task EnglishFileWhosePlainStreamCannotBeMeasured_IsLeftOut()
    {
        // Arrange
        RuvProgram plain = Program();
        Episode(plain, "plain", 101);
        RuvProgram english = EnglishProgram();
        await SeedVersionsAsync(plain, english, Imported(Episode(english, "english", 101)));
        GivenSonarrEpisodes(InSonarr(101, 1001));
        _ffmpeg.MeasureEdgesWithFramesAsync(Arg.Any<Uri>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TimeoutException());

        // Act & Assert
        (await CheckAllAsync()).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FileOfUnknownOrigin_IsNeverProposedTheEnglishVersion(bool plainReadable)
    {
        // Arrange: the English stream is the closest in length.
        RuvProgram plain = Program();
        Episode(plain, "plain", 101);
        RuvProgram english = EnglishProgram();
        Episode(english, "english", 101);
        await SeedVersionsAsync(plain, english);
        GivenSonarrEpisodes(InSonarr(101, 1001));
        _streamInspector.ReadStreamDurationAsync(new Uri("http://ruv.test/plain.m3u8"), Arg.Any<CancellationToken>())
            .Returns(plainReadable ? 1429 : null);

        // Act
        List<LibraryCheckRow> rows = await CheckAllAsync();

        // Assert
        rows.Select(r => (r.EpisodeRuvId, r.Reason))
            .ShouldBe(plainReadable ? [("plain", LibraryCheckReason.Leftovers)] : []);
    }

    [Fact]
    public async Task FileFromAnotherReleaseGroupAfterAnEnglishDownload_IsListedOnlyForThePlainVersionsLeftovers()
    {
        // Arrange
        RuvProgram plain = Program();
        Episode(plain, "plain", 101);
        Episode(plain, "plain2", 102);
        RuvProgram english = EnglishProgram();
        await SeedVersionsAsync(plain, english, Imported(Episode(english, "english", 101)), Imported(Episode(english, "english2", 102)));
        GivenSonarrEpisodes(
            InSonarr(101, 1001, releaseGroup: "NTb"),
            InSonarr(102, 1002, PlainRunTime, releaseGroup: "NTb", number: 2));

        // Act & Assert
        (await CheckAllAsync()).Select(r => (r.EpisodeRuvId, r.Reason)).ShouldBe([("plain", LibraryCheckReason.Leftovers)]);
    }

    [Theory]
    [InlineData(true, "RUV", 1)]
    [InlineData(true, "NTb", 0)]
    [InlineData(false, "RUV", 0)]
    public async Task OnlyAnEnglishVersionLinked_IsProposedOnlyForAFileDownloadedFromIt(bool downloaded, string releaseGroup, int expectedRows)
    {
        // Arrange
        RuvProgram english = EnglishProgram();
        RuvEpisode episode = Episode(english, "english", 101);
        await SeedAsync(english, downloaded ? [Imported(episode)] : []);
        GivenSonarrEpisodes(InSonarr(101, 1001, releaseGroup: releaseGroup));

        // Act
        List<LibraryCheckRow> rows = await CheckAllAsync();

        // Assert
        rows.Select(r => (r.EpisodeRuvId, r.Reason))
            .ShouldBe(Enumerable.Repeat(("english", LibraryCheckReason.Leftovers), expectedRows));
    }

    [Theory]
    [InlineData("plain", false)]
    [InlineData("english", false)]
    [InlineData("english", true)]
    public async Task DownloadUnderwayForAnyLinkedEpisode_LeavesTheFileOut(string underway, bool exhausted)
    {
        // Arrange: without the unfinished download the file has leftovers and is listed.
        RuvProgram plain = Program();
        RuvEpisode plainEpisode = Episode(plain, "plain", 101);
        RuvProgram english = EnglishProgram();
        RuvEpisode englishEpisode = Episode(english, "english", 101);
        DownloadQueueItemBuilder builder = new DownloadQueueItemBuilder().WithEpisode(underway == "plain" ? plainEpisode : englishEpisode);
        await SeedVersionsAsync(plain, english, exhausted ? builder.Exhausted().Build() : builder.Build());
        GivenSonarrEpisodes(InSonarr(101, 1001));

        // Act & Assert
        (await CheckAllAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task DownloadUnderwayForAnEpisodeThatAlsoCoversAnotherFile_LeavesTheFileOut()
    {
        // Arrange
        RuvProgram plain = Program();
        Episode(plain, "plain", 101);
        RuvProgram english = EnglishProgram();
        RuvEpisode both = Episode(english, "english", 101, 102);
        await SeedVersionsAsync(plain, english, new DownloadQueueItemBuilder().WithEpisode(both).Build());
        GivenSonarrEpisodes(InSonarr(101, 1001), InSonarr(102, 1002, number: 2));

        // Act & Assert
        (await CheckAllAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task PlainReplacementImported_IsNoLongerListed()
    {
        // Arrange
        RuvProgram plain = Program();
        RuvEpisode plainEpisode = Episode(plain, "plain", 101);
        RuvProgram english = EnglishProgram();
        DownloadQueueItem englishDownload = Imported(Episode(english, "english", 101));
        await Task.Delay(5, TestContext.Current.CancellationToken);
        await SeedVersionsAsync(plain, english, englishDownload, Imported(plainEpisode));
        GivenSonarrEpisodes(InSonarr(101, 1001, PlainRunTime));

        // Act & Assert
        (await CheckAllAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task SonarrUnreachable_FailsTheListing()
    {
        // Arrange
        RuvProgram program = Program();
        Episode(program, "ep1", 101);
        await SeedAsync(program);
        _sonarr.GetSeriesAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<Series>>(SonarrErrors.Unreachable));
        using RuvarrDbContext dbContext = CreateDbContext();
        LibraryChecker sut = new(dbContext, _sonarr, _streamInspector, _ffmpeg, _frames, NullLogger<LibraryChecker>.Instance);

        // Act
        Result<IReadOnlyList<LibraryFile>> result = await sut.ListFilesAsync(TestContext.Current.CancellationToken);

        // Assert
        result.IsFailure.ShouldBeTrue();
    }
}
