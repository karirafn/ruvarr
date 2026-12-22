using System.Diagnostics;

using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Testing.Time;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.FFmpeg.FfmpegServiceTests;

public sealed class DownloadAsync
{
    private static readonly Uri StreamUri = new("https://example.test/playlist.m3u8");

    [Fact]
    public async Task NonZeroExit_ThrowsWithExitCodeAndLastTwentyNonEmptyStderrLines()
    {
        // Arrange
        using StubFfmpeg stub = new("""
            i=1
            while [ $i -le 25 ]; do
              echo "line $i" >&2
              echo "" >&2
              i=$((i + 1))
            done
            exit 228
            """);
        FfmpegService sut = stub.CreateService();
        string expectedMessage = "FFmpeg exited with code 228:"
            + string.Concat(Enumerable.Range(6, 20).Select(i => Environment.NewLine + $"line {i}"));

        // Act
        FfmpegProcessException exception = await Should.ThrowAsync<FfmpegProcessException>(
            () => sut.DownloadAsync(StreamUri, Path.Combine(stub.Directory, "out.mp4"), "Title", cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        exception.ExitCode.ShouldBe(228);
        exception.Message.ShouldBe(expectedMessage);
    }

    [Fact]
    public async Task ZeroExit_ReportsProgressParsedFromStderr()
    {
        // Arrange
        using StubFfmpeg stub = new("""
            echo "  Duration: 00:00:10.00, start: 0.000000, bitrate: 800 kb/s" >&2
            echo "frame=  100 fps=0.0 q=-1.0 size=     512kB time=00:00:05.00 bitrate= 838.9kbits/s speed=10x" >&2
            exit 0
            """);
        FfmpegService sut = stub.CreateService();
        RecordingProgress progress = new();

        // Act
        await sut.DownloadAsync(StreamUri, Path.Combine(stub.Directory, "out.mp4"), "Title", progress, TestContext.Current.CancellationToken);

        // Assert
        FfmpegProgressData reported = progress.Reports.ShouldHaveSingleItem();
        reported.BytesDownloaded.ShouldBe(512 * 1024);
        reported.Time.ShouldBe(TimeSpan.FromSeconds(5));
        reported.EstimatedTotalBytes.ShouldBe(1_000_000);
    }

    [Fact]
    public async Task ZeroExitWithSkippedSegments_ThrowsOnceWithLineCount()
    {
        // Arrange
        using StubFfmpeg stub = new("""
            echo "[hls @ 0x1] Segment 6 of playlist 0 failed too many times, skipping" >&2
            echo "[hls @ 0x1] Segment 7 of playlist 0 failed too many times, skipping" >&2
            exit 0
            """);
        FfmpegService sut = stub.CreateService();

        // Act
        FfmpegSegmentLossException exception = await Should.ThrowAsync<FfmpegSegmentLossException>(
            () => sut.DownloadAsync(StreamUri, Path.Combine(stub.Directory, "out.mp4"), "Title", cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        exception.ShouldNotBeAssignableTo<OperationCanceledException>();
        exception.SkippedSegmentLineCount.ShouldBe(2);
        exception.Message.ShouldContain("2 lost stream segment line(s)");
    }

    [Fact]
    public async Task ZeroExitWithPrematureStreamEnd_Throws()
    {
        // Arrange
        using StubFfmpeg stub = new("""
            echo "[http @ 0x1] Stream ends prematurely at 46874, should be 140624" >&2
            exit 0
            """);
        FfmpegService sut = stub.CreateService();

        // Act
        FfmpegSegmentLossException exception = await Should.ThrowAsync<FfmpegSegmentLossException>(
            () => sut.DownloadAsync(StreamUri, Path.Combine(stub.Directory, "out.mp4"), "Title", new RecordingProgress(), TestContext.Current.CancellationToken));

        // Assert
        exception.SkippedSegmentLineCount.ShouldBe(1);
    }

    [Fact]
    public async Task ZeroExitWithOnlyWarnings_Succeeds()
    {
        // Arrange
        using StubFfmpeg stub = new("""
            echo "[aac @ 0x1] Packet corrupt (stream = 1, dts = 123)." >&2
            exit 0
            """);
        FfmpegService sut = stub.CreateService();

        // Act
        Task act = sut.DownloadAsync(StreamUri, Path.Combine(stub.Directory, "out.mp4"), "Title", cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        await Should.NotThrowAsync(() => act);
    }

    [Fact]
    public async Task NonZeroExitWithSkippedSegments_ThrowsExitCodeException()
    {
        // Arrange
        using StubFfmpeg stub = new("""
            echo "[hls @ 0x1] Segment 6 of playlist 0 failed too many times, skipping" >&2
            exit 8
            """);
        FfmpegService sut = stub.CreateService();

        // Act
        FfmpegProcessException exception = await Should.ThrowAsync<FfmpegProcessException>(
            () => sut.DownloadAsync(StreamUri, Path.Combine(stub.Directory, "out.mp4"), "Title", cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        exception.ExitCode.ShouldBe(8);
    }

    [Fact]
    public async Task CancelledWhileRunning_KillsProcessAndThrowsOperationCanceled()
    {
        // Arrange
        using StubFfmpeg stub = new("""
            echo $$ > "$(dirname "$0")/pid"
            exec sleep 30
            """);
        FfmpegService sut = stub.CreateService();
        string pidPath = Path.Combine(stub.Directory, "pid");
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        Task download = sut.DownloadAsync(StreamUri, Path.Combine(stub.Directory, "out.mp4"), "Title", cancellationToken: cts.Token);
        int pid = await WaitForPidAsync(pidPath);

        // Act
        await cts.CancelAsync();

        // Assert
        Exception exception = await Should.ThrowAsync<Exception>(() => download);
        exception.ShouldBeAssignableTo<OperationCanceledException>();
        (await HasExitedAsync(pid)).ShouldBeTrue();
    }

    [Fact]
    public async Task OutputNotGrownForStallLimit_KillsProcessAndThrowsTimeout()
    {
        // Arrange
        using StubFfmpeg stub = new("""
            printf 'partial' > "$(dirname "$0")/out.mp4"
            echo $$ > "$(dirname "$0")/pid"
            exec sleep 30
            """);
        ManualTimeProvider time = new(DateTimeOffset.UnixEpoch);
        FfmpegService sut = stub.CreateService(time);
        Task download = sut.DownloadAsync(StreamUri, Path.Combine(stub.Directory, "out.mp4"), "Title", cancellationToken: TestContext.Current.CancellationToken);
        int pid = await WaitForPidAsync(Path.Combine(stub.Directory, "pid"));

        // Act
        time.Advance(TimeSpan.FromMinutes(6));

        // Assert
        TimeoutException exception = await Should.ThrowAsync<TimeoutException>(() => download);
        exception.Message.ShouldBe("FFmpeg output has not grown for 5 minutes; download stopped.");
        (await HasExitedAsync(pid)).ShouldBeTrue();
    }

    [Fact]
    public async Task OutputNeverCreatedWithinStallLimit_ThrowsTimeout()
    {
        // Arrange
        using StubFfmpeg stub = new("""
            echo $$ > "$(dirname "$0")/pid"
            exec sleep 30
            """);
        ManualTimeProvider time = new(DateTimeOffset.UnixEpoch);
        FfmpegService sut = stub.CreateService(time);
        Task download = sut.DownloadAsync(StreamUri, Path.Combine(stub.Directory, "out.mp4"), "Title", cancellationToken: TestContext.Current.CancellationToken);
        await WaitForPidAsync(Path.Combine(stub.Directory, "pid"));

        // Act
        time.Advance(TimeSpan.FromMinutes(5));

        // Assert
        await Should.ThrowAsync<TimeoutException>(() => download);
    }

    [Fact]
    public async Task OutputKeepsGrowingPastStallLimit_IsNotStopped()
    {
        // Arrange
        using StubFfmpeg stub = new("""
            echo $$ > "$(dirname "$0")/pid"
            while [ ! -f "$(dirname "$0")/done" ]; do sleep 0.05; done
            exit 0
            """);
        ManualTimeProvider time = new(DateTimeOffset.UnixEpoch);
        FfmpegService sut = stub.CreateService(time);
        string outputPath = Path.Combine(stub.Directory, "out.mp4");
        Task download = sut.DownloadAsync(StreamUri, outputPath, "Title", cancellationToken: TestContext.Current.CancellationToken);
        await WaitForPidAsync(Path.Combine(stub.Directory, "pid"));

        // Act
        for (int i = 0; i < 5; i++)
        {
            await File.AppendAllTextAsync(outputPath, "segment", TestContext.Current.CancellationToken);
            time.Advance(TimeSpan.FromMinutes(4));
        }

        await File.WriteAllTextAsync(Path.Combine(stub.Directory, "done"), "", TestContext.Current.CancellationToken);

        // Assert
        await Should.NotThrowAsync(() => download);
    }

    [Fact]
    public async Task CallerCancelledAndStalled_ThrowsOperationCanceledNotTimeout()
    {
        // Arrange
        using StubFfmpeg stub = new("""
            echo $$ > "$(dirname "$0")/pid"
            exec sleep 30
            """);
        ManualTimeProvider time = new(DateTimeOffset.UnixEpoch);
        FfmpegService sut = stub.CreateService(time);
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task download = sut.DownloadAsync(StreamUri, Path.Combine(stub.Directory, "out.mp4"), "Title", cancellationToken: cts.Token);
        await WaitForPidAsync(Path.Combine(stub.Directory, "pid"));

        // Act
        await cts.CancelAsync();
        time.Advance(TimeSpan.FromMinutes(6));

        // Assert
        Exception exception = await Should.ThrowAsync<Exception>(() => download);
        exception.ShouldBeAssignableTo<OperationCanceledException>();
    }

    private static async Task<int> WaitForPidAsync(string pidPath)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (File.Exists(pidPath) && int.TryParse(await File.ReadAllTextAsync(pidPath), out int pid))
            {
                return pid;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("The stub ffmpeg did not start.");
    }

    private static async Task<bool> HasExitedAsync(int pid)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (!await IsRunningAsync(pid))
            {
                return true;
            }

            await Task.Delay(20);
        }

        return false;
    }

    private static async Task<bool> IsRunningAsync(int pid)
    {
        try
        {
            string stat = await File.ReadAllTextAsync($"/proc/{pid}/stat");
            return !stat.Contains(") Z ", StringComparison.Ordinal);
        }
        catch (IOException)
        {
            // The /proc entry vanishes once the process is reaped, which can happen mid-read and surfaces as ESRCH.
            return false;
        }
    }

    private sealed class RecordingProgress : IProgress<FfmpegProgressData>
    {
        public List<FfmpegProgressData> Reports { get; } = [];

        public void Report(FfmpegProgressData value) => Reports.Add(value);
    }
}
