using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvProgramTests;

public sealed class UpdateIsMovieCandidate
{
    [Fact]
    public void UpdatesFromFalseToTrue()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithMovieCandidate(false).Build();

        // Act
        sut.UpdateIsMovieCandidate(true);

        // Assert
        sut.IsMovieCandidate.ShouldBeTrue();
    }

    [Fact]
    public void UpdatesFromTrueToFalse_KeepingEpisodesAndMovie()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithMovieCandidate().Build();
        sut.MatchTmdb(new TmdbMovieBuilder().Build());
        sut.TryAddEpisode("ep-1", new Uri("https://ruv.is/ep-1.m3u8"), "Aleinn heima", string.Empty, DateTime.UtcNow, TimeSpan.FromMinutes(98));

        // Act
        sut.UpdateIsMovieCandidate(false);

        // Assert
        sut.IsMovieCandidate.ShouldBeFalse();
        sut.Episodes.ShouldHaveSingleItem();
        sut.Movie.ShouldNotBeNull();
    }

    [Fact]
    public void DoesNothing_WhenValueIsSame()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithMovieCandidate().Build();
        sut.ClearDomainEvents();

        // Act
        sut.UpdateIsMovieCandidate(true);

        // Assert
        sut.IsMovieCandidate.ShouldBeTrue();
        sut.DomainEvents.ShouldBeEmpty();
    }
}
