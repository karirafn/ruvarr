using Ruvarr.Infrastructure.Ruv.Models;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Ruv.ModelTests;

public sealed class RuvTvProgramIsFilm
{
    [Fact]
    public void IsTrue_ForProgramInFilmCategory()
    {
        // Arrange
        RuvTvProgram sut = new RuvTvProgramBuilder()
            .WithCategories("menning", "kvikmyndir")
            .Build();

        // Act / Assert
        sut.IsFilm.ShouldBeTrue();
    }

    [Fact]
    public void IsTrue_ForProgramInBothFilmAndDocumentaryCategories()
    {
        // Arrange
        RuvTvProgram sut = new RuvTvProgramBuilder()
            .WithCategories("heimildarefni", "kvikmyndir")
            .Build();

        // Act / Assert
        sut.IsFilm.ShouldBeTrue();
    }

    [Fact]
    public void IsFalse_ForProgramInDocumentaryCategoryOnly()
    {
        // Arrange
        RuvTvProgram sut = new RuvTvProgramBuilder()
            .WithCategories("heimildarefni")
            .Build();

        // Act / Assert
        sut.IsFilm.ShouldBeFalse();
    }

    [Fact]
    public void IsFalse_WhenSlugDiffersInCase()
    {
        // Arrange
        RuvTvProgram sut = new RuvTvProgramBuilder()
            .WithCategories("Kvikmyndir")
            .Build();

        // Act / Assert
        sut.IsFilm.ShouldBeFalse();
    }

    [Fact]
    public void IsFalse_WhenCategoriesAreMissing()
    {
        // Arrange
        RuvTvProgram sut = new RuvTvProgramBuilder().Build();

        // Act / Assert
        sut.IsFilm.ShouldBeFalse();
    }

    [Fact]
    public void IsFalse_WhenCategoriesAreEmpty()
    {
        // Arrange
        RuvTvProgram sut = new RuvTvProgramBuilder()
            .WithCategories()
            .Build();

        // Act / Assert
        sut.IsFilm.ShouldBeFalse();
    }
}
