using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Events;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvProgramTests;

public sealed class LeaveUnmatched
{
    private static RuvProgram MatchedSeriesWithEpisodes()
    {
        RuvProgram program = new RuvProgramBuilder().WithRuvId(42).WithName("Test Program").WithMultipleEpisodes().Build();
        program.TryAddEpisode("ep-1", new Uri("http://ruv.is/1"), "Þáttur 1", "d", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.TryAddEpisode("ep-2", new Uri("http://ruv.is/2"), "Þáttur 2", "d", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.MatchTvdb(new TvdbSeriesBuilder().WithId(7).Build());
        program.Episodes[0].Match(11, 1, 1, SonarrStatuses.NotTracked, MatchOrigin.Automatic);
        program.Episodes[1].LeaveUnmatched();
        program.SetManualSeasons([1], [1, 2]);
        program.SetMonitoredStatus(true);
        program.SetHasMissingEpisodes(true);
        program.RequestRefresh();
        program.ClearDomainEvents();
        return program;
    }

    [Fact]
    public void ClearsTheSeriesMatchAndEverythingThatDependsOnIt()
    {
        // Arrange
        RuvProgram sut = MatchedSeriesWithEpisodes();

        // Act
        sut.LeaveUnmatched();

        // Assert
        sut.ShouldSatisfyAllConditions(
            () => sut.Series.ShouldBeNull(),
            () => sut.Movie.ShouldBeNull(),
            () => sut.ManualSeasons.ShouldBeNull(),
            () => sut.Matched.ShouldBeNull(),
            () => sut.LookupCount.ShouldBe(0),
            () => sut.NextLookup.ShouldBeNull(),
            () => sut.MatchRecheckRequested.ShouldBeFalse(),
            () => sut.IsMonitored.ShouldBeFalse(),
            () => sut.HasMissingEpisodes.ShouldBeFalse(),
            () => sut.IsLeftUnmatched.ShouldBeTrue());
    }

    [Fact]
    public void UnmatchesEveryEpisodeAndClearsTheirOwnFlag()
    {
        // Arrange
        RuvProgram sut = MatchedSeriesWithEpisodes();

        // Act
        sut.LeaveUnmatched();

        // Assert
        sut.Episodes.ShouldAllBe(x => x.TvdbEpisodes.Count == 0 && x.Matched == null && !x.IsLeftUnmatched);
    }

    [Fact]
    public void ClearsTheMovieMatch()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithMovieCandidate().Build();
        sut.MatchTmdb(new TmdbMovieBuilder().Build());

        // Act
        sut.LeaveUnmatched();

        // Assert
        sut.ShouldSatisfyAllConditions(
            () => sut.Movie.ShouldBeNull(),
            () => sut.Matched.ShouldBeNull(),
            () => sut.IsLeftUnmatched.ShouldBeTrue());
    }

    [Fact]
    public void RaisesProgramUnmatchedEvent()
    {
        // Arrange
        RuvProgram sut = MatchedSeriesWithEpisodes();

        // Act
        sut.LeaveUnmatched();

        // Assert
        ProgramUnmatchedEvent @event = sut.DomainEvents.OfType<ProgramUnmatchedEvent>().ShouldHaveSingleItem();
        @event.RuvId.ShouldBe(42);
        @event.Name.ShouldBe("Test Program");
    }

    [Fact]
    public void RaisesTheMonitoredAndMissingEpisodesChanges()
    {
        // Arrange
        RuvProgram sut = MatchedSeriesWithEpisodes();

        // Act
        sut.LeaveUnmatched();

        // Assert
        sut.DomainEvents.OfType<ProgramMonitoredStatusChangedEvent>().ShouldHaveSingleItem().IsMonitored.ShouldBeFalse();
        sut.DomainEvents.OfType<ProgramMissingEpisodesChangedEvent>().ShouldHaveSingleItem().HasMissingEpisodes.ShouldBeFalse();
    }

    [Fact]
    public void ARefreshAfterwardsCarriesTheFlag()
    {
        // Arrange
        RuvProgram sut = MatchedSeriesWithEpisodes();
        sut.LeaveUnmatched();
        sut.ClearDomainEvents();

        // Act
        sut.RequestRefresh();

        // Assert
        sut.DomainEvents.OfType<ProgramRefreshRequestedEvent>().ShouldHaveSingleItem().IsLeftUnmatched.ShouldBeTrue();
        sut.MatchRecheckRequested.ShouldBeFalse();
    }

    [Fact]
    public void MatchTvdbAfterwardsClearsTheFlag()
    {
        // Arrange
        RuvProgram sut = MatchedSeriesWithEpisodes();
        sut.LeaveUnmatched();

        // Act
        sut.MatchTvdb(new TvdbSeriesBuilder().WithId(7).Build());

        // Assert
        sut.IsLeftUnmatched.ShouldBeFalse();
        sut.Series.ShouldNotBeNull();
    }

    [Fact]
    public void MatchTmdbAfterwardsClearsTheFlag()
    {
        // Arrange
        RuvProgram sut = MatchedSeriesWithEpisodes();
        sut.LeaveUnmatched();

        // Act
        sut.MatchTmdb(new TmdbMovieBuilder().Build());

        // Assert
        sut.IsLeftUnmatched.ShouldBeFalse();
        sut.Movie.ShouldNotBeNull();
    }
}
