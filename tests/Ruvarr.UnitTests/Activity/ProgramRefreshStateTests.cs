using Ruvarr.Activity;

using Shouldly;

namespace Ruvarr.UnitTests.Activity;

public sealed class ProgramRefreshStateTests
{
    private static ProgramRefreshState State(bool hasSeries, params (string Episode, int[] TvdbIds)[] episodes) => new(
        hasSeries,
        episodes.ToDictionary(e => e.Episode, e => (IReadOnlySet<int>)e.TvdbIds.ToHashSet(), StringComparer.Ordinal));

    [Fact]
    public void UnchangedProgram_HasNoChanges()
    {
        // Arrange
        ProgramRefreshState before = State(true, ("a", [1]), ("b", []));

        // Act
        RefreshChanges changes = before.ChangesTo(State(true, ("a", [1]), ("b", [])));

        // Assert
        changes.ShouldBe(RefreshChanges.None);
    }

    [Fact]
    public void SeriesWhereThereWasNone_IsOneSeriesFound()
    {
        // Act
        RefreshChanges changes = State(false).ChangesTo(State(true));

        // Assert
        changes.SeriesFound.ShouldBe(1);
    }

    [Fact]
    public void SeriesKept_IsNoSeriesFound()
    {
        // Act
        RefreshChanges changes = State(true).ChangesTo(State(true));

        // Assert
        changes.SeriesFound.ShouldBe(0);
    }

    [Fact]
    public void EpisodesAddedAndRemoved_AreCountedFromTheRuvEpisodeIds()
    {
        // Arrange
        ProgramRefreshState before = State(false, ("a", []), ("b", [7]));

        // Act
        RefreshChanges changes = before.ChangesTo(State(false, ("b", [7]), ("c", []), ("d", [8])));

        // Assert
        changes.NewEpisodes.ShouldBe(2);
        changes.EpisodesRemoved.ShouldBe(1);
        changes.NewMatches.ShouldBe(0);
    }

    [Fact]
    public void EpisodeThatGainedLinks_IsANewMatch()
    {
        // Act
        RefreshChanges changes = State(true, ("a", [])).ChangesTo(State(true, ("a", [1])));

        // Assert
        changes.NewMatches.ShouldBe(1);
    }

    [Fact]
    public void EpisodeWhoseLinksChanged_IsANewMatch()
    {
        // Act
        RefreshChanges changes = State(true, ("a", [1])).ChangesTo(State(true, ("a", [2])));

        // Assert
        changes.NewMatches.ShouldBe(1);
        changes.MatchesCleared.ShouldBe(0);
    }

    [Fact]
    public void EpisodeThatLostAllLinks_IsAClearedMatch()
    {
        // Act
        RefreshChanges changes = State(true, ("a", [1, 2])).ChangesTo(State(true, ("a", [])));

        // Assert
        changes.MatchesCleared.ShouldBe(1);
        changes.NewMatches.ShouldBe(0);
    }

    [Fact]
    public void RemovedEpisodeWithLinks_IsNotAClearedMatch()
    {
        // Act
        RefreshChanges changes = State(true, ("a", [1])).ChangesTo(State(true));

        // Assert
        changes.MatchesCleared.ShouldBe(0);
        changes.EpisodesRemoved.ShouldBe(1);
    }

    [Fact]
    public void AddingChanges_SumsEachCount()
    {
        // Act
        RefreshChanges sum = new RefreshChanges(1, 2, 3, 4, 5) + new RefreshChanges(1, 1, 1, 1, 1);

        // Assert
        sum.ShouldBe(new RefreshChanges(2, 3, 4, 5, 6));
    }
}
