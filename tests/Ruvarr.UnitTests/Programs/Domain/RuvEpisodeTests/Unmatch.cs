using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Events;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvEpisodeTests;

public sealed class Unmatch
{
    [Fact]
    public void ClearsLinksMatchedAndOrigin()
    {
        // Arrange
        RuvEpisode sut = new RuvEpisodeBuilder().BuildMatched();

        // Act
        sut.Unmatch();

        // Assert
        sut.ShouldSatisfyAllConditions(
            () => sut.TvdbEpisodes.ShouldBeEmpty(),
            () => sut.Matched.ShouldBeNull(),
            () => sut.MatchOrigin.ShouldBeNull());
    }

    [Fact]
    public void RaisesOneEpisodeUnmatchedEvent_WhenTheEpisodeHasATvdbLink()
    {
        // Arrange
        RuvEpisode sut = new RuvEpisodeBuilder().BuildMatched();
        sut.ClearDomainEvents();

        // Act
        sut.Unmatch();

        // Assert
        sut.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<EpisodeUnmatchedEvent>().Episode.ShouldBe(sut);
    }

    [Fact]
    public void RaisesNoEpisodeUnmatchedEvent_WhenTheEpisodeHasNoTvdbLink()
    {
        // Arrange
        RuvEpisode sut = new RuvEpisodeBuilder().Build();

        // Act
        sut.Unmatch();

        // Assert
        sut.DomainEvents.OfType<EpisodeUnmatchedEvent>().ShouldBeEmpty();
    }

    [Fact]
    public void ResetsTheLookupSchedule()
    {
        // Arrange
        RuvEpisode sut = new RuvEpisodeBuilder().BuildWithScheduledLookup();
        sut.Match(tvdbId: 1, season: 1, episode: 1, sonarrStatuses: SonarrStatuses.NotTracked, origin: MatchOrigin.Automatic);

        // Act
        sut.Unmatch();

        // Assert
        sut.ShouldSatisfyAllConditions(
            () => sut.LookupCount.ShouldBe(0),
            () => sut.NextLookup.ShouldBeNull());
    }
}
