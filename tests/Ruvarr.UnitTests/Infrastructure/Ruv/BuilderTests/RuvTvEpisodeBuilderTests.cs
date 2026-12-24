using Ruvarr.Infrastructure.Ruv.Models;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Ruv.BuilderTests;

public sealed class RuvTvEpisodeBuilderTests
{
    [Fact]
    public void WhenBuiltWithNoCustomisation_ReturnsWellFormedDto()
    {
        // Arrange
        RuvTvEpisodeBuilder builder = new();

        // Act
        RuvTvEpisode result = builder.Build();

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.Id.ShouldNotBeNullOrWhiteSpace(),
            () => result.FirstRun.ShouldNotBe(default),
            () => result.Duration.ShouldBeGreaterThan(0),
            () => result.File.ShouldNotBeNull(),
            () => result.Description.ShouldNotBeEmpty());
    }

    [Fact]
    public void WhenWithIdCalled_SetsId()
    {
        // Arrange
        const string expectedId = "ep-999";

        // Act
        RuvTvEpisode result = new RuvTvEpisodeBuilder()
            .WithId(expectedId)
            .Build();

        // Assert
        result.Id.ShouldBe(expectedId);
    }

    [Fact]
    public void WhenWithTitleCalled_SetsTitle()
    {
        // Arrange
        const string expectedTitle = "My Episode";

        // Act
        RuvTvEpisode result = new RuvTvEpisodeBuilder()
            .WithTitle(expectedTitle)
            .Build();

        // Assert
        result.Title.ShouldBe(expectedTitle);
    }

    [Fact]
    public void WhenWithFileExpiresCalled_SetsFileExpires()
    {
        // Act
        RuvTvEpisode result = new RuvTvEpisodeBuilder()
            .WithFileExpires(new DateOnly(2026, 12, 31))
            .Build();

        // Assert
        result.FileExpires.ShouldBe(new DateOnly(2026, 12, 31));
    }

    [Fact]
    public void WhenWithSubtitlesUrlCalled_SetsSubtitlesUrl()
    {
        // Act
        RuvTvEpisode result = new RuvTvEpisodeBuilder()
            .WithSubtitlesUrl(new Uri("https://ruv.is/subs.vtt"))
            .Build();

        // Assert
        result.SubtitlesUrl.ShouldBe(new Uri("https://ruv.is/subs.vtt"));
    }
}
