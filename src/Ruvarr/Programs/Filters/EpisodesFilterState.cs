using Ruvarr.Components.Lists;
using Ruvarr.Contracts;

namespace Ruvarr.Programs.Filters;

/// <summary>Held by the program page, not by a service, so it outlives episode reloads but not the page.</summary>
public sealed class EpisodesFilterState
{
    public string SearchText { get; set; } = string.Empty;
    public TvdbLinkFilter FilterMatch { get; set; }
    public LibraryStatusFilter FilterStatus { get; set; }

    /// <summary>Kept apart from the filters: Clear filters and HasActiveFilters ignore it.</summary>
    public ListSort<EpisodesSortColumn> Sort { get; } = new();

    public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);

    public bool HasActiveFilters =>
        FilterMatch != TvdbLinkFilter.All ||
        FilterStatus != LibraryStatusFilter.All ||
        HasSearchText;

    public void Clear()
    {
        SearchText = string.Empty;
        FilterMatch = TvdbLinkFilter.All;
        FilterStatus = LibraryStatusFilter.All;
    }
}
