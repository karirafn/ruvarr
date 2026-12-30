using Ruvarr.Infrastructure.Tvdb.Models;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.SeasonConstraintTests;

public sealed class SelectByAirDate
{
    private static readonly int[] YearSeasons = [1987, 1998, 2024];
    private static readonly int[] RegularSeasons = [1, 2, 3, 4];
    private static readonly DateOnly FirstRunDate = new(2023, 1, 26);

    private const string OnTheDate = "2023-01-26";
    private const string AnotherDate = "2020-11-10";

    private static Episode Candidate(int id, int season, string? aired) =>
        new TvdbEpisodeDataBuilder().WithId(id).WithSeasonNumber(season).WithAired(aired).Build();

    [Theory]
    [InlineData(1, 3)]
    [InlineData(3, 3)]
    public void NoDeclaredSeason_ReturnsTheOnlyCandidateAiredOnTheDate(int firstSeason, int secondSeason)
    {
        // Arrange
        SeasonConstraint sut = SeasonConstraint.Resolve(0, RegularSeasons);

        // Act
        Episode? result = sut.SelectByAirDate(
            [Candidate(1, firstSeason, AnotherDate), Candidate(2, secondSeason, OnTheDate)],
            FirstRunDate);

        // Assert
        result!.Id.ShouldBe(2);
    }

    [Theory]
    [InlineData(AnotherDate, "2023-01-27")]
    [InlineData(OnTheDate, OnTheDate)]
    public void ReturnsNothingUnlessExactlyOneCandidateAiredOnTheDate(string firstAired, string secondAired)
    {
        // Arrange
        SeasonConstraint sut = SeasonConstraint.Resolve(0, RegularSeasons);

        // Act
        Episode? result = sut.SelectByAirDate(
            [Candidate(1, 1, firstAired), Candidate(2, 3, secondAired)],
            FirstRunDate);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public void ReturnsTheSeasonConstrainedSelectionWhateverItsAirDate()
    {
        // Arrange
        SeasonConstraint sut = SeasonConstraint.Resolve(4, RegularSeasons);

        // Act
        Episode? result = sut.SelectByAirDate(
            [Candidate(301, 3, OnTheDate), Candidate(401, 4, AnotherDate)],
            FirstRunDate);

        // Assert
        result!.Id.ShouldBe(401);
    }

    [Fact]
    public void Strict_ChoosesOnlyAmongCandidatesInTheDeclaredSeasons()
    {
        // Arrange
        SeasonConstraint sut = SeasonConstraint.Resolve(1998, YearSeasons);

        // Act
        Episode? result = sut.SelectByAirDate(
            [Candidate(1, 1998, AnotherDate), Candidate(2, 1998, OnTheDate), Candidate(3, 2024, OnTheDate)],
            FirstRunDate);

        // Assert
        result!.Id.ShouldBe(2);
    }

    [Fact]
    public void Strict_NeverChoosesACandidateOutsideTheDeclaredSeasons()
    {
        // Arrange
        SeasonConstraint sut = SeasonConstraint.Resolve(1998, YearSeasons);

        // Act
        Episode? result = sut.SelectByAirDate(
            [Candidate(1, 1998, AnotherDate), Candidate(2, 1998, AnotherDate), Candidate(3, 2024, OnTheDate)],
            FirstRunDate);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public void Preferred_ChoosesOnlyAmongSeveralCandidatesInTheDeclaredSeasons()
    {
        // Arrange
        SeasonConstraint sut = SeasonConstraint.Resolve(4, RegularSeasons);

        // Act
        Episode? result = sut.SelectByAirDate(
            [Candidate(401, 4, AnotherDate), Candidate(402, 4, OnTheDate), Candidate(301, 3, OnTheDate)],
            FirstRunDate);

        // Assert
        result!.Id.ShouldBe(402);
    }

    [Fact]
    public void Preferred_ChoosesAmongAllCandidatesWhenNoneIsInTheDeclaredSeasons()
    {
        // Arrange
        SeasonConstraint sut = SeasonConstraint.Resolve(4, RegularSeasons);

        // Act
        Episode? result = sut.SelectByAirDate(
            [Candidate(101, 1, AnotherDate), Candidate(301, 3, OnTheDate)],
            FirstRunDate);

        // Assert
        result!.Id.ShouldBe(301);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("26.01.2023")]
    [InlineData("2023-01-26T00:00:00")]
    public void NeverChoosesACandidateWithoutAReadableAirDate(string? aired)
    {
        // Arrange
        SeasonConstraint sut = SeasonConstraint.Resolve(0, RegularSeasons);

        // Act
        Episode? result = sut.SelectByAirDate(
            [Candidate(1, 1, aired), Candidate(2, 3, AnotherDate)],
            FirstRunDate);

        // Assert
        result.ShouldBeNull();
    }
}
