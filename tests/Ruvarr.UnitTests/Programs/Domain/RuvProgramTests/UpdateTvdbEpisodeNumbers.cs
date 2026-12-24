using Ruvarr.Infrastructure.Tvdb.Models;
using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Events;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvProgramTests;

public sealed class UpdateTvdbEpisodeNumbers
{
    private static RuvProgram ProgramWithLinks(params (int TvdbId, int Season, int Number)[] links)
    {
        RuvProgram program = new RuvProgramBuilder().WithMultipleEpisodes().Build();
        program.MatchTvdb(new TvdbSeriesBuilder().Build());
        foreach ((int tvdbId, int season, int number) in links)
        {
            program.TryAddEpisode($"ep{tvdbId}", new Uri("http://test.com"), "t", "", DateTime.UtcNow, TimeSpan.FromMinutes(30));
            program.Episodes[^1].Match(tvdbId, season, number, SonarrStatuses.NotTracked, MatchOrigin.Manual, hasIslTranslation: true);
        }

        program.ClearDomainEvents();
        return program;
    }

    private static Episode Tvdb(int id, int season, int number) =>
        new TvdbEpisodeDataBuilder().WithId(id).WithSeasonNumber(season).WithNumber(number).Build();

    [Fact]
    public void UpdatesTheNumbers_KeepingIdOriginAndMatched()
    {
        // Arrange
        RuvProgram sut = ProgramWithLinks((10, 1, 1));
        DateTime? matched = sut.Episodes[0].Matched;

        // Act
        IReadOnlyList<AbsentTvdbLink> absent = sut.UpdateTvdbEpisodeNumbers([Tvdb(10, 0, 5)]);

        // Assert
        TvdbEpisode link = sut.Episodes[0].TvdbEpisodes.ShouldHaveSingleItem();
        (link.TvdbId, link.SeasonNumber, link.EpisodeNumber).ShouldBe((10, 0, 5));
        sut.Episodes[0].MatchOrigin.ShouldBe(MatchOrigin.Manual);
        sut.Episodes[0].Matched.ShouldBe(matched);
        absent.ShouldBeEmpty();
    }

    [Fact]
    public void RaisesOneEvent_ForAChangedEpisode()
    {
        // Arrange
        RuvProgram sut = ProgramWithLinks((10, 1, 1), (11, 1, 2));

        // Act
        sut.UpdateTvdbEpisodeNumbers([Tvdb(10, 1, 4), Tvdb(11, 1, 2)]);

        // Assert
        sut.DomainEvents.OfType<EpisodeNumbersChangedEvent>().ShouldHaveSingleItem().Episode.ShouldBe(sut.Episodes[0]);
    }

    [Fact]
    public void RaisesNoEvent_WhenNumbersAreUnchanged()
    {
        // Arrange
        RuvProgram sut = ProgramWithLinks((10, 1, 1));

        // Act
        sut.UpdateTvdbEpisodeNumbers([Tvdb(10, 1, 1)]);

        // Assert
        sut.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void ReturnsAbsentLinks_AndKeepsThem()
    {
        // Arrange
        RuvProgram sut = ProgramWithLinks((10, 1, 1));

        // Act
        IReadOnlyList<AbsentTvdbLink> absent = sut.UpdateTvdbEpisodeNumbers([Tvdb(99, 3, 3)]);

        // Assert
        absent.ShouldHaveSingleItem().TvdbId.ShouldBe(10);
        sut.Episodes[0].TvdbEpisodes.ShouldHaveSingleItem().SeasonNumber.ShouldBe(1);
        sut.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void ChangesNothing_ForAnEmptyList()
    {
        // Arrange
        RuvProgram sut = ProgramWithLinks((10, 1, 1));

        // Act
        IReadOnlyList<AbsentTvdbLink> absent = sut.UpdateTvdbEpisodeNumbers([]);

        // Assert
        absent.ShouldBeEmpty();
        sut.Episodes[0].TvdbEpisodes.ShouldHaveSingleItem().EpisodeNumber.ShouldBe(1);
    }

    [Fact]
    public void UpdatesEveryLink_OfAMultiEpisodeMatch()
    {
        // Arrange
        RuvProgram sut = ProgramWithLinks((10, 1, 1));
        sut.Episodes[0].MatchMultiple([TvdbEpisode.Create(10, 1, 1), TvdbEpisode.Create(11, 1, 2)], SonarrStatuses.NotTracked, MatchOrigin.Manual);

        // Act
        sut.UpdateTvdbEpisodeNumbers([Tvdb(10, 2, 1), Tvdb(11, 2, 2)]);

        // Assert
        sut.Episodes[0].TvdbEpisodes.Select(x => (x.SeasonNumber, x.EpisodeNumber)).ShouldBe([(2, 1), (2, 2)]);
    }
}
