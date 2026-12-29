using Ruvarr.Movies.Filters;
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
        MoviesPage.FormatSecondaryLine(Movie(foreign, runtime), null, TimeZoneInfo.Utc, new DateOnly(2026, 12, 29)).ShouldBe(expected);

    [Fact]
    public void SecondaryLineStartsWithTheExpiry_WhenSortedByExpires() =>
        MoviesPage.FormatSecondaryLine(Movie() with { ExpiryDate = new DateOnly(2027, 1, 3) }, MoviesSortColumn.Expires, TimeZoneInfo.Utc, new DateOnly(2026, 12, 29))
            .ShouldBe("expires in 5 days · Home Alone · 98 min");

    [Fact]
    public void SecondaryLineHasNoDate_WhenSortedByExpiresWithoutAnExpiryDate() =>
        MoviesPage.FormatSecondaryLine(Movie(), MoviesSortColumn.Expires, TimeZoneInfo.Utc, new DateOnly(2026, 12, 29))
            .ShouldBe("Home Alone · 98 min");

    [Fact]
    public void SecondaryLineStartsWithTheAddedDateInTheGivenTimeZone_WhenSortedByAdded() =>
        MoviesPage.FormatSecondaryLine(Movie() with { Created = new DateTime(2026, 12, 24, 23, 30, 0, DateTimeKind.Utc) }, MoviesSortColumn.Added,
            TimeZoneInfo.CreateCustomTimeZone("plus2", TimeSpan.FromHours(2), "plus2", "plus2"), new DateOnly(2026, 12, 29))
            .ShouldBe("added 2026-12-25 · Home Alone · 98 min");

    [Theory]
    [InlineData("aleinn", true)]
    [InlineData("HOME", true)]
    [InlineData("nothing", false)]
    public void SearchMatchesRuvForeignAndTmdbNames(string text, bool expected) =>
        MoviesPage.MatchesSearch(Movie(), text).ShouldBe(expected);
}
