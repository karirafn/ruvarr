using Ruvarr.Programs.Components;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.ProgramDetailTests;

public sealed class GetMatchButtonLabel
{
    [Fact]
    public void ReturnsMatchWhenTvdbSeriesIdIsNullAndIsNotMovieMatch()
    {
        // Arrange
        int? tvdbSeriesId = null;
        bool isMovieMatch = false;

        // Act
        string result = ProgramHeader.GetMatchButtonLabel(tvdbSeriesId, isMovieMatch, isMovieCandidate: false);

        // Assert
        result.ShouldBe("Match");
    }

    [Fact]
    public void ReturnsFixMatchWhenTvdbSeriesIdHasValue()
    {
        // Arrange
        int? tvdbSeriesId = 12345;
        bool isMovieMatch = false;

        // Act
        string result = ProgramHeader.GetMatchButtonLabel(tvdbSeriesId, isMovieMatch, isMovieCandidate: false);

        // Assert
        result.ShouldBe("Fix Match");
    }

    [Fact]
    public void ReturnsFixMatchWhenIsMovieMatch()
    {
        // Arrange
        int? tvdbSeriesId = null;
        bool isMovieMatch = true;

        // Act
        string result = ProgramHeader.GetMatchButtonLabel(tvdbSeriesId, isMovieMatch, isMovieCandidate: false);

        // Assert
        result.ShouldBe("Fix Match");
    }

    [Fact]
    public void ReturnsFixMatchWhenBothTvdbSeriesIdHasValueAndIsMovieMatch()
    {
        // Arrange
        int? tvdbSeriesId = 12345;
        bool isMovieMatch = true;

        // Act
        string result = ProgramHeader.GetMatchButtonLabel(tvdbSeriesId, isMovieMatch, isMovieCandidate: false);

        // Assert
        result.ShouldBe("Fix Match");
    }

    [Fact]
    public void ReturnsMatchMovieForAnUnmatchedMovieCandidate()
    {
        // Act
        string result = ProgramHeader.GetMatchButtonLabel(tvdbSeriesId: null, isMovieMatch: false, isMovieCandidate: true);

        // Assert
        result.ShouldBe("Match movie");
    }

    [Fact]
    public void ReturnsFixMatchForAMovieCandidateWithATmdbMatch()
    {
        // Act
        string result = ProgramHeader.GetMatchButtonLabel(tvdbSeriesId: null, isMovieMatch: true, isMovieCandidate: true);

        // Assert
        result.ShouldBe("Fix Match");
    }
}
