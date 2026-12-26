using Ruvarr.Contracts;

using Shouldly;

using MoviesPage = Ruvarr.Movies.Movies;

namespace Ruvarr.UnitTests.Movies;

public sealed class MoviesPageHelpersTests
{
    private static MovieSummary Movie(string? foreign = "Home Alone", int? runtime = 98, string? tmdb = "Home Alone", int? year = 1990) =>
        new(1, "Aleinn heima", foreign, runtime, null, tmdb, year, tmdb is null ? null : 771, null, null, null, "RÚV", null);

    [Fact]
    public void FormatsTheTmdbTitleWithItsYear() => MoviesPage.FormatTmdb(Movie()).ShouldBe("Home Alone (1990)");

    [Theory]
    [InlineData("Home Alone", 98, "Home Alone · 98 min")]
    [InlineData(null, 98, "98 min")]
    [InlineData("Home Alone", null, "Home Alone")]
    [InlineData(null, null, null)]
    public void SecondaryLineOmitsWhateverIsMissing(string? foreign, int? runtime, string? expected) =>
        MoviesPage.FormatSecondaryLine(Movie(foreign, runtime)).ShouldBe(expected);

    [Theory]
    [InlineData("aleinn", true)]
    [InlineData("HOME", true)]
    [InlineData("nothing", false)]
    public void SearchMatchesRuvForeignAndTmdbNames(string text, bool expected) =>
        MoviesPage.MatchesSearch(Movie(), text).ShouldBe(expected);
}
