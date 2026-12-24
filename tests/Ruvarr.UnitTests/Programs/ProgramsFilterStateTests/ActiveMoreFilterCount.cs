using Ruvarr.Programs.Filters;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.ProgramsFilterStateTests;

public sealed class ActiveMoreFilterCount
{
    [Fact]
    public void IsZeroByDefault() => new ProgramsFilterState().ActiveMoreFilterCount.ShouldBe(0);

    [Fact]
    public void IgnoresSearchMatchAndMissing()
    {
        ProgramsFilterState sut = new()
        {
            SearchText = "x",
            FilterMatch = MatchFilter.Matched,
            FilterMissingEpisodes = MissingEpisodesFilter.MissingEpisodes
        };

        sut.ActiveMoreFilterCount.ShouldBe(0);
    }

    [Fact]
    public void CountsEachActiveGroupFilter()
    {
        ProgramsFilterState sut = new()
        {
            FilterMonitored = MonitoredFilter.Monitored,
            FilterPendingLookup = PendingLookupFilter.PendingLookup,
            FilterForeignName = ForeignNameFilter.HasForeignName,
            FilterEpisodeMatch = EpisodeMatchFilter.FullyMatched,
            FilterChannel = "RÚV"
        };

        sut.ActiveMoreFilterCount.ShouldBe(5);
    }
}
