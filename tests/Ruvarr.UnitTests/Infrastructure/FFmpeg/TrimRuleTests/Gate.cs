using Ruvarr.Infrastructure.FFmpeg;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.FFmpeg.TrimRuleTests;

public sealed class Gate
{
    private const double Listed = 1719;

    [Theory]
    [InlineData(0.4)]
    [InlineData(0.99)]
    [InlineData(10.01)]
    public void SurplusOutsideOneToTenSeconds_CutsNothing(double surplus)
    {
        // Act
        TrimDecision decision = TrimRule.Decide(Listed, Listed + surplus, Leftovers.AtBothEnds);

        // Assert
        decision.CutsAnything.ShouldBeFalse();
        decision.SkipReason.ShouldBe(TrimSkipReason.SurplusOutOfRange);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(10.0)]
    public void SurplusOfExactlyOneOrTenSeconds_GoesOnToLookForCuts(double surplus)
    {
        // Act
        TrimDecision decision = TrimRule.Gate(Listed, Listed + surplus);

        // Assert
        decision.SkipReason.ShouldBeNull();
        decision.Surplus.ShouldBe(surplus);
    }

    [Fact]
    public void SurplusOfOneSecondFromDecimalSegmentLengths_GoesOnToLookForCuts()
    {
        // Act
        // 0.1 + 0.2 is 0.30000000000000004 in binary floating point, as EXTINF sums are.
        TrimDecision decision = TrimRule.Gate(Listed, Listed + 0.7 + 0.1 + 0.2);

        // Assert
        decision.SkipReason.ShouldBeNull();
    }

    [Fact]
    public void ListedLengthOfZero_CutsNothing()
    {
        // Act
        TrimDecision decision = TrimRule.Decide(0, 5, Leftovers.AtBothEnds);

        // Assert
        decision.CutsAnything.ShouldBeFalse();
    }

    [Fact]
    public void ListedLengthOfZeroWithLongStream_CutsNothingForNoListedLength()
    {
        // Act
        TrimDecision decision = TrimRule.Decide(0, 1800, Leftovers.AtBothEnds);

        // Assert
        decision.CutsAnything.ShouldBeFalse();
        decision.SkipReason.ShouldBe(TrimSkipReason.NoListedLength);
    }

    [Fact]
    public void ListedLengthOfWholeMinutes_CutsNothing()
    {
        // Act
        TrimDecision decision = TrimRule.Decide(1740, 1745, Leftovers.AtBothEnds);

        // Assert
        decision.CutsAnything.ShouldBeFalse();
        decision.SkipReason.ShouldBe(TrimSkipReason.ListedLengthIsWholeMinutes);
    }

    [Fact]
    public void UnknownStreamLength_CutsNothingAndHasNoSurplus()
    {
        // Act
        TrimDecision decision = TrimRule.Decide(Listed, null, Leftovers.AtBothEnds);

        // Assert
        decision.CutsAnything.ShouldBeFalse();
        decision.Surplus.ShouldBeNull();
        decision.SkipReason.ShouldBe(TrimSkipReason.UnknownStreamLength);
    }

    [Fact]
    public void StreamShorterThanSixteenSeconds_CutsNothing()
    {
        // Act
        TrimDecision decision = TrimRule.Decide(9.5, 15.9, Leftovers.AtBothEnds);

        // Assert
        decision.CutsAnything.ShouldBeFalse();
        decision.SkipReason.ShouldBe(TrimSkipReason.StreamTooShort);
    }

    [Fact]
    public void StreamOfSixteenSeconds_GoesOnToLookForCuts()
    {
        // Act
        TrimDecision decision = TrimRule.Gate(9.5, 16);

        // Assert
        decision.SkipReason.ShouldBeNull();
    }
}
