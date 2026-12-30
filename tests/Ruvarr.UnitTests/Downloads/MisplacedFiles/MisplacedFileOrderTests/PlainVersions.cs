using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.MisplacedFiles;
using Ruvarr.Programs.Domain;

using Shouldly;

using static Ruvarr.UnitTests.Downloads.MisplacedFiles.MisplacedFileOrderTests.RenumberedSeries;

namespace Ruvarr.UnitTests.Downloads.MisplacedFiles.MisplacedFileOrderTests;

// TVDB id 101 moved from slot 1 to slot 2, and 102 now has slot 1 with 101's file in it.
public sealed class PlainVersions
{
    private static readonly DateTime Early = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly RenumberedSeries _series = new();

    private void GivenTheMoversNewSlot(string? releaseGroup)
    {
        _series.InSonarr(101, 2, releaseGroup);
        _series.InSonarr(102, 1, Ruv);
    }

    private void GivenAMisplacedFileWhoseMoverWasQueued(RuvEpisode mover)
    {
        DownloadQueueItem misplaced = _series.Imported(mover, 101, 1);
        misplaced.MarkMoverRedownloadQueued();
    }

    [Fact]
    public void WhenTheMisplacedFileIsEnglishSubtitled_QueuesItsPlainVersionAsTheMover()
    {
        // Arrange
        RuvEpisode english = _series.EnglishEpisode([101], Early);
        RuvEpisode plain = _series.Episode(101, Early.AddDays(1));
        DownloadQueueItem misplaced = _series.Imported(english, 101, 1);
        GivenTheMoversNewSlot(null);

        // Act
        Redownload redownload = _series.Next().ShouldHaveSingleItem();

        // Assert
        redownload.Episode.ShouldBeSameAs(plain);
        redownload.MoverOf.ShouldBe([misplaced]);
    }

    [Fact]
    public void WhenAPlainEpisodeCoversOnlySomeOfTheEnglishOnesLinks_QueuesTheEnglishOne()
    {
        // Arrange
        RuvEpisode english = _series.EnglishEpisode([101, 103], Early);
        _series.Episode(101, Early.AddDays(1));
        _series.Imported(english, (101, 1, 1), (103, 1, 3));
        GivenTheMoversNewSlot(null);
        _series.InSonarr(103, 3, Ruv);

        // Act & Assert
        _series.Next().ShouldHaveSingleItem().Episode.ShouldBeSameAs(english);
    }

    [Fact]
    public void WhenTheTakerHasBothVersions_QueuesTheEarliestPlainOne_AlsoWhenTheEnglishOneIsEarlier()
    {
        // Arrange
        RuvEpisode mover = _series.Episode(101);
        _series.EnglishEpisode([102], Early);
        _series.Episode(102, Early.AddDays(2));
        RuvEpisode earliestPlain = _series.Episode(102, Early.AddDays(1));
        GivenAMisplacedFileWhoseMoverWasQueued(mover);
        _series.Imported(mover, 101, 2);
        GivenTheMoversNewSlot(Ruv);

        // Act & Assert
        _series.Next().ShouldHaveSingleItem().Episode.ShouldBeSameAs(earliestPlain);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhenEitherVersionOfTheMoverIsConfirmedAtItsNewSlot_QueuesTheTaker(bool englishConfirmed)
    {
        // Arrange
        RuvEpisode english = _series.EnglishEpisode([101], Early);
        RuvEpisode plain = _series.Episode(101, Early.AddDays(1));
        RuvEpisode taker = _series.Episode(102);
        GivenAMisplacedFileWhoseMoverWasQueued(english);
        _series.Imported(englishConfirmed ? english : plain, 101, 2);
        GivenTheMoversNewSlot(Ruv);

        // Act & Assert
        _series.Next().ShouldHaveSingleItem().Episode.ShouldBeSameAs(taker);
    }

    [Fact]
    public void WhenThePlainVersionCoversMoreEpisodes_TheEnglishOnesImportAtItsOwnSlotConfirmsTheMover()
    {
        // Arrange
        RuvEpisode english = _series.EnglishEpisode([101], Early);
        _series.Episode([101, 103], Early.AddDays(1));
        RuvEpisode taker = _series.Episode(102);
        GivenAMisplacedFileWhoseMoverWasQueued(english);
        _series.Imported(english, 101, 2);
        GivenTheMoversNewSlot(Ruv);
        _series.InSonarr(103, 3);

        // Act & Assert
        _series.Next().ShouldHaveSingleItem().Episode.ShouldBeSameAs(taker);
    }
}
