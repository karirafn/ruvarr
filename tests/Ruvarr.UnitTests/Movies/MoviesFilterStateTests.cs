using Ruvarr.Contracts;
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
            FilterType = MovieTypeFilter.Films,
            FilterMatch = MovieMatchFilter.Unmatched,
            FilterStatus = LibraryStatusFilter.Missing,
            FilterPending = MoviePendingFilter.Pending,
            SearchText = "alone",
            ScrollPositionY = 120,
        };

        // Act
        sut.Clear();

        // Assert
        sut.HasActiveFilters.ShouldBeFalse();
        sut.FilterType.ShouldBe(MovieTypeFilter.All);
        sut.SearchText.ShouldBeEmpty();
        sut.ScrollPositionY.ShouldBe(0);
    }

    [Theory]
    [InlineData(MovieMatchFilter.Matched, LibraryStatusFilter.All, MoviePendingFilter.All, "")]
    [InlineData(MovieMatchFilter.All, LibraryStatusFilter.NotTracked, MoviePendingFilter.All, "")]
    [InlineData(MovieMatchFilter.All, LibraryStatusFilter.All, MoviePendingFilter.NotPending, "")]
    [InlineData(MovieMatchFilter.All, LibraryStatusFilter.All, MoviePendingFilter.All, "x")]
    public void HasActiveFiltersWhenAnyChipOrSearchIsSet(MovieMatchFilter match, LibraryStatusFilter status, MoviePendingFilter pending, string search)
    {
        // Arrange
        MoviesFilterState sut = new() { FilterMatch = match, FilterStatus = status, FilterPending = pending, SearchText = search };

        // Assert
        sut.HasActiveFilters.ShouldBeTrue();
    }

    [Theory]
    [InlineData(MovieTypeFilter.Films)]
    [InlineData(MovieTypeFilter.Documentaries)]
    public void HasActiveFiltersWhenTypeIsNotAll(MovieTypeFilter type)
    {
        // Arrange
        MoviesFilterState sut = new() { FilterType = type };

        // Assert
        sut.HasActiveFilters.ShouldBeTrue();
    }

    [Fact]
    public void HasNoActiveFiltersByDefault() => new MoviesFilterState().HasActiveFilters.ShouldBeFalse();
}
