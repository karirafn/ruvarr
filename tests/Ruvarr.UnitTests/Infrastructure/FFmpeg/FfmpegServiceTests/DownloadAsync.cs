using System.Diagnostics;

using Ruvarr.Infrastructure.FFmpeg;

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
            if (!File.Exists($"/proc/{pid}/stat") || (await File.ReadAllTextAsync($"/proc/{pid}/stat")).Contains(") Z ", StringComparison.Ordinal))
            {
                return true;
            }

            await Task.Delay(20);
        }

        return false;
    }

    private sealed class RecordingProgress : IProgress<FfmpegProgressData>
    {
        public List<FfmpegProgressData> Reports { get; } = [];

        public void Report(FfmpegProgressData value) => Reports.Add(value);
    }
}
