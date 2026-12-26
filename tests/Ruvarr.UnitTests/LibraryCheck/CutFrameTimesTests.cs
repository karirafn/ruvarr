using Ruvarr.LibraryCheck;

using Shouldly;

namespace Ruvarr.UnitTests.LibraryCheck;

public sealed class CutFrameTimesTests
{
    private const double Tolerance = 1e-9;

    [Fact]
    public void StartCut_IsShownFrom06BeforeAnd07AfterIt()
    {
        // Act
        FrameTimes times = CutFrameTimes.OfStart(2.0);

        // Assert
        times.Removed.ShouldBe(1.4, Tolerance);
        times.Kept.ShouldBe(2.7, Tolerance);
    }

    [Fact]
    public void StartCutCloseToTheStart_IsNeverShownFromBeforeZero()
    {
        // Act
        FrameTimes times = CutFrameTimes.OfStart(0.3);

        // Assert
        times.Removed.ShouldBe(0);
        times.Kept.ShouldBe(1.0, Tolerance);
    }

    [Fact]
    public void EndCut_IsShownFrom09BeforeAnd08AfterItsPointInTheEndWindow()
    {
        // Act: 3 s removed puts the cut 5 s into the 8 s end window.
        FrameTimes times = CutFrameTimes.OfEnd(3.0);

        // Assert
        times.Kept.ShouldBe(4.1, Tolerance);
        times.Removed.ShouldBe(5.8, Tolerance);
    }

    [Fact]
    public void EndCutCloseToTheEnd_IsShownFromPastTheWindowSoTheLastFrameIsUsed()
    {
        // Act
        FrameTimes times = CutFrameTimes.OfEnd(0.15);

        // Assert
        times.Removed.ShouldBe(8.65, Tolerance);
    }

    [Fact]
    public void EndCutAsLongAsTheWindow_IsNeverShownFromBeforeZero() =>
        CutFrameTimes.OfEnd(8).Kept.ShouldBe(0);
}
