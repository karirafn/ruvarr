using Ruvarr.Programs.Domain;

using Shouldly;

using static Ruvarr.UnitTests.Downloads.MisplacedFiles.MisplacedFileOrderTests.RenumberedSeries;

namespace Ruvarr.UnitTests.Downloads.MisplacedFiles.MisplacedFileOrderTests;

public sealed class MisplacedEpisodeFileIds
{
    private readonly RenumberedSeries _series = new();

    [Fact]
    public void FileLeftAtTheOldSlot_IsMisplaced()
    {
        // Arrange
        RuvEpisode mover = _series.Episode(101);
        _series.Episode(102);
        _series.Imported(mover, 101, 1);
        _series.InSonarr(101, 2);
        _series.InSonarr(102, 1, Ruv);

        // Act & Assert: InSonarr gives the file at 102's slot the id 1102.
        _series.MisplacedEpisodeFileIds().ShouldBe([1102]);
    }

    [Fact]
    public void FileAtItsOwnSlot_IsNotMisplaced()
    {
        // Arrange
        RuvEpisode episode = _series.Episode(101);
        _series.Imported(episode, 101, 1);
        _series.InSonarr(101, 1, Ruv);

        // Act & Assert
        _series.MisplacedEpisodeFileIds().ShouldBeEmpty();
    }
}
