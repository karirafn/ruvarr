using Ruvarr.Infrastructure.FFmpeg;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.FFmpeg;

public sealed class MotionMedianTests
{
    [Fact]
    public void Before_DropsTheFirstFrameAndTakesTheMedianOfTheRest()
    {
        // Arrange
        FrameMotion[] frames = [new(0.00, 50), new(0.04, 3), new(0.08, 1), new(0.12, 2)];

        // Act & Assert
        MotionMedian.Before(frames, cut: 1.0).ShouldBe(2);
    }

    [Fact]
    public void Before_EvenCount_AveragesTheTwoMiddleValues()
    {
        // Arrange
        FrameMotion[] frames = [new(0.00, 50), new(0.04, 4), new(0.08, 1), new(0.12, 2), new(0.16, 9)];

        // Act & Assert
        MotionMedian.Before(frames, cut: 1.0).ShouldBe(3);
    }

    [Fact]
    public void Before_LeavesOutFramesFromTwoHundredthsBeforeTheCut()
    {
        // Arrange
        FrameMotion[] frames = [new(0.00, 0), new(0.04, 1), new(0.08, 1), new(0.12, 1), new(0.98, 40), new(1.00, 40)];

        // Act & Assert
        MotionMedian.Before(frames, cut: 1.0).ShouldBe(1);
    }

    [Fact]
    public void Before_FewerThanThreeFramesLeft_ReturnsNull()
    {
        // Arrange
        FrameMotion[] frames = [new(0.00, 0), new(0.04, 1), new(0.08, 1), new(0.12, 1)];

        // Act & Assert
        MotionMedian.Before(frames, cut: 0.13).ShouldBeNull();
    }
}
