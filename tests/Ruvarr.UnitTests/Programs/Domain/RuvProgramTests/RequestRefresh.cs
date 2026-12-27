using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Events;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvProgramTests;

public sealed class RequestRefresh
{
    [Fact]
    public void RaisesProgramRefreshRequestedEvent()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithRuvId(42).WithName("Test Program").Build();
        sut.ClearDomainEvents();

        // Act
        sut.RequestRefresh();

        // Assert
        ProgramRefreshRequestedEvent @event = sut.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ProgramRefreshRequestedEvent>();
        @event.RuvId.ShouldBe(42);
        @event.Name.ShouldBe("Test Program");
    }

    [Fact]
    public void MarksTheRefreshAsNotUserRequestedByDefault()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.ClearDomainEvents();

        // Act
        sut.RequestRefresh();

        // Assert
        sut.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ProgramRefreshRequestedEvent>().UserRequested.ShouldBeFalse();
    }

    [Fact]
    public void MarksTheRefreshAsUserRequestedWhenTheUserAsked()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.ClearDomainEvents();

        // Act
        sut.RequestRefresh(userRequested: true);

        // Assert
        sut.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ProgramRefreshRequestedEvent>().UserRequested.ShouldBeTrue();
    }

    [Fact]
    public void SetsHasSeriesToTrueWhenProgramHasSeries()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.MatchTvdb(new TvdbSeriesBuilder().Build());
        sut.ClearDomainEvents();

        // Act
        sut.RequestRefresh();

        // Assert
        ProgramRefreshRequestedEvent @event = sut.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ProgramRefreshRequestedEvent>();
        @event.HasSeries.ShouldBeTrue();
    }

    [Fact]
    public void SetsHasSeriesToFalseWhenProgramHasNoSeries()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.ClearDomainEvents();

        // Act
        sut.RequestRefresh();

        // Assert
        ProgramRefreshRequestedEvent @event = sut.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ProgramRefreshRequestedEvent>();
        @event.HasSeries.ShouldBeFalse();
    }

    [Fact]
    public void SetsHasMultipleEpisodesFromProgram()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithMultipleEpisodes().Build();
        sut.ClearDomainEvents();

        // Act
        sut.RequestRefresh();

        // Assert
        ProgramRefreshRequestedEvent @event = sut.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ProgramRefreshRequestedEvent>();
        @event.HasMultipleEpisodes.ShouldBeTrue();
    }

    [Fact]
    public void RequestsMatchRecheckForAMatchedSeries()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithMultipleEpisodes().Build();
        sut.MatchTvdb(new TvdbSeriesBuilder().Build());

        // Act
        sut.RequestRefresh();

        // Assert
        sut.MatchRecheckRequested.ShouldBeTrue();
    }

    [Fact]
    public void DoesNotRequestMatchRecheckWithoutASeries()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithMultipleEpisodes().Build();

        // Act
        sut.RequestRefresh();

        // Assert
        sut.MatchRecheckRequested.ShouldBeFalse();
    }

    [Fact]
    public void DoesNotRequestMatchRecheckForAOneOffProgram()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithMultipleEpisodes(false).Build();
        sut.MatchTvdb(new TvdbSeriesBuilder().Build());

        // Act
        sut.RequestRefresh();

        // Assert
        sut.MatchRecheckRequested.ShouldBeFalse();
    }
}
