using Ruvarr.Infrastructure.FFmpeg;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.FFmpeg.FfmpegServiceTests;

public sealed class MeasureEdgesAsync : IDisposable
{
    private const string StartSceneCuts = """
        frame:12   pts:12288  pts_time:0.1
        lavfi.scene_score=0.400000
        frame:50   pts:51200  pts_time:2
        lavfi.scene_score=0.900000
        """;

    private const string StartSilence = """
        [silencedetect @ 0x55d] silence_start: 1.5
        [silencedetect @ 0x55d] silence_end: 2.5 | silence_duration: 1
        [silencedetect @ 0x55d] silence_start: 7.2
        """;

    private const string EndSceneCuts = """
        frame:150  pts:153600 pts_time:6
        lavfi.scene_score=0.700000
        """;

    private const string EndSilence = """
        [silencedetect @ 0x55d] silence_start: 5
        [silencedetect @ 0x55d] silence_end: 6.1 | silence_duration: 1.1
        """;

    // The first frame is dropped and the frame at 1.99 s lies within 0.02 s of the cut at 2 s.
    private const string Motion = """
        frame:0    pts:0      pts_time:0
        lavfi.signalstats.YDIF=40.000000
        frame:1    pts:1024   pts_time:0.04
        lavfi.signalstats.YDIF=0.300000
        frame:2    pts:2048   pts_time:0.08
        lavfi.signalstats.YDIF=0.100000
        frame:3    pts:3072   pts_time:0.12
        lavfi.signalstats.YDIF=0.200000
        frame:49   pts:50176  pts_time:1.99
        lavfi.signalstats.YDIF=30.000000
        """;

    private readonly StubFfmpeg _stub = new(TrimStub.Script);
    private readonly string _source;

    public MeasureEdgesAsync()
    {
        _source = Path.Combine(_stub.Directory, "episode.mp4");
        File.WriteAllText(_source, "original");
        WriteStubFile("source-probe.json", TrimStub.Probe());
        WriteStubFile("measure-stdout.txt", StartSceneCuts);
        WriteStubFile("start-stderr.txt", StartSilence);
        WriteStubFile("end-stdout.txt", EndSceneCuts);
        WriteStubFile("end-stderr.txt", EndSilence);
        WriteStubFile("motion-stdout.txt", Motion);
    }

    public void Dispose() => _stub.Dispose();

    [Fact]
    public async Task ReadsSceneCutsAndSilencesOfBothWindows()
    {
        // Act
        EdgeMeasurements result = await _stub.CreateService().MeasureEdgesAsync(_source, TestContext.Current.CancellationToken);

        // Assert
        result.StartSceneCuts.ShouldBe([0.1, 2]);
        result.StartSilences.ShouldBe([new Silence(1.5, 2.5), new Silence(7.2, 8)]);
        result.EndSceneCuts.ShouldBe([6]);
        result.EndSilences.ShouldBe([new Silence(5, 6.1)]);
    }

    [Fact]
    public async Task ReadsTheFirstAndLastEightSecondsWithTheDocumentedFilters()
    {
        // Act
        await _stub.CreateService().MeasureEdgesAsync(_source, TestContext.Current.CancellationToken);

        // Assert
        List<TrimStub.Call> windows = [.. (await TrimStub.ReadCallsAsync(_stub)).Where(c => c.IsFfmpeg && c.Arguments.Contains("-af"))];
        windows.Select(c => c.Arguments).ShouldBe([
            ["-hide_banner", "-t", "8", "-i", _source, "-af", "silencedetect=n=-40dB:d=0.2", "-vf", @"scale=640:-2,select=gt(scene\,0.2),metadata=print:file=-", "-f", "null", "-"],
            ["-hide_banner", "-sseof", "-8", "-i", _source, "-af", "silencedetect=n=-40dB:d=0.2", "-vf", @"scale=640:-2,select=gt(scene\,0.2),metadata=print:file=-", "-f", "null", "-"],
        ]);
    }

    [Fact]
    public async Task StartCandidate_MeasuresTheMotionBeforeIt()
    {
        // Act
        EdgeMeasurements result = await _stub.CreateService().MeasureEdgesAsync(_source, TestContext.Current.CancellationToken);

        // Assert
        result.StartMotion.ShouldBe(0.2);
        (await TrimStub.ReadCallsAsync(_stub)).Single(c => c.Arguments.Any(a => a.Contains("signalstats", StringComparison.Ordinal))).Arguments.ShouldBe([
            "-hide_banner", "-t", "8", "-i", _source, "-an", "-vf",
            "scale=320:-2,format=gray,signalstats,metadata=print:key=lavfi.signalstats.YDIF:file=-", "-f", "null", "-",
        ]);
    }

    [Fact]
    public async Task NoStartCandidate_MeasuresNoMotion()
    {
        // Arrange
        WriteStubFile("start-stderr.txt", "");

        // Act
        EdgeMeasurements result = await _stub.CreateService().MeasureEdgesAsync(_source, TestContext.Current.CancellationToken);

        // Assert
        result.StartMotion.ShouldBeNull();
        (await TrimStub.ReadCallsAsync(_stub)).ShouldNotContain(c => c.Arguments.Any(a => a.Contains("signalstats", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task FileWithoutSound_DetectsNoSilence()
    {
        // Arrange
        WriteStubFile("source-probe.json", TrimStub.Probe(audio: false));

        // Act
        EdgeMeasurements result = await _stub.CreateService().MeasureEdgesAsync(_source, TestContext.Current.CancellationToken);

        // Assert
        (await TrimStub.ReadCallsAsync(_stub)).ShouldNotContain(c => c.Arguments.Contains("-af"));
        result.StartSceneCuts.ShouldBe([0.1, 2]);
    }

    [Fact]
    public async Task Stream_ReadsOnlyTheFirstAndLastEightSecondsOfIt()
    {
        // Arrange
        Uri stream = new("https://ruv.example/stream/index.m3u8");
        string address = stream.ToString();

        // Act
        EdgeMeasurements result = await _stub.CreateService().MeasureEdgesAsync(stream, TestContext.Current.CancellationToken);

        // Assert
        List<TrimStub.Call> ffmpegCalls = [.. (await TrimStub.ReadCallsAsync(_stub)).Where(c => c.IsFfmpeg)];
        ffmpegCalls.Select(c => c.Arguments).ShouldBe([
            ["-hide_banner", "-t", "8", "-i", address, "-af", "silencedetect=n=-40dB:d=0.2", "-vf", @"scale=640:-2,select=gt(scene\,0.2),metadata=print:file=-", "-f", "null", "-"],
            ["-hide_banner", "-sseof", "-8", "-i", address, "-af", "silencedetect=n=-40dB:d=0.2", "-vf", @"scale=640:-2,select=gt(scene\,0.2),metadata=print:file=-", "-f", "null", "-"],
            ["-hide_banner", "-t", "8", "-i", address, "-an", "-vf", "scale=320:-2,format=gray,signalstats,metadata=print:key=lavfi.signalstats.YDIF:file=-", "-f", "null", "-"],
        ]);
        result.StartMotion.ShouldBe(0.2);
    }

    private void WriteStubFile(string name, string content) =>
        File.WriteAllText(Path.Combine(_stub.Directory, name), content);
}
