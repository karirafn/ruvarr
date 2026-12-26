using Ruvarr.Components.Lists;
using Ruvarr.Contracts;
using Ruvarr.Programs.Filters;

namespace Ruvarr.Movies.Filters;

internal sealed class MoviesFilterState
{
    public MovieTypeFilter FilterType { get; set; }
    public MovieMatchFilter FilterMatch { get; set; }
    public LibraryStatusFilter FilterStatus { get; set; }
    public MoviePendingFilter FilterPending { get; set; }
    public ForeignNameFilter FilterForeignName { get; set; }
    public string FilterChannel { get; set; } = string.Empty;
    public string SearchText { get; set; } = string.Empty;
    public double ScrollPositionY { get; set; }

    /// <summary>Kept apart from the filters: Clear filters and HasActiveFilters ignore it.</summary>
    public ListSort<MoviesSortColumn> Sort { get; } = new();

    public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);

    public bool HasActiveFilters =>
        FilterType != MovieTypeFilter.All ||
        FilterMatch != MovieMatchFilter.All ||
        FilterStatus != LibraryStatusFilter.All ||
        FilterPending != MoviePendingFilter.All ||
        FilterForeignName != ForeignNameFilter.All ||
        !string.IsNullOrEmpty(FilterChannel) ||
        HasSearchText;

    public int ActiveMoreFilterCount =>
        (FilterForeignName != ForeignNameFilter.All ? 1 : 0) +
        (!string.IsNullOrEmpty(FilterChannel) ? 1 : 0);

    public void Clear()
    {
        FilterType = MovieTypeFilter.All;
        FilterMatch = MovieMatchFilter.All;
        FilterStatus = LibraryStatusFilter.All;
        FilterPending = MoviePendingFilter.All;
        FilterForeignName = ForeignNameFilter.All;
        FilterChannel = string.Empty;
        SearchText = string.Empty;
        ScrollPositionY = 0;
    }
}
