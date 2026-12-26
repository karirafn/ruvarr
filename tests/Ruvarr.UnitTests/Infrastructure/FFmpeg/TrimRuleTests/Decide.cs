using Ruvarr.Infrastructure.FFmpeg;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.FFmpeg.TrimRuleTests;

public sealed class Decide
{
    private const double Listed = 1719;

    [Fact]
    public void LeftoversAtBothEnds_CutsTheStartAtTheSceneCutAndTheEndFromTheSceneCut()
    {
        // Act
        TrimDecision decision = TrimRule.Decide(Listed, Listed + 5, Leftovers.AtBothEnds);

        // Assert
        decision.StartCut.ShouldBe(2.0);
        decision.EndCut.ShouldBe(2.0);
        decision.SkipReason.ShouldBeNull();
    }

    [Fact]
    public void StartCutBeyondSurplusPlusHalfSecond_IsDropped()
    {
        // Arrange
        EdgeMeasurements measurements = Leftovers.AtBothEnds with { EndSilences = [] };

        // Act
        TrimDecision decision = TrimRule.Decide(Listed, Listed + 1.4, measurements);

        // Assert
        decision.StartCut.ShouldBeNull();
        decision.SkipReason.ShouldBe(TrimSkipReason.NoLeftoverFound);
    }

    [Fact]
    public void StartCutAtSurplusPlusHalfSecond_IsKept()
    {
        // Arrange
        EdgeMeasurements measurements = Leftovers.AtBothEnds with { EndSilences = [] };

        // Act
        TrimDecision decision = TrimRule.Decide(Listed, Listed + 1.5, measurements);

        // Assert
        decision.StartCut.ShouldBe(2.0);
    }

    [Fact]
    public void MovingPictureBeforeStartCut_IsNotCut()
    {
        // Arrange
        EdgeMeasurements measurements = Leftovers.AtBothEnds with { StartMotion = 1.01 };

        // Act
        TrimDecision decision = TrimRule.Decide(Listed, Listed + 5, measurements);

        // Assert
        decision.StartCut.ShouldBeNull();
        decision.EndCut.ShouldBe(2.0);
    }

    [Fact]
    public void UnknownMotionBeforeStartCut_IsNotCut()
    {
        // Arrange
        EdgeMeasurements measurements = Leftovers.AtBothEnds with { StartMotion = null };

        // Act
        TrimDecision decision = TrimRule.Decide(Listed, Listed + 5, measurements);

        // Assert
        decision.StartCut.ShouldBeNull();
    }

    [Fact]
    public void SceneCutBeforeFifteenHundredthsOfASecond_IsNotAStartCandidate()
    {
        // Act
        double? candidate = TrimRule.FindStartCandidate([new Silence(0, 0.5)], [0.1, 0.9]);

        // Assert
        candidate.ShouldBe(0.9);
    }

    [Fact]
    public void SceneCutOutsideFirstSilenceWindow_IsNotAStartCandidate()
    {
        // Act
        double? candidate = TrimRule.FindStartCandidate([new Silence(3.0, 4.0)], [2.4, 5.1]);

        // Assert
        candidate.ShouldBeNull();
    }

    [Fact]
    public void NoSilence_FindsNoCut()
    {
        // Arrange
        EdgeMeasurements measurements = Leftovers.AtBothEnds with { StartSilences = [], EndSilences = [] };

        // Act
        TrimDecision decision = TrimRule.Decide(Listed, Listed + 5, measurements);

        // Assert
        decision.CutsAnything.ShouldBeFalse();
        decision.SkipReason.ShouldBe(TrimSkipReason.NoLeftoverFound);
    }

    [Fact]
    public void EndSceneCutAtOrAfterSevenPointEightFiveSeconds_IsNotAnEndCut()
    {
        // Arrange
        EdgeMeasurements measurements = Leftovers.AtBothEnds with { EndSceneCuts = [7.85], EndSilences = [new Silence(7.0, 7.9)] };

        // Act
        TrimDecision decision = TrimRule.Decide(Listed, Listed + 5, measurements);

        // Assert
        decision.EndCut.ShouldBeNull();
    }

    [Fact]
    public void EndCutLongerThanSurplusPlusHalfSecond_IsDropped()
    {
        // Arrange
        EdgeMeasurements measurements = Leftovers.AtBothEnds with { StartSilences = [] };

        // Act
        TrimDecision decision = TrimRule.Decide(Listed, Listed + 1.4, measurements);

        // Assert
        decision.EndCut.ShouldBeNull();
    }

    [Fact]
    public void EndCut_UsesTheLastSilenceWithANearbySceneCut()
    {
        // Arrange
        EdgeMeasurements measurements = Leftovers.AtBothEnds with
        {
            EndSceneCuts = [3.0, 5.9, 6.2],
            EndSilences = [new Silence(1.0, 3.1), new Silence(5.0, 6.1), new Silence(7.0, 7.9)],
        };

        // Act
        TrimDecision decision = TrimRule.Decide(Listed, Listed + 5, measurements);

        // Assert
        decision.EndCut.ShouldBe(1.8);
    }

    [Fact]
    public void BothCutsTogetherBeyondSurplusPlusHalfSecond_DropsBoth()
    {
        // Act
        TrimDecision decision = TrimRule.Decide(Listed, Listed + 3.4, Leftovers.AtBothEnds);

        // Assert
        decision.StartCut.ShouldBeNull();
        decision.EndCut.ShouldBeNull();
        decision.SkipReason.ShouldBe(TrimSkipReason.CutsExceedSurplus);
    }
}
