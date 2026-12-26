using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvProgramTests;

public sealed class Create
{
    [Fact]
    public void SetsRuvId()
    {
        // Arrange / Act
        RuvProgram result = new RuvProgramBuilder().WithRuvId(42).Build();

        // Assert
        result.RuvId.ShouldBe(42);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SetsIsMovieCandidate(bool isMovieCandidate)
    {
        // Arrange / Act
        RuvProgram result = new RuvProgramBuilder().WithMovieCandidate(isMovieCandidate).Build();

        // Assert
        result.IsMovieCandidate.ShouldBe(isMovieCandidate);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SetsIsFilm(bool isFilm)
    {
        // Arrange / Act
        RuvProgram result = new RuvProgramBuilder().WithFilm(isFilm).Build();

        // Assert
        result.IsFilm.ShouldBe(isFilm);
    }

    [Fact]
    public void SetsChannel()
    {
        // Arrange / Act
        RuvProgram result = new RuvProgramBuilder().WithChannel("ruv").Build();

        // Assert
        result.Channel.ShouldBe("ruv");
    }

    [Fact]
    public void SetsName()
    {
        // Arrange / Act
        RuvProgram result = new RuvProgramBuilder().WithName("Fréttir").Build();

        // Assert
        result.Name.ShouldBe("Fréttir");
    }

    [Fact]
    public void SetsForeignName()
    {
        // Arrange / Act
        RuvProgram result = new RuvProgramBuilder().WithForeignName("News").Build();

        // Assert
        result.ForeignName.ShouldBe("News");
    }

    [Fact]
    public void SetsHasMultipleEpisodes()
    {
        // Arrange / Act
        RuvProgram result = new RuvProgramBuilder().WithMultipleEpisodes(true).Build();

        // Assert
        result.HasMultipleEpisodes.ShouldBeTrue();
    }

    [Fact]
    public void SetsCreatedToUtcNow()
    {
        // Arrange
        DateTime before = DateTime.UtcNow;

        // Act
        RuvProgram result = new RuvProgramBuilder().Build();

        // Assert
        result.Created.ShouldBeInRange(before, DateTime.UtcNow);
    }

    [Fact]
    public void SetsSlug()
    {
        // Arrange / Act
        RuvProgram result = new RuvProgramBuilder().WithSlug("frettir").Build();

        // Assert
        result.Slug.ShouldBe("frettir");
    }

    [Fact]
    public void SlugIsNullByDefault()
    {
        // Arrange / Act
        RuvProgram result = new RuvProgramBuilder().Build();

        // Assert
        result.Slug.ShouldBeNull();
    }

    [Fact]
    public void ValidSlugPassesThroughUnchanged()
    {
        // Arrange / Act
        RuvProgram result = new RuvProgramBuilder().WithSlug("stjornubio").Build();

        // Assert
        result.Slug.ShouldBe("stjornubio");
    }

    [Fact]
    public void InvalidSlugIsStoredAsNull()
    {
        // Arrange / Act
        RuvProgram result = new RuvProgramBuilder().WithSlug("../../evil").Build();

        // Assert
        result.Slug.ShouldBeNull();
    }

    [Fact]
    public void SetsImageUrl()
    {
        // Arrange
        Uri imageUrl = new("https://example.com/image.jpg");

        // Act
        RuvProgram result = new RuvProgramBuilder().WithImageUrl(imageUrl).Build();

        // Assert
        result.ImageUrl.ShouldBe(imageUrl);
    }

    [Fact]
    public void ImageUrlIsNullByDefault()
    {
        // Arrange / Act
        RuvProgram result = new RuvProgramBuilder().Build();

        // Assert
        result.ImageUrl.ShouldBeNull();
    }

    [Fact]
    public void SetsDescription()
    {
        // Arrange / Act
        RuvProgram result = new RuvProgramBuilder().WithDescription("A great show.").Build();

        // Assert
        result.Description.ShouldBe("A great show.");
    }

    [Fact]
    public void DescriptionIsNullByDefault()
    {
        // Arrange / Act
        RuvProgram result = new RuvProgramBuilder().Build();

        // Assert
        result.Description.ShouldBeNull();
    }

    [Fact]
    public void TruncatesDescriptionLongerThan4096Characters()
    {
        // Arrange
        string longDescription = new('x', 5000);

        // Act
        RuvProgram result = new RuvProgramBuilder().WithDescription(longDescription).Build();

        // Assert
        result.Description.ShouldNotBeNull();
        result.Description.Length.ShouldBe(4096);
    }
}
