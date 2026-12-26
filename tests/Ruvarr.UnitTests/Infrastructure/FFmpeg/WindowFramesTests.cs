using Ruvarr.Infrastructure.FFmpeg;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.FFmpeg;

public sealed class WindowFramesTests
{
    private static readonly WindowFrames Frames = new([.. Enumerable.Range(0, 80).Select(i => $"{i:000}.jpg")]);

    [Theory]
    [InlineData(0, "000.jpg")]
    [InlineData(1.0, "010.jpg")]
    [InlineData(2.04, "020.jpg")]
    [InlineData(2.06, "021.jpg")]
    public void Time_GivesTheNearestFrame(double seconds, string expected) =>
        Frames.Nearest(seconds).ShouldBe(expected);

    [Fact]
    public void TimePastTheWindow_GivesTheLastFrame() =>
        Frames.Nearest(8.5).ShouldBe("079.jpg");

    [Fact]
    public void NoFrames_GivesNone() =>
        WindowFrames.None.Nearest(1).ShouldBeNull();
}
