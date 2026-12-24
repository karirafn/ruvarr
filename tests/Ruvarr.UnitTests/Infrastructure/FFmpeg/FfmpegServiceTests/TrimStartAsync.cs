using Ruvarr.Infrastructure.FFmpeg;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.FFmpeg.FfmpegServiceTests;

public sealed class TrimStartAsync
{
    private const string WriteToOutputArgument = """
        for output; do :; done
        printf 'trimmed' > "$output"
        """;

    private static readonly byte[] OriginalBytes = [1, 2, 3, 4];

    [Fact]
    public async Task NonZeroExit_ThrowsAndLeavesDownloadedFileUnchanged()
    {
        // Arrange
        using StubFfmpeg stub = new(WriteToOutputArgument + "\nexit 1");
        FfmpegService sut = stub.CreateService();
        string filePath = Path.Combine(stub.Directory, "episode.mp4");
        await File.WriteAllBytesAsync(filePath, OriginalBytes, TestContext.Current.CancellationToken);

        // Act
        FfmpegProcessException exception = await Should.ThrowAsync<FfmpegProcessException>(
            () => sut.TrimStartAsync(filePath, TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));

        // Assert
        exception.ExitCode.ShouldBe(1);
        (await File.ReadAllBytesAsync(filePath, TestContext.Current.CancellationToken)).ShouldBe(OriginalBytes);
    }

    [Fact]
    public async Task NonZeroExit_DeletesTemporaryTrimFile()
    {
        // Arrange
        using StubFfmpeg stub = new(WriteToOutputArgument + "\nexit 1");
        FfmpegService sut = stub.CreateService();
        string filePath = Path.Combine(stub.Directory, "episode.mp4");
        await File.WriteAllBytesAsync(filePath, OriginalBytes, TestContext.Current.CancellationToken);

        // Act
        await Should.ThrowAsync<FfmpegProcessException>(
            () => sut.TrimStartAsync(filePath, TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));

        // Assert
        System.IO.Directory.GetFiles(stub.Directory, "episode.tmp*").ShouldBeEmpty();
    }

    [Fact]
    public async Task ZeroExit_ReplacesDownloadedFileWithTrimmedOutput()
    {
        // Arrange
        using StubFfmpeg stub = new(WriteToOutputArgument + "\nexit 0");
        FfmpegService sut = stub.CreateService();
        string filePath = Path.Combine(stub.Directory, "episode.mp4");
        await File.WriteAllBytesAsync(filePath, OriginalBytes, TestContext.Current.CancellationToken);

        // Act
        await sut.TrimStartAsync(filePath, TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        // Assert
        (await File.ReadAllTextAsync(filePath, TestContext.Current.CancellationToken)).ShouldBe("trimmed");
        System.IO.Directory.GetFiles(stub.Directory, "episode.tmp*").ShouldBeEmpty();
    }

    [Fact]
    public async Task ZeroExit_MapsEveryInputStream()
    {
        // Arrange
        using StubFfmpeg stub = new("""
            for arg; do printf '%s\n' "$arg"; done > "$(dirname "$0")/args"
            """ + "\n" + WriteToOutputArgument + "\nexit 0");
        FfmpegService sut = stub.CreateService();
        string filePath = Path.Combine(stub.Directory, "episode.mp4");
        await File.WriteAllBytesAsync(filePath, OriginalBytes, TestContext.Current.CancellationToken);

        // Act
        await sut.TrimStartAsync(filePath, TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        // Assert
        string[] arguments = await File.ReadAllLinesAsync(Path.Combine(stub.Directory, "args"), TestContext.Current.CancellationToken);
        arguments.ShouldBe([
            "-i", filePath,
            "-map", "0",
            "-c", "copy",
            "-y",
            "-hide_banner",
            "-ss", "2",
            Path.Combine(stub.Directory, "episode.tmp.mp4"),
        ]);
    }
}
