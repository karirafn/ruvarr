using Ruvarr.Infrastructure.Ruv.Models;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Ruv.ModelTests;

public sealed class RuvTvProgramIsMovieCandidate
{
    [Theory]
    [InlineData("kvikmyndir")]
    [InlineData("heimildarefni")]
    public void IsTrue_ForSingleEpisodeProgramInMovieCategory(string slug)
    {
        // Arrange
        RuvTvProgram sut = new RuvTvProgramBuilder()
            .WithMultipleEpisodes(false)
            .WithCategories("menning", slug)
            .Build();

        // Act / Assert
        sut.IsMovieCandidate.ShouldBeTrue();
    }

    [Fact]
    public void IsTrue_ForProgramInBothMovieCategories()
    {
        // Arrange
        RuvTvProgram sut = new RuvTvProgramBuilder()
            .WithMultipleEpisodes(false)
            .WithCategories("kvikmyndir", "heimildarefni")
            .Build();

        // Act / Assert
        sut.IsMovieCandidate.ShouldBeTrue();
    }

    [Fact]
    public void IsFalse_ForMultiEpisodeProgramInMovieCategory()
    {
        // Arrange
        RuvTvProgram sut = new RuvTvProgramBuilder()
            .WithMultipleEpisodes(true)
            .WithCategories("kvikmyndir")
            .Build();

        // Act / Assert
        sut.IsMovieCandidate.ShouldBeFalse();
    }

    [Fact]
    public void IsFalse_ForSingleEpisodeProgramInOtherCategory()
    {
        // Arrange
        RuvTvProgram sut = new RuvTvProgramBuilder()
            .WithMultipleEpisodes(false)
            .WithCategories("menning", null)
            .Build();

        // Act / Assert
        sut.IsMovieCandidate.ShouldBeFalse();
    }

    [Fact]
    public void IsFalse_WhenCategoriesAreMissing()
    {
        // Arrange
        RuvTvProgram sut = new RuvTvProgramBuilder()
            .WithMultipleEpisodes(false)
            .Build();

        // Act / Assert
        sut.IsMovieCandidate.ShouldBeFalse();
    }

    [Fact]
    public void IsFalse_WhenCategoriesAreEmpty()
    {
        // Arrange
        RuvTvProgram sut = new RuvTvProgramBuilder()
            .WithMultipleEpisodes(false)
            .WithCategories()
            .Build();

        // Act / Assert
        sut.IsMovieCandidate.ShouldBeFalse();
    }
}
