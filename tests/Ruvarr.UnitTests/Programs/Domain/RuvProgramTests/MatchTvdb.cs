using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Events;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvProgramTests;

public sealed class MatchTvdb
{
    [Fact]
    public void SetsSeries()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        TvdbSeries series = new TvdbSeriesBuilder().Build();

        // Act
        sut.MatchTvdb(series);

        // Assert
        sut.Series.ShouldBe(series);
    }

    [Fact]
    public void SetsMatchedToUtcNow()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        DateTime before = DateTime.UtcNow;

        // Act
        sut.MatchTvdb(new TvdbSeriesBuilder().Build());

        // Assert
        sut.Matched.ShouldNotBeNull();
        sut.Matched.Value.ShouldBeInRange(before, DateTime.UtcNow);
    }

    [Fact]
    public void ClearsNextLookup()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.ScheduleLookup();
        sut.NextLookup.ShouldNotBeNull();

        // Act
        sut.MatchTvdb(new TvdbSeriesBuilder().Build());

        // Assert
        sut.NextLookup.ShouldBeNull();
    }

    [Fact]
    public void IncrementsLookupCount()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();

        // Act
        sut.MatchTvdb(new TvdbSeriesBuilder().Build());

        // Assert
        sut.LookupCount.ShouldBe(1);
    }

    [Fact]
    public void RaisesProgramMatchedTvdbEvent()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithRuvId(42).WithName("Test Program").Build();
        sut.ClearDomainEvents();

        // Act
        sut.MatchTvdb(new TvdbSeriesBuilder().Build());

        // Assert
        ProgramMatchedTvdbEvent @event = sut.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ProgramMatchedTvdbEvent>();
        @event.RuvId.ShouldBe(42);
        @event.Name.ShouldBe("Test Program");
    }

    [Fact]
    public void ClearsManualSeasonsWhenMatchedToADifferentSeries()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.MatchTvdb(new TvdbSeriesBuilder().WithId(1000).Build());
        sut.SetManualSeasons([2], [1, 2]);

        // Act
        sut.MatchTvdb(new TvdbSeriesBuilder().WithId(2000).Build());

        // Assert
        sut.ManualSeasons.ShouldBeNull();
    }

    [Fact]
    public void KeepsManualSeasonsWhenRematchedToTheSameSeries()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.MatchTvdb(new TvdbSeriesBuilder().WithId(1000).Build());
        sut.SetManualSeasons([2], [1, 2]);

        // Act
        sut.MatchTvdb(new TvdbSeriesBuilder().WithId(1000).Build());

        // Assert
        sut.ManualSeasons!.Numbers.ShouldBe([2]);
    }

    [Fact]
    public void ClearsMovie()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.MatchTmdb(new TmdbMovieBuilder().Build());

        // Act
        sut.MatchTvdb(new TvdbSeriesBuilder().Build());

        // Assert
        sut.Movie.ShouldBeNull();
    }

    private static RuvProgram ProgramWithLinkedEpisodes(int seriesTvdbId, out RuvEpisode automatic, out RuvEpisode manual, bool matchSeries = true)
    {
        RuvProgram program = new RuvProgramBuilder().WithMultipleEpisodes().Build();
        if (matchSeries)
        {
            program.MatchTvdb(new TvdbSeriesBuilder().WithId(seriesTvdbId).Build());
        }

        program.TryAddEpisode("ep-a", new Uri("http://ruv.is/a"), "A", "d", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        program.TryAddEpisode("ep-m", new Uri("http://ruv.is/m"), "M", "d", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        automatic = program.Episodes.Single(x => x.RuvId == "ep-a");
        manual = program.Episodes.Single(x => x.RuvId == "ep-m");
        automatic.Match(11, 1, 1, SonarrStatuses.NotTracked, MatchOrigin.Automatic);
        manual.Match(12, 1, 2, SonarrStatuses.NotTracked, MatchOrigin.Manual);
        return program;
    }

    [Fact]
    public void UnmatchesEveryEpisodeWhenTheSeriesChanges()
    {
        // Arrange
        RuvProgram sut = ProgramWithLinkedEpisodes(1000, out RuvEpisode automatic, out RuvEpisode manual);

        // Act
        sut.MatchTvdb(new TvdbSeriesBuilder().WithId(2000).Build());

        // Assert
        foreach (RuvEpisode episode in new[] { automatic, manual })
        {
            episode.TvdbEpisodes.ShouldBeEmpty();
            episode.Matched.ShouldBeNull();
            episode.MatchOrigin.ShouldBeNull();
            episode.LookupCount.ShouldBe(0);
            episode.NextLookup.ShouldBeNull();
            episode.DomainEvents.OfType<EpisodeUnmatchedEvent>().Count().ShouldBe(1);
        }
    }

    [Fact]
    public void UnmatchesEveryEpisodeWhenTheProgramHadNoSeries()
    {
        // Arrange
        RuvProgram sut = ProgramWithLinkedEpisodes(1000, out RuvEpisode automatic, out RuvEpisode manual, matchSeries: false);

        // Act
        sut.MatchTvdb(new TvdbSeriesBuilder().WithId(2000).Build());

        // Assert
        automatic.TvdbEpisodes.ShouldBeEmpty();
        manual.TvdbEpisodes.ShouldBeEmpty();
    }

    [Fact]
    public void KeepsEpisodeLinksWhenTheSeriesIsTheSame()
    {
        // Arrange
        RuvProgram sut = ProgramWithLinkedEpisodes(1000, out RuvEpisode automatic, out RuvEpisode manual);
        DateTime? matched = automatic.Matched;

        // Act
        sut.MatchTvdb(new TvdbSeriesBuilder().WithId(1000).Build());

        // Assert
        automatic.TvdbEpisodes.Count.ShouldBe(1);
        manual.TvdbEpisodes.Count.ShouldBe(1);
        automatic.MatchOrigin.ShouldBe(MatchOrigin.Automatic);
        manual.MatchOrigin.ShouldBe(MatchOrigin.Manual);
        automatic.Matched.ShouldBe(matched);
    }

    [Fact]
    public void ClearsIsLeftUnmatchedOnEveryEpisodeWhenTheSeriesChanges()
    {
        // Arrange
        RuvProgram sut = ProgramWithLinkedEpisodes(1000, out RuvEpisode automatic, out RuvEpisode manual);
        automatic.LeaveUnmatched();
        manual.LeaveUnmatched();

        // Act
        sut.MatchTvdb(new TvdbSeriesBuilder().WithId(2000).Build());

        // Assert
        automatic.IsLeftUnmatched.ShouldBeFalse();
        manual.IsLeftUnmatched.ShouldBeFalse();
    }

    [Fact]
    public void KeepsIsLeftUnmatchedWhenTheSeriesIsTheSame()
    {
        // Arrange
        RuvProgram sut = ProgramWithLinkedEpisodes(1000, out RuvEpisode automatic, out _);
        automatic.LeaveUnmatched();

        // Act
        sut.MatchTvdb(new TvdbSeriesBuilder().WithId(1000).Build());

        // Assert
        automatic.IsLeftUnmatched.ShouldBeTrue();
    }
}
