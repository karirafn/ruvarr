using Ruvarr.Programs.Domain;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvEpisodeTests;

public sealed class EpisodeNumberOf
{
    [Theory]
    [InlineData("Þáttur 3 af 30", 3)]
    [InlineData("þáttur 7", 7)]
    public void IsNFromAGenericTitle(string title, int expected)
    {
        // Act
        int? result = RuvEpisode.EpisodeNumberOf(title);

        // Assert
        result.ShouldBe(expected);
    }

    [Theory]
    [InlineData("RIFF")]
    [InlineData("þáttur eitt")]
    [InlineData("")]
    public void IsNullWhenTheTitleHasNoNumber(string title)
    {
        // Act
        int? result = RuvEpisode.EpisodeNumberOf(title);

        // Assert
        result.ShouldBeNull();
    }
}
