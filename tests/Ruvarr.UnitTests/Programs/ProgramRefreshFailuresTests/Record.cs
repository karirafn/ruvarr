using Ruvarr.ProgramRefreshQueue;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.ProgramRefreshFailuresTests;

public sealed class Record
{
    private readonly ProgramRefreshFailures _sut = new();

    [Fact]
    public void KeepsEachFailedStepOfAWatchedProgram()
    {
        // Arrange
        _sut.Watch(1);

        // Act
        _sut.Record(1, RefreshStep.Ruv);
        _sut.Record(1, RefreshStep.Tvdb);

        // Assert
        _sut.Take(1).ShouldBe(new RefreshStepFailures(Ruv: true, Tvdb: true));
    }

    [Fact]
    public void IgnoresAProgramThatIsNotWatched()
    {
        // Act
        _sut.Record(1, RefreshStep.Ruv);

        // Assert
        _sut.Take(1).Any.ShouldBeFalse();
    }

    [Fact]
    public void WatchingAgainForgetsEarlierFailures()
    {
        // Arrange
        _sut.Watch(1);
        _sut.Record(1, RefreshStep.Tvdb);

        // Act
        _sut.Watch(1);

        // Assert
        _sut.Take(1).Any.ShouldBeFalse();
    }

    [Fact]
    public void TakingStopsWatching()
    {
        // Arrange
        _sut.Watch(1);
        _sut.Take(1);

        // Act
        _sut.Record(1, RefreshStep.Ruv);

        // Assert
        _sut.Take(1).Any.ShouldBeFalse();
    }
}
