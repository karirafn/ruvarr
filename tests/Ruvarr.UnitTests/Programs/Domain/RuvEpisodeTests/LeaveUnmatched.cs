using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Events;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvEpisodeTests;

public sealed class LeaveUnmatched
{
    [Fact]
    public void RemovesEveryLinkAndSetsIsLeftUnmatched()
    {
        // Arrange
        RuvEpisode sut = new RuvEpisodeBuilder().Build();
        sut.MatchMultiple(
            [TvdbEpisode.Create(1, 1, 1), TvdbEpisode.Create(2, 1, 2)],
            SonarrStatuses.NotTracked,
            MatchOrigin.Manual);

        // Act
        sut.LeaveUnmatched();

        // Assert
        sut.ShouldSatisfyAllConditions(
            () => sut.TvdbEpisodes.ShouldBeEmpty(),
            () => sut.Matched.ShouldBeNull(),
            () => sut.MatchOrigin.ShouldBeNull(),
            () => sut.NextLookup.ShouldBeNull(),
            () => sut.IsLeftUnmatched.ShouldBeTrue());
    }

    [Fact]
    public void RaisesEpisodeUnmatchedEvent_WhenTheEpisodeHadALink()
    {
        // Arrange
        RuvEpisode sut = new RuvEpisodeBuilder().BuildMatched();
        sut.ClearDomainEvents();

        // Act
        sut.LeaveUnmatched();

        // Assert
        sut.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EpisodeUnmatchedEvent>();
    }

    [Fact]
    public void SetsIsLeftUnmatched_WhenTheEpisodeWasAlreadyUnmatched()
    {
        // Arrange
        RuvEpisode sut = new RuvEpisodeBuilder().Build();

        // Act
        sut.LeaveUnmatched();

        // Assert
        sut.IsLeftUnmatched.ShouldBeTrue();
    }

    [Fact]
    public void ScheduleLookupDoesNothing_WhileLeftUnmatched()
    {
        // Arrange
        RuvEpisode sut = new RuvEpisodeBuilder().BuildMatched();
        sut.LeaveUnmatched();
        sut.ClearDomainEvents();

        // Act
        sut.ScheduleLookup();

        // Assert
        sut.ShouldSatisfyAllConditions(
            () => sut.NextLookup.ShouldBeNull(),
            () => sut.LookupCount.ShouldBe(0),
            () => sut.DomainEvents.ShouldBeEmpty());
    }

    [Fact]
    public void MatchingByHandClearsIsLeftUnmatched()
    {
        // Arrange
        RuvEpisode sut = new RuvEpisodeBuilder().BuildMatched();
        sut.LeaveUnmatched();

        // Act
        sut.Match(tvdbId: 5, season: 1, episode: 5, sonarrStatuses: SonarrStatuses.NotTracked, origin: MatchOrigin.Manual);

        // Assert
        sut.ShouldSatisfyAllConditions(
            () => sut.IsLeftUnmatched.ShouldBeFalse(),
            () => sut.TvdbEpisodes.ShouldHaveSingleItem().TvdbId.ShouldBe(5));
    }

    [Fact]
    public void UnmatchLeavesIsLeftUnmatchedFalse()
    {
        // Arrange
        RuvEpisode sut = new RuvEpisodeBuilder().BuildMatched();

        // Act
        sut.Unmatch();

        // Assert
        sut.IsLeftUnmatched.ShouldBeFalse();
    }

    [Fact]
    public void TitleChangeKeepsIsLeftUnmatched()
    {
        // Arrange
        RuvEpisode sut = new RuvEpisodeBuilder().BuildMatched();
        sut.LeaveUnmatched();

        // Act
        sut.UpdateTitle("Nýr titill");
        sut.ScheduleLookup();

        // Assert
        sut.ShouldSatisfyAllConditions(
            () => sut.IsLeftUnmatched.ShouldBeTrue(),
            () => sut.NextLookup.ShouldBeNull());
    }
}
