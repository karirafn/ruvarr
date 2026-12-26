namespace Ruvarr.Movies.Filters;

internal sealed class MoviesFilterState
{
    public MovieTypeFilter FilterType { get; set; }
    public MovieMatchFilter FilterMatch { get; set; }
    public LibraryStatusFilter FilterStatus { get; set; }
    public MoviePendingFilter FilterPending { get; set; }
    public string SearchText { get; set; } = string.Empty;
    public double ScrollPositionY { get; set; }

    public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);

    public bool HasActiveFilters =>
        FilterType != MovieTypeFilter.All ||
        FilterMatch != MovieMatchFilter.All ||
        FilterStatus != LibraryStatusFilter.All ||
        FilterPending != MoviePendingFilter.All ||
        HasSearchText;

    public void Clear()
    {
        FilterType = MovieTypeFilter.All;
        FilterMatch = MovieMatchFilter.All;
        FilterStatus = LibraryStatusFilter.All;
        FilterPending = MoviePendingFilter.All;
        SearchText = string.Empty;
        ScrollPositionY = 0;
    }
}
