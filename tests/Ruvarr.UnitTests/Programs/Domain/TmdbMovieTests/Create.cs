using Ruvarr.Programs.Domain;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.TmdbMovieTests;

public sealed class Create
{
    [Fact]
    public void StoresYear()
    {
        // Act
        TmdbMovie movie = TmdbMovie.Create(771, "Home Alone", 1990);

        // Assert
        movie.Year.ShouldBe(1990);
    }

    [Theory]
    [InlineData(1873)]
    [InlineData(10000)]
    public void ThrowsWhenYearIsOutOfRange(int year)
    {
        // Act & Assert
        Should.Throw<ArgumentOutOfRangeException>(() => TmdbMovie.Create(771, "Home Alone", year));
    }

    [Theory]
    [InlineData(1874)]
    [InlineData(9999)]
    public void AcceptsYearAtTheBounds(int year)
    {
        // Act
        TmdbMovie movie = TmdbMovie.Create(771, "Home Alone", year);

        // Assert
        movie.Year.ShouldBe(year);
    }
}