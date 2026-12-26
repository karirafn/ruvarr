using Ruvarr.Infrastructure.Sonarr.Models;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Sonarr;

public sealed class SonarrMediaInfoTests
{
    [Theory]
    [InlineData("23:45", 1425)]
    [InlineData("0:09", 9)]
    [InlineData("1:02:03", 3723)]
    [InlineData("59:59", 3599)]
    public void RunTimeSeconds_ReadsMinutesAndSecondsOrHours(string runTime, int expected) =>
        new SonarrMediaInfo(runTime, null).RunTimeSeconds.ShouldBe(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("23")]
    [InlineData("23:75")]
    [InlineData("1:2:3:4")]
    [InlineData("-1:00")]
    public void RunTimeSeconds_UnreadableValue_IsNull(string? runTime) =>
        new SonarrMediaInfo(runTime, null).RunTimeSeconds.ShouldBeNull();

    [Theory]
    [InlineData("1920x1080", 1920, 1080)]
    [InlineData("1280x720", 1280, 720)]
    public void Dimensions_ReadsWidthAndHeight(string resolution, int width, int height) =>
        new SonarrMediaInfo(null, resolution).Dimensions.ShouldBe((width, height));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1920")]
    [InlineData("0x0")]
    [InlineData("axb")]
    public void Dimensions_UnreadableValue_IsNull(string? resolution) =>
        new SonarrMediaInfo(null, resolution).Dimensions.ShouldBeNull();
}
