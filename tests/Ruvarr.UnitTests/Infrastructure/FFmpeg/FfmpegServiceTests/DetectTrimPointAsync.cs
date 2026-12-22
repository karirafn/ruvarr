using Ruvarr.Infrastructure.FFmpeg;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.FFmpeg.FfmpegServiceTests;

public sealed class DetectTrimPointAsync
{
    private const string SilencePass = """
        echo "[silencedetect @ 0x55d0c8f0a2c0] silence_start: 0.5" >&2
        echo "[silencedetect @ 0x55d0c8f0a2c0] silence_end: 2 | silence_duration: 1.5" >&2
        exit 0
        """;

    private const string ScenePass = """
        echo "frame:0    pts:53760   pts_time:2.1"
        echo "lavfi.scene_score=0.540000"
        exit 0
        """;

    [Fact]
    public async Task SilencePassExitsNonZero_Throws()
    {
        // Arrange
        using StubFfmpeg stub = new(PassScript(silencePass: "echo 'Invalid data found' >&2; exit 1", scenePass: ScenePass));
        FfmpegService sut = stub.CreateService();

        // Act
        FfmpegProcessException exception = await Should.ThrowAsync<FfmpegProcessException>(
            () => sut.DetectTrimPointAsync(Path.Combine(stub.Directory, "episode.mp4"), TestContext.Current.CancellationToken));

        // Assert
        exception.ExitCode.ShouldBe(1);
    }

    [Fact]
    public async Task ScenePassExitsNonZero_ThrowsWithItsStderr()
    {
        // Arrange
        using StubFfmpeg stub = new(PassScript(silencePass: SilencePass, scenePass: "echo 'Invalid data found' >&2; exit 183"));
        FfmpegService sut = stub.CreateService();

        // Act
        FfmpegProcessException exception = await Should.ThrowAsync<FfmpegProcessException>(
            () => sut.DetectTrimPointAsync(Path.Combine(stub.Directory, "episode.mp4"), TestContext.Current.CancellationToken));

        // Assert
        exception.ExitCode.ShouldBe(183);
        exception.Message.ShouldEndWith(Environment.NewLine + "Invalid data found");
    }

    [Fact]
    public async Task BothPassesExitZero_ReturnsSceneChangeInSilenceWindow()
    {
        // Arrange
        using StubFfmpeg stub = new(PassScript(silencePass: SilencePass, scenePass: ScenePass));
        FfmpegService sut = stub.CreateService();

        // Act
        TimeSpan? trimPoint = await sut.DetectTrimPointAsync(Path.Combine(stub.Directory, "episode.mp4"), TestContext.Current.CancellationToken);

        // Assert
        trimPoint.ShouldBe(TimeSpan.FromSeconds(2.1));
    }

    private static string PassScript(string silencePass, string scenePass) => $"""
        case "$*" in
          *silencedetect*)
        {silencePass}
            ;;
          *)
        {scenePass}
            ;;
        esac
        """;
}
