using Ruvarr.Infrastructure.FFmpeg;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.FFmpeg.FfmpegServiceTests;

public sealed class MeasureEdgesWithFramesAsync : IDisposable
{
    private const string FrameFilter = @"fps=10:start_time=0,scale=w=min(208\,iw):h=-2:out_range=full,format=yuvj420p";

    private readonly StubFfmpeg _stub = new(TrimStub.Script);
    private readonly Uri _stream = new("https://ruv.example/stream/index.m3u8");
    private readonly string _frames;

    public MeasureEdgesWithFramesAsync()
    {
        _frames = Path.Combine(_stub.Directory, "frames");
        WriteStubFile("source-probe.json", TrimStub.Probe());
        WriteStubFile("measure-stdout.txt", """
            frame:50   pts:51200  pts_time:2
            lavfi.scene_score=0.900000
            """);
        WriteStubFile("start-stderr.txt", "");
        WriteStubFile("end-stdout.txt", """
            frame:150  pts:153600 pts_time:6
            lavfi.scene_score=0.700000
            """);
        WriteStubFile("end-stderr.txt", "");
    }

    public void Dispose() => _stub.Dispose();

    [Fact]
    public async Task WritesThePicturesAsASecondOutputOfEachWindowRun()
    {
        // Act
        await _stub.CreateService().MeasureEdgesWithFramesAsync(_stream, _frames, TestContext.Current.CancellationToken);

        // Assert
        string address = _stream.ToString();
        List<TrimStub.Call> ffmpegCalls = [.. (await TrimStub.ReadCallsAsync(_stub)).Where(c => c.IsFfmpeg)];
        ffmpegCalls.Select(c => c.Arguments).ShouldBe([
            ["-hide_banner", "-t", "8", "-i", address, "-af", "silencedetect=n=-40dB:d=0.2", "-vf", @"scale=640:-2,select=gt(scene\,0.2),metadata=print:file=-", "-f", "null", "-",
                "-map", "0:v:0", "-vf", FrameFilter, "-q:v", "5", "-start_number", "0", Path.Combine(_frames, "start", "%03d.jpg")],
            ["-hide_banner", "-sseof", "-8", "-i", address, "-af", "silencedetect=n=-40dB:d=0.2", "-vf", @"scale=640:-2,select=gt(scene\,0.2),metadata=print:file=-", "-f", "null", "-",
                "-map", "0:v:0", "-vf", FrameFilter, "-q:v", "5", "-start_number", "0", Path.Combine(_frames, "end", "%03d.jpg")],
        ]);
    }

    [Fact]
    public async Task ReturnsTheMeasurementsAndEachWindowsPicturesInTimeOrder()
    {
        // Act
        EdgeFrames result = await _stub.CreateService().MeasureEdgesWithFramesAsync(_stream, _frames, TestContext.Current.CancellationToken);

        // Assert
        result.Measurements.StartSceneCuts.ShouldBe([2]);
        result.Measurements.EndSceneCuts.ShouldBe([6]);
        result.Start.Paths.Count.ShouldBe(80);
        result.End.Paths.Count.ShouldBe(80);
        (await File.ReadAllTextAsync(result.Start.Nearest(1.0)!, TestContext.Current.CancellationToken)).ShouldBe("10");
        Path.GetDirectoryName(result.End.Nearest(7.9)).ShouldBe(Path.Combine(_frames, "end"));
        (await File.ReadAllTextAsync(result.End.Nearest(7.9)!, TestContext.Current.CancellationToken)).ShouldBe("79");
    }

    [Fact]
    public async Task StreamWithoutVideo_WritesNoPictures()
    {
        // Arrange
        WriteStubFile("source-probe.json", """{"streams":[{"codec_name":"aac","codec_type":"audio","start_time":"0.000000"}],"format":{"duration":"30.000000"}}""");

        // Act
        EdgeFrames result = await _stub.CreateService().MeasureEdgesWithFramesAsync(_stream, _frames, TestContext.Current.CancellationToken);

        // Assert
        (await TrimStub.ReadCallsAsync(_stub)).ShouldNotContain(c => c.Arguments.Contains("-start_number"));
        result.Start.Paths.ShouldBeEmpty();
        result.End.Paths.ShouldBeEmpty();
    }

    private void WriteStubFile(string name, string content) =>
        File.WriteAllText(Path.Combine(_stub.Directory, name), content);
}
