using Ruvarr.Movies.Filters;

using Shouldly;

namespace Ruvarr.UnitTests.Movies;

public sealed class MoviesFilterStateTests
{
    [Fact]
    public void ClearResetsEveryFilterSearchAndScroll()
    {
        // Arrange
        MoviesFilterState sut = new()
        {
            FilterMatch = MovieMatchFilter.Unmatched,
            FilterRadarr = RadarrStatusFilter.Missing,
            FilterPending = MoviePendingFilter.Pending,
            SearchText = "alone",
            ScrollPositionY = 120,
        };

        // Act
        sut.Clear();

        // Assert
        sut.HasActiveFilters.ShouldBeFalse();
        sut.SearchText.ShouldBeEmpty();
        sut.ScrollPositionY.ShouldBe(0);
    }

    [Theory]
    [InlineData(MovieMatchFilter.Matched, RadarrStatusFilter.All, MoviePendingFilter.All, "")]
    [InlineData(MovieMatchFilter.All, RadarrStatusFilter.NotTracked, MoviePendingFilter.All, "")]
    [InlineData(MovieMatchFilter.All, RadarrStatusFilter.All, MoviePendingFilter.NotPending, "")]
    [InlineData(MovieMatchFilter.All, RadarrStatusFilter.All, MoviePendingFilter.All, "x")]
    public void HasActiveFiltersWhenAnyChipOrSearchIsSet(MovieMatchFilter match, RadarrStatusFilter radarr, MoviePendingFilter pending, string search)
    {
        // Arrange
        MoviesFilterState sut = new() { FilterMatch = match, FilterRadarr = radarr, FilterPending = pending, SearchText = search };

        // Assert
        sut.HasActiveFilters.ShouldBeTrue();
    }

    [Fact]
    public void HasNoActiveFiltersByDefault() => new MoviesFilterState().HasActiveFilters.ShouldBeFalse();
}
