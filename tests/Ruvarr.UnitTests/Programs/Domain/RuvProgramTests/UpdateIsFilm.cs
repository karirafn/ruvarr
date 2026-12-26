using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvProgramTests;

public sealed class UpdateIsFilm
{
    [Fact]
    public void UpdatesFromFalseToTrue()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithFilm(false).Build();

        // Act
        sut.UpdateIsFilm(true);

        // Assert
        sut.IsFilm.ShouldBeTrue();
    }

    [Fact]
    public void UpdatesFromTrueToFalse()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithFilm().Build();

        // Act
        sut.UpdateIsFilm(false);

        // Assert
        sut.IsFilm.ShouldBeFalse();
    }

    [Fact]
    public void DoesNothing_WhenValueIsSame()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithFilm().Build();
        sut.ClearDomainEvents();

        // Act
        sut.UpdateIsFilm(true);

        // Assert
        sut.IsFilm.ShouldBeTrue();
        sut.DomainEvents.ShouldBeEmpty();
    }
}
