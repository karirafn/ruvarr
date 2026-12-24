using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.TvdbSeriesTests;

public sealed class UpdateSonarrTitleSlug
{
    [Fact]
    public void StoresTheTitleSlug()
    {
        // Arrange
        TvdbSeries series = new TvdbSeriesBuilder().Build();

        // Act
        series.UpdateSonarrTitleSlug("radherrann");

        // Assert
        series.SonarrTitleSlug.ShouldBe("radherrann");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void StoresNull_ForABlankTitleSlug(string? titleSlug)
    {
        // Arrange
        TvdbSeries series = new TvdbSeriesBuilder().Build();
        series.UpdateSonarrTitleSlug("radherrann");

        // Act
        series.UpdateSonarrTitleSlug(titleSlug);

        // Assert
        series.SonarrTitleSlug.ShouldBeNull();
    }
}
