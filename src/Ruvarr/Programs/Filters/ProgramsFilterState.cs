using Ruvarr.Components.Lists;

namespace Ruvarr.Programs.Filters;

internal sealed class ProgramsFilterState
{
    public MatchFilter FilterMatch { get; set; }
    public MonitoredFilter FilterMonitored { get; set; }
    public MissingEpisodesFilter FilterMissingEpisodes { get; set; }
    public PendingLookupFilter FilterPendingLookup { get; set; }
    public ForeignNameFilter FilterForeignName { get; set; }
    public EpisodeMatchFilter FilterEpisodeMatch { get; set; }
    public string FilterChannel { get; set; } = string.Empty;
    public string SearchText { get; set; } = string.Empty;
    public double ScrollPositionY { get; set; }

    /// <summary>Kept apart from the filters: Clear filters and HasActiveFilters ignore it.</summary>
    public ListSort<ProgramsSortColumn> Sort { get; } = new();

    public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);

    public bool HasActiveFilters =>
        FilterMatch != MatchFilter.All ||
        FilterMonitored != MonitoredFilter.All ||
        FilterMissingEpisodes != MissingEpisodesFilter.All ||
        FilterPendingLookup != PendingLookupFilter.All ||
        FilterForeignName != ForeignNameFilter.All ||
        FilterEpisodeMatch != EpisodeMatchFilter.All ||
        !string.IsNullOrEmpty(FilterChannel) ||
        HasSearchText;

    public int ActiveMoreFilterCount =>
        (FilterMonitored != MonitoredFilter.All ? 1 : 0) +
        (FilterPendingLookup != PendingLookupFilter.All ? 1 : 0) +
        (FilterForeignName != ForeignNameFilter.All ? 1 : 0) +
        (FilterEpisodeMatch != EpisodeMatchFilter.All ? 1 : 0) +
        (!string.IsNullOrEmpty(FilterChannel) ? 1 : 0);

    public void Clear()
    {
        FilterMatch = MatchFilter.All;
        FilterMonitored = MonitoredFilter.All;
        FilterMissingEpisodes = MissingEpisodesFilter.All;
        FilterPendingLookup = PendingLookupFilter.All;
        FilterForeignName = ForeignNameFilter.All;
        FilterEpisodeMatch = EpisodeMatchFilter.All;
        FilterChannel = string.Empty;
        SearchText = string.Empty;
        ScrollPositionY = 0;
    }
}
