using Ruvarr.Infrastructure.FFmpeg;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.FFmpeg.TrimRuleTests;

public sealed class MeasuredEpisodes
{
    private const double Tolerance = 0.01;

    public static TheoryData<string, string> Episodes()
    {
        TheoryData<string, string> data = [];
        foreach (TrimMeasurementsFixture.Entry entry in TrimMeasurementsFixture.Entries)
        {
            data.Add(entry.Program, entry.Title);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Episodes))]
    public void Decide_ReturnsTheExpectedCuts(string program, string title)
    {
        // Arrange
        TrimMeasurementsFixture.Entry entry = TrimMeasurementsFixture.Find(program, title);

        // Act
        TrimDecision decision = TrimRule.Decide(entry.ListedSeconds, entry.StreamSeconds, entry.ToMeasurements());

        // Assert
        AssertCut(decision.StartCut, entry.Expected.StartCut, "start");
        AssertCut(decision.EndCut, entry.Expected.EndCut, "end");
    }

    [Fact]
    public void Decide_KarlaOgRegnbogaskolinnNaeturgisting_DoesNotCutTheShowsMovingOpening()
    {
        // Arrange
        TrimMeasurementsFixture.Entry entry = TrimMeasurementsFixture.Find("Karla og Regnbogaskólinn", "Næturgisting");
        entry.StartCutIsShowContent.ShouldBeTrue();

        // Act
        TrimDecision decision = TrimRule.Decide(entry.ListedSeconds, entry.StreamSeconds, entry.ToMeasurements());

        // Assert
        decision.StartCut.ShouldBeNull();
    }

    [Fact]
    public void Decide_SkrimslasjukirSnillingarJolakraftaverk_DoesNotCutTheShowsMovingOpening()
    {
        // Arrange
        TrimMeasurementsFixture.Entry entry = TrimMeasurementsFixture.Find("Skrímslasjúkir snillingar", "Jólakraftaverk");
        entry.StartCutIsShowContent.ShouldBeTrue();

        // Act
        TrimDecision decision = TrimRule.Decide(entry.ListedSeconds, entry.StreamSeconds, entry.ToMeasurements());

        // Assert
        decision.StartCut.ShouldBeNull();
    }

    [Fact]
    public void Fixture_HoldsEveryShowContentEntryInANamedTest()
    {
        TrimMeasurementsFixture.Entries
            .Where(e => e.StartCutIsShowContent)
            .Select(e => e.ToString())
            .ShouldBe(["Karla og Regnbogaskólinn / Næturgisting", "Skrímslasjúkir snillingar / Jólakraftaverk"], ignoreOrder: true);
    }

    private static void AssertCut(double? actual, double? expected, string edge)
    {
        if (expected is null)
        {
            actual.ShouldBeNull($"{edge} cut");
            return;
        }

        actual.ShouldNotBeNull($"{edge} cut");
        actual.Value.ShouldBe(expected.Value, Tolerance, $"{edge} cut");
    }
}
