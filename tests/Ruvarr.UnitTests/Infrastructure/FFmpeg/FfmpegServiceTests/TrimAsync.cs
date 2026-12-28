using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Testing.Time;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.FFmpeg.FfmpegServiceTests;

public sealed class TrimAsync : IDisposable
{
    private const string Original = "original";
    private const string KeyframesEveryTwoSeconds = "2.000000,K__\n3.000000,___\n4.000000,K__\n6.000000,K__\n";

    private readonly StubFfmpeg _stub = new(TrimStub.Script);
    private readonly string _source;

    public TrimAsync()
    {
        _source = Path.Combine(_stub.Directory, "episode.mp4");
        File.WriteAllText(_source, Original);
        WriteStubFile("source-probe.json", TrimStub.Probe());
        WriteStubFile("out-probe.json", TrimStub.Probe(duration: "24.040000"));
        WriteStubFile("packets.txt", KeyframesEveryTwoSeconds);
    }

    public void Dispose() => _stub.Dispose();

    private string Temp(string suffix) => Path.Combine(_stub.Directory, "episode" + suffix);

    [Fact]
    public async Task StartCut_ReencodesTheVideoFromTheCutToTheNextKeyframe()
    {
        // Act
        await _stub.CreateService().TrimAsync(_source, 3.3, 2.5, TestContext.Current.CancellationToken);

        // Assert
        IReadOnlyList<TrimStub.Call> calls = await TrimStub.ReadCallsAsync(_stub);
        calls.Single(c => c.IsFfmpeg && c.Output == Temp(".trim-head.ts")).Arguments.ShouldBe([
            "-hide_banner",
            "-ss", "3.3",
            "-i", _source,
            "-t", "0.699",
            "-map", "0:v",
            "-c:v", "libx264",
            "-preset", "medium",
            "-crf", "16",
            "-pix_fmt", "yuv420p",
            "-bsf:v", "h264_mp4toannexb",
            "-y",
            Temp(".trim-head.ts"),
        ]);
    }

    [Fact]
    public async Task StartCut_CopiesTheVideoFromTheKeyframeToTwoTenthsBeforeTheEndPoint()
    {
        // Act
        await _stub.CreateService().TrimAsync(_source, 3.3, 2.5, TestContext.Current.CancellationToken);

        // Assert
        IReadOnlyList<TrimStub.Call> calls = await TrimStub.ReadCallsAsync(_stub);
        calls.Single(c => c.IsFfmpeg && c.Output == Temp(".trim-rest.ts")).Arguments.ShouldBe([
            "-hide_banner",
            "-ss", "4",
            "-i", _source,
            "-t", "23.3",
            "-map", "0:v",
            "-c", "copy",
            "-bsf:v", "h264_mp4toannexb",
            "-y",
            Temp(".trim-rest.ts"),
        ]);
    }

    [Fact]
    public async Task StartCut_CutsSoundAndSubtitlesWithTheSeekAfterTheInput()
    {
        // Act
        await _stub.CreateService().TrimAsync(_source, 3.3, 2.5, TestContext.Current.CancellationToken);

        // Assert
        IReadOnlyList<TrimStub.Call> calls = await TrimStub.ReadCallsAsync(_stub);
        calls.Single(c => c.IsFfmpeg && c.Output == Temp(".trim-audio.mp4")).Arguments.ShouldBe([
            "-hide_banner", "-i", _source, "-map", "0:a", "-c", "copy", "-ss", "3.3", "-t", "24", "-y", Temp(".trim-audio.mp4"),
        ]);
        calls.Single(c => c.IsFfmpeg && c.Output == Temp(".trim-subtitles.mp4")).Arguments.ShouldBe([
            "-hide_banner", "-i", _source, "-map", "0:s", "-c", "copy", "-ss", "3.3", "-t", "24", "-y", Temp(".trim-subtitles.mp4"),
        ]);
    }

    [Fact]
    public async Task StartCut_JoinsHeadRestSoundAndSubtitlesKeepingTheSourceMetadata()
    {
        // Act
        await _stub.CreateService().TrimAsync(_source, 3.3, 2.5, TestContext.Current.CancellationToken);

        // Assert
        IReadOnlyList<TrimStub.Call> calls = await TrimStub.ReadCallsAsync(_stub);
        calls.Single(c => c.IsFfmpeg && c.Output == Temp(".trim-out.mp4")).Arguments.ShouldBe([
            "-hide_banner",
            "-i", $"concat:{Temp(".trim-head.ts")}|{Temp(".trim-rest.ts")}",
            "-i", Temp(".trim-audio.mp4"),
            "-i", Temp(".trim-subtitles.mp4"),
            "-i", _source,
            "-map", "0:v",
            "-map", "1:a",
            "-map", "2:s",
            "-c", "copy",
            "-map_metadata", "3",
            "-y",
            Temp(".trim-out.mp4"),
        ]);
    }

    [Fact]
    public async Task Success_ReplacesTheOriginalAndReportsTheSecondsRemoved()
    {
        // Act
        TrimOutcome outcome = await _stub.CreateService().TrimAsync(_source, 3.3, 2.5, TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBe(new TrimOutcome.Trimmed(3.3, 2.7));
        (await File.ReadAllTextAsync(_source, TestContext.Current.CancellationToken)).ShouldBe("trimmed");
        Directory.GetFiles(_stub.Directory, "episode.trim*").ShouldBeEmpty();
    }

    [Fact]
    public async Task Success_DecodesTenSecondsPastTheJoinAndFindsNoError()
    {
        // Act
        await _stub.CreateService().TrimAsync(_source, 3.3, 2.5, TestContext.Current.CancellationToken);

        // Assert
        IReadOnlyList<TrimStub.Call> calls = await TrimStub.ReadCallsAsync(_stub);
        calls.Single(c => c.IsFfmpeg && c.Output == "-").Arguments.ShouldBe([
            "-v", "error", "-i", Temp(".trim-out.mp4"), "-t", "10.7", "-f", "null", "-",
        ]);
    }

    [Fact]
    public async Task StartCutOnAKeyframe_SkipsTheReencodedHead()
    {
        // Arrange
        WriteStubFile("out-probe.json", TrimStub.Probe(duration: "23.300000"));

        // Act
        TrimOutcome outcome = await _stub.CreateService().TrimAsync(_source, 4.0, 2.5, TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<TrimOutcome.Trimmed>();
        IReadOnlyList<TrimStub.Call> calls = await TrimStub.ReadCallsAsync(_stub);
        calls.ShouldNotContain(c => c.Arguments.Contains("libx264"));
        calls.Single(c => c.IsFfmpeg && c.Output == Temp(".trim-out.mp4")).Arguments.Skip(1).Take(2).ShouldBe(["-i", Temp(".trim-rest.ts")]);
    }

    [Fact]
    public async Task OnlyAnEndCut_ReencodesNothingAndReadsNoKeyframes()
    {
        // Arrange
        WriteStubFile("out-probe.json", TrimStub.Probe(duration: "27.300000"));

        // Act
        TrimOutcome outcome = await _stub.CreateService().TrimAsync(_source, 0, 2.5, TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBe(new TrimOutcome.Trimmed(0, 2.7));
        IReadOnlyList<TrimStub.Call> calls = await TrimStub.ReadCallsAsync(_stub);
        calls.ShouldNotContain(c => c.Arguments.Contains("libx264"));
        calls.ShouldNotContain(c => c.Arguments.Contains("packet=pts_time,flags"));
    }

    [Fact]
    public async Task OnlyAStartCut_CopiesToTheEndOfTheFile()
    {
        // Arrange
        WriteStubFile("out-probe.json", TrimStub.Probe(duration: "26.700000"));

        // Act
        TrimOutcome outcome = await _stub.CreateService().TrimAsync(_source, 3.3, 0, TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBe(new TrimOutcome.Trimmed(3.3, 0));
        IReadOnlyList<TrimStub.Call> calls = await TrimStub.ReadCallsAsync(_stub);
        calls.Single(c => c.IsFfmpeg && c.Output == Temp(".trim-rest.ts")).Arguments.ShouldContain("26");
    }

    [Fact]
    public async Task OnlyAStartCutOnASourceThatRoundsUp_ReportsPositiveZeroEndCut()
    {
        // Arrange
        WriteStubFile("source-probe.json", TrimStub.Probe(duration: "60.000600"));
        WriteStubFile("out-probe.json", TrimStub.Probe(duration: "56.700000"));

        // Act
        TrimOutcome outcome = await _stub.CreateService().TrimAsync(_source, 3.3, 0, TestContext.Current.CancellationToken);

        // Assert
        TrimOutcome.Trimmed trimmed = outcome.ShouldBeOfType<TrimOutcome.Trimmed>();
        trimmed.StartCut.ShouldBe(3.3);
        trimmed.EndCut.ShouldBe(0);
        double.IsNegative(trimmed.EndCut).ShouldBeFalse();
    }

    [Fact]
    public async Task FileWithoutSubtitles_JoinsWithoutASubtitleInput()
    {
        // Arrange
        WriteStubFile("source-probe.json", TrimStub.Probe(subtitles: false));
        WriteStubFile("out-probe.json", TrimStub.Probe(subtitles: false, duration: "24.000000"));

        // Act
        TrimOutcome outcome = await _stub.CreateService().TrimAsync(_source, 3.3, 2.5, TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<TrimOutcome.Trimmed>();
        IReadOnlyList<TrimStub.Call> calls = await TrimStub.ReadCallsAsync(_stub);
        calls.ShouldNotContain(c => c.Output == Temp(".trim-subtitles.mp4"));
        List<string> join = [.. calls.Single(c => c.IsFfmpeg && c.Output == Temp(".trim-out.mp4")).Arguments];
        join.ShouldNotContain(Temp(".trim-subtitles.mp4"));
        join.ShouldNotContain("2:s");
        join.ShouldContain("-map_metadata");
        join[join.IndexOf("-map_metadata") + 1].ShouldBe("2");
    }

    [Fact]
    public async Task VideoThatIsNotH264_LeavesTheFileUntrimmed()
    {
        // Arrange
        WriteStubFile("source-probe.json", TrimStub.Probe(videoCodec: "hevc"));

        // Act
        TrimOutcome outcome = await _stub.CreateService().TrimAsync(_source, 3.3, 2.5, TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<TrimOutcome.Untrimmed>().Reason.ShouldContain("hevc");
        await AssertUntouchedAsync();
        (await TrimStub.ReadCallsAsync(_stub)).ShouldNotContain(c => c.IsFfmpeg);
    }

    [Fact]
    public async Task NextKeyframeAtTheEndCut_LeavesTheFileUntrimmed()
    {
        // Arrange
        WriteStubFile("packets.txt", "2.000000,K__\n27.300000,K__\n");

        // Act
        TrimOutcome outcome = await _stub.CreateService().TrimAsync(_source, 3.3, 2.5, TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<TrimOutcome.Untrimmed>().Reason.ShouldContain("keyframe");
        await AssertUntouchedAsync();
    }

    [Fact]
    public async Task NoKeyframeAfterTheStartCut_LeavesTheFileUntrimmed()
    {
        // Arrange
        WriteStubFile("packets.txt", "2.000000,K__\n3.000000,___\n");

        // Act
        TrimOutcome outcome = await _stub.CreateService().TrimAsync(_source, 3.3, 2.5, TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<TrimOutcome.Untrimmed>();
        await AssertUntouchedAsync();
    }

    [Theory]
    [InlineData("libx264")]
    [InlineData("0:a")]
    [InlineData("map_metadata")]
    public async Task FailedFfmpegCommand_LeavesTheFileUntrimmedAndDeletesTemporaryFiles(string failingCommand)
    {
        // Arrange
        WriteStubFile("fail-on.txt", failingCommand);

        // Act
        TrimOutcome outcome = await _stub.CreateService().TrimAsync(_source, 3.3, 2.5, TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<TrimOutcome.Untrimmed>();
        await AssertUntouchedAsync();
    }

    [Theory]
    [InlineData("0.060000", "0.000000", "24.040000")]
    [InlineData("0.000000", "-0.060000", "24.040000")]
    [InlineData("0.000000", "0.000000", "24.310000")]
    [InlineData("0.000000", "0.000000", "23.690000")]
    public async Task ResultCheckFails_LeavesTheFileUntrimmed(string videoStart, string audioStart, string duration)
    {
        // Arrange
        WriteStubFile("out-probe.json", TrimStub.Probe(videoStart: videoStart, audioStart: audioStart, duration: duration));

        // Act
        TrimOutcome outcome = await _stub.CreateService().TrimAsync(_source, 3.3, 2.5, TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<TrimOutcome.Untrimmed>();
        await AssertUntouchedAsync();
    }

    [Fact]
    public async Task ResultWithinTolerances_IsAccepted()
    {
        // Arrange
        WriteStubFile("out-probe.json", TrimStub.Probe(videoStart: "0.050000", audioStart: "-0.050000", duration: "24.300000"));

        // Act
        TrimOutcome outcome = await _stub.CreateService().TrimAsync(_source, 3.3, 2.5, TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<TrimOutcome.Trimmed>();
    }

    [Fact]
    public async Task DecodingPastTheJoinReportsAnError_LeavesTheFileUntrimmed()
    {
        // Arrange
        WriteStubFile("decode-errors.txt", "[h264 @ 0x1] error while decoding MB 3 4");

        // Act
        TrimOutcome outcome = await _stub.CreateService().TrimAsync(_source, 3.3, 2.5, TestContext.Current.CancellationToken);

        // Assert
        outcome.ShouldBeOfType<TrimOutcome.Untrimmed>().Reason.ShouldContain("error while decoding");
        await AssertUntouchedAsync();
    }

    [Fact]
    public async Task CommandRunningForTenMinutes_LeavesTheFileUntrimmed()
    {
        // Arrange
        WriteStubFile("wait-on.txt", "map_metadata");
        ManualTimeProvider time = new(DateTimeOffset.UnixEpoch);
        Task<TrimOutcome> trim = _stub.CreateService(time).TrimAsync(_source, 3.3, 2.5, TestContext.Current.CancellationToken);
        await StubFfmpeg.WaitForPidAsync(Path.Combine(_stub.Directory, "pid"));

        // Act
        time.Advance(TimeSpan.FromMinutes(10));

        // Assert
        (await trim).ShouldBeOfType<TrimOutcome.Untrimmed>();
        await AssertUntouchedAsync();
    }

    [Fact]
    public async Task CallerCancelled_PropagatesAndDeletesTemporaryFiles()
    {
        // Arrange
        WriteStubFile("wait-on.txt", "map_metadata");
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task<TrimOutcome> trim = _stub.CreateService().TrimAsync(_source, 3.3, 2.5, cts.Token);
        await StubFfmpeg.WaitForPidAsync(Path.Combine(_stub.Directory, "pid"));

        // Act
        await cts.CancelAsync();

        // Assert
        await Should.ThrowAsync<OperationCanceledException>(() => trim);
        await AssertUntouchedAsync();
    }

    private void WriteStubFile(string name, string content) =>
        File.WriteAllText(Path.Combine(_stub.Directory, name), content);

    private async Task AssertUntouchedAsync()
    {
        (await File.ReadAllTextAsync(_source, TestContext.Current.CancellationToken)).ShouldBe(Original);
        Directory.GetFiles(_stub.Directory, "episode.trim*").ShouldBeEmpty();
    }
}
