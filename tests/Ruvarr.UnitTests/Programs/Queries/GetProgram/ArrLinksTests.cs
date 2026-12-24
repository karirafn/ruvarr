using Ruvarr.Programs.Queries.GetProgram;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Queries.GetProgram;

public sealed class ArrLinksTests
{
    [Theory]
    [InlineData("http://h:8989", "http://h:8989/series/radherrann")]
    [InlineData("http://h:8989/", "http://h:8989/series/radherrann")]
    [InlineData("http://h/sonarr", "http://h/sonarr/series/radherrann")]
    [InlineData("http://h/sonarr/", "http://h/sonarr/series/radherrann")]
    [InlineData("https://h/sonarr//", "https://h/sonarr/series/radherrann")]
    public void SonarrSeries_JoinsTheBaseAddressAndTheTitleSlug(string baseAddress, string expected)
    {
        // Act
        Uri? link = ArrLinks.SonarrSeries(baseAddress, "radherrann");

        // Assert
        link.ShouldNotBeNull().ToString().ShouldBe(expected);
    }

    [Fact]
    public void SonarrSeries_EscapesTheTitleSlug()
    {
        // Act
        Uri? link = ArrLinks.SonarrSeries("http://h:8989", "a b/c?d");

        // Assert
        link.ShouldNotBeNull().AbsoluteUri.ShouldBe("http://h:8989/series/a%20b%2Fc%3Fd");
    }

    [Theory]
    [InlineData("http://h:7878", "http://h:7878/movie/771")]
    [InlineData("http://h:7878/", "http://h:7878/movie/771")]
    [InlineData("http://h/radarr", "http://h/radarr/movie/771")]
    [InlineData("http://h/radarr/", "http://h/radarr/movie/771")]
    public void RadarrMovie_JoinsTheBaseAddressAndTheTmdbId(string baseAddress, string expected)
    {
        // Act
        Uri? link = ArrLinks.RadarrMovie(baseAddress, 771);

        // Assert
        link.ShouldNotBeNull().ToString().ShouldBe(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("sonarr")]
    [InlineData("/sonarr")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    public void NoLink_ForAnAddressThatIsNotAnAbsoluteWebAddress(string baseAddress)
    {
        // Act
        Uri? sonarr = ArrLinks.SonarrSeries(baseAddress, "radherrann");
        Uri? radarr = ArrLinks.RadarrMovie(baseAddress, 771);

        // Assert
        sonarr.ShouldBeNull();
        radarr.ShouldBeNull();
    }
}
