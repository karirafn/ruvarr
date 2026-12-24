using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Testing.Time;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.FFmpeg.FfmpegServiceTests;

public sealed class EmbedSubtitlesAsync
{
    private const string RecordArgumentsAndWriteToOutput = """
        for arg; do printf '%s\n' "$arg"; done > "$(dirname "$0")/args"
        for output; do :; done
        printf 'embedded' > "$output"
        """;

    private const string WaitUntilKilled = """
        for output; do :; done
        printf 'partial' > "$output"
        echo $$ > "$(dirname "$0")/pid"
        exec sleep 30
        """;

    private static readonly Uri SubtitlesUri = new("https://example.test/subtitles.mp4");
    private static readonly byte[] OriginalBytes = [1, 2, 3, 4];

    [Fact]
    public async Task ZeroExit_PassesBothInputsBeforeMapCodecAndLanguageOptions()
    {
        // Arrange
        using StubFfmpeg stub = new(RecordArgumentsAndWriteToOutput + "\nexit 0");
        FfmpegService sut = stub.CreateService();
        string filePath = await CreateDownloadedFileAsync(stub);

        // Act
        await sut.EmbedSubtitlesAsync(filePath, SubtitlesUri, TestContext.Current.CancellationToken);

        // Assert
        string[] arguments = await File.ReadAllLinesAsync(Path.Combine(stub.Directory, "args"), TestContext.Current.CancellationToken);
        arguments.ShouldBe([
            "-i", filePath,
            "-i", SubtitlesUri.ToString(),
            "-map", "0",
            "-map", "1:s:0",
            "-c", "copy",
            "-c:s", "mov_text",
            "-metadata:s:s:0", "language=isl",
            "-y",
            "-hide_banner",
            Path.Combine(stub.Directory, "episode.tmp.mp4"),
        ]);
    }

    [Fact]
    public async Task ZeroExit_ReplacesDownloadedFileWithOutput()
    {
        // Arrange
        using StubFfmpeg stub = new(RecordArgumentsAndWriteToOutput + "\nexit 0");
        FfmpegService sut = stub.CreateService();
        string filePath = await CreateDownloadedFileAsync(stub);

        // Act
        await sut.EmbedSubtitlesAsync(filePath, SubtitlesUri, TestContext.Current.CancellationToken);

        // Assert
        (await File.ReadAllTextAsync(filePath, TestContext.Current.CancellationToken)).ShouldBe("embedded");
        System.IO.Directory.GetFiles(stub.Directory, "episode.tmp*").ShouldBeEmpty();
    }

    [Fact]
    public async Task NonZeroExit_ThrowsAndLeavesDownloadedFileUnchanged()
    {
        // Arrange
        using StubFfmpeg stub = new(RecordArgumentsAndWriteToOutput + "\nexit 1");
        FfmpegService sut = stub.CreateService();
        string filePath = await CreateDownloadedFileAsync(stub);

        // Act
        FfmpegProcessException exception = await Should.ThrowAsync<FfmpegProcessException>(
            () => sut.EmbedSubtitlesAsync(filePath, SubtitlesUri, TestContext.Current.CancellationToken));

        // Assert
        exception.ExitCode.ShouldBe(1);
        (await File.ReadAllBytesAsync(filePath, TestContext.Current.CancellationToken)).ShouldBe(OriginalBytes);
    }

    [Fact]
    public async Task NonZeroExit_DeletesTemporaryFile()
    {
        // Arrange
        using StubFfmpeg stub = new(RecordArgumentsAndWriteToOutput + "\nexit 1");
        FfmpegService sut = stub.CreateService();
        string filePath = await CreateDownloadedFileAsync(stub);

        // Act
        await Should.ThrowAsync<FfmpegProcessException>(
            () => sut.EmbedSubtitlesAsync(filePath, SubtitlesUri, TestContext.Current.CancellationToken));

        // Assert
        System.IO.Directory.GetFiles(stub.Directory, "episode.tmp*").ShouldBeEmpty();
    }

    [Fact]
    public async Task RunningForTenMinutes_KillsProcessAndThrowsTimeout()
    {
        // Arrange
        using StubFfmpeg stub = new(WaitUntilKilled);
        ManualTimeProvider time = new(DateTimeOffset.UnixEpoch);
        FfmpegService sut = stub.CreateService(time);
        string filePath = await CreateDownloadedFileAsync(stub);
        Task embed = sut.EmbedSubtitlesAsync(filePath, SubtitlesUri, TestContext.Current.CancellationToken);
        int pid = await StubFfmpeg.WaitForPidAsync(Path.Combine(stub.Directory, "pid"));

        // Act
        time.Advance(TimeSpan.FromMinutes(10));

        // Assert
        await Should.ThrowAsync<TimeoutException>(() => embed);
        (await StubFfmpeg.HasExitedAsync(pid)).ShouldBeTrue();
        (await File.ReadAllBytesAsync(filePath, TestContext.Current.CancellationToken)).ShouldBe(OriginalBytes);
        System.IO.Directory.GetFiles(stub.Directory, "episode.tmp*").ShouldBeEmpty();
    }

    [Fact]
    public async Task RunningUnderTenMinutes_IsNotStopped()
    {
        // Arrange
        using StubFfmpeg stub = new("""
            echo $$ > "$(dirname "$0")/pid"
            while [ ! -f "$(dirname "$0")/done" ]; do sleep 0.05; done
            for output; do :; done
            printf 'embedded' > "$output"
            exit 0
            """);
        ManualTimeProvider time = new(DateTimeOffset.UnixEpoch);
        FfmpegService sut = stub.CreateService(time);
        string filePath = await CreateDownloadedFileAsync(stub);
        Task embed = sut.EmbedSubtitlesAsync(filePath, SubtitlesUri, TestContext.Current.CancellationToken);
        await StubFfmpeg.WaitForPidAsync(Path.Combine(stub.Directory, "pid"));

        // Act
        time.Advance(TimeSpan.FromMinutes(9));
        await File.WriteAllTextAsync(Path.Combine(stub.Directory, "done"), "", TestContext.Current.CancellationToken);

        // Assert
        await Should.NotThrowAsync(() => embed);
    }

    [Fact]
    public async Task CallerCancelled_ThrowsOperationCanceledNotTimeout()
    {
        // Arrange
        using StubFfmpeg stub = new(WaitUntilKilled);
        ManualTimeProvider time = new(DateTimeOffset.UnixEpoch);
        FfmpegService sut = stub.CreateService(time);
        string filePath = await CreateDownloadedFileAsync(stub);
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task embed = sut.EmbedSubtitlesAsync(filePath, SubtitlesUri, cts.Token);
        await StubFfmpeg.WaitForPidAsync(Path.Combine(stub.Directory, "pid"));

        // Act
        await cts.CancelAsync();
        time.Advance(TimeSpan.FromMinutes(10));

        // Assert
        Exception exception = await Should.ThrowAsync<Exception>(() => embed);
        exception.ShouldBeAssignableTo<OperationCanceledException>();
        exception.ShouldNotBeOfType<TimeoutException>();
    }

    private static async Task<string> CreateDownloadedFileAsync(StubFfmpeg stub)
    {
        string filePath = Path.Combine(stub.Directory, "episode.mp4");
        await File.WriteAllBytesAsync(filePath, OriginalBytes, TestContext.Current.CancellationToken);
        return filePath;
    }
}
