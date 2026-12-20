using Ruvarr.Contracts;
using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Events;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.TmdbMovieTests;

public sealed class UpdateRadarrStatus
{
    [Fact]
    public void NewMovie_IsNotTracked()
    {
        // Act
        TmdbMovie movie = new TmdbMovieBuilder().Build();

        // Assert
        movie.RadarrStatus.ShouldBe(RadarrMovieStatus.NotTracked);
    }

    [Theory]
    [InlineData(RadarrMovieStatus.Downloaded)]
    [InlineData(RadarrMovieStatus.Missing)]
    [InlineData(RadarrMovieStatus.NotTracked)]
    public void StoresTheStatus(RadarrMovieStatus status)
    {
        // Arrange
        TmdbMovie movie = new TmdbMovieBuilder().Build();

        // Act
        movie.UpdateRadarrStatus(status);

        // Assert
        movie.RadarrStatus.ShouldBe(status);
    }

    [Theory]
    [InlineData(RadarrMovieStatus.NotTracked)]
    [InlineData(RadarrMovieStatus.Downloaded)]
    public void TransitionIntoMissing_RaisesMovieMissingEvent(RadarrMovieStatus previous)
    {
        // Arrange
        TmdbMovie movie = new TmdbMovieBuilder().Build();
        movie.UpdateRadarrStatus(previous);

        // Act
        movie.UpdateRadarrStatus(RadarrMovieStatus.Missing);

        // Assert
        movie.DomainEvents.ShouldHaveSingleItem()
            .ShouldBeOfType<MovieMissingEvent>()
            .Movie.ShouldBeSameAs(movie);
    }

    [Fact]
    public void StayingMissing_RaisesNoEvent()
    {
        // Arrange
        TmdbMovie movie = new TmdbMovieBuilder().Build();
        movie.UpdateRadarrStatus(RadarrMovieStatus.Missing);
        movie.ClearDomainEvents();

        // Act
        movie.UpdateRadarrStatus(RadarrMovieStatus.Missing);

        // Assert
        movie.DomainEvents.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(RadarrMovieStatus.Downloaded)]
    [InlineData(RadarrMovieStatus.NotTracked)]
    public void TransitionToOtherThanMissing_RaisesNoEvent(RadarrMovieStatus status)
    {
        // Arrange
        TmdbMovie movie = new TmdbMovieBuilder().Build();

        // Act
        movie.UpdateRadarrStatus(status);

        // Assert
        movie.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void ClearDomainEvents_EmptiesTheEvents()
    {
        // Arrange
        TmdbMovie movie = new TmdbMovieBuilder().Build();
        movie.UpdateRadarrStatus(RadarrMovieStatus.Missing);

        // Act
        movie.ClearDomainEvents();

        // Assert
        movie.DomainEvents.ShouldBeEmpty();
    }
}