using Ruvarr.Programs.Domain;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvProgramTests;

public sealed class StatedSeasonLengthOf
{
    [Fact]
    public void IsTheMOfGenericTitlesWhenTheyAllAgree()
    {
        // Act
        int? result = RuvProgram.StatedSeasonLengthOf(["Þáttur 1 af 30", "þáttur 2 af 30", "RIFF"]);

        // Assert
        result.ShouldBe(30);
    }

    [Fact]
    public void IsNullWhenGenericTitlesDisagree()
    {
        // Act
        int? result = RuvProgram.StatedSeasonLengthOf(["Þáttur 1 af 30", "Þáttur 2 af 26"]);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public void IsNullWhenNoTitleStatesM()
    {
        // Act
        int? result = RuvProgram.StatedSeasonLengthOf(["Þáttur 1", "Jólaþáttur"]);

        // Assert
        result.ShouldBeNull();
    }
}
