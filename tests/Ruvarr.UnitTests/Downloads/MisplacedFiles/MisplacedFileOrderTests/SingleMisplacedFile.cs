using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.MisplacedFiles;
using Ruvarr.Programs.Domain;

using Shouldly;

using static Ruvarr.UnitTests.Downloads.MisplacedFiles.MisplacedFileOrderTests.RenumberedSeries;

namespace Ruvarr.UnitTests.Downloads.MisplacedFiles.MisplacedFileOrderTests;

public sealed class SingleMisplacedFile
{
    private readonly RenumberedSeries _series = new();

    [Fact]
    public void WhenEveryFileIsAtItsSlot_QueuesNothing()
    {
        // Arrange
        RuvEpisode a = _series.Episode(101);
        _series.Imported(a, 101, 1);
        _series.InSonarr(101, 1, Ruv);

        // Act & Assert
        _series.Next().ShouldBeEmpty();
    }

    [Fact]
    public void WhenTheMoversNewSlotHasNoFile_QueuesTheMoverOnly()
    {
        // Arrange
        RuvEpisode mover = _series.Episode(101);
        _series.Episode(102);
        DownloadQueueItem misplaced = _series.Imported(mover, 101, 1);
        _series.InSonarr(101, 2);
        _series.InSonarr(102, 1, Ruv);

        // Act
        IReadOnlyList<Redownload> next = _series.Next();

        // Assert
        Redownload redownload = next.ShouldHaveSingleItem();
        redownload.ShouldSatisfyAllConditions(
            () => redownload.Episode.ShouldBeSameAs(mover),
            () => redownload.MoverOf.ShouldBe([misplaced]),
            () => redownload.TakerOf.ShouldBeEmpty());
    }

    [Fact]
    public void WhenTheMoversNewSlotHoldsItsOwnFile_QueuesTheMover()
    {
        // Arrange
        RuvEpisode mover = _series.Episode(101);
        _series.Episode(102);
        _series.Imported(mover, 101, 2);
        DownloadQueueItem misplaced = _series.Imported(mover, 101, 1);
        _series.InSonarr(101, 2, Ruv);
        _series.InSonarr(102, 1, Ruv);

        // Act
        Redownload redownload = _series.Next().ShouldHaveSingleItem();

        // Assert
        redownload.Episode.ShouldBeSameAs(mover);
        redownload.MoverOf.ShouldBe([misplaced]);
    }

    [Fact]
    public void WhenTheMoversNewSlotHoldsAFileFromAnotherSource_QueuesNothing()
    {
        // Arrange
        RuvEpisode mover = _series.Episode(101);
        _series.Episode(102);
        _series.Imported(mover, 101, 1);
        _series.InSonarr(101, 2, "NTb");
        _series.InSonarr(102, 1, Ruv);

        // Act & Assert
        _series.Next().ShouldBeEmpty();
    }

    [Fact]
    public void WhenAFileFromAnotherSourceReplacedTheMoversOwnFileAtItsNewSlot_QueuesNothing()
    {
        // Arrange
        RuvEpisode mover = _series.Episode(101);
        _series.Episode(102);
        _series.Imported(mover, 101, 2);
        _series.Imported(mover, 101, 1);
        _series.InSonarr(101, 2, "NTb");
        _series.InSonarr(102, 1, Ruv);

        // Act & Assert
        _series.Next().ShouldBeEmpty();
    }

    [Fact]
    public void WhenTheOldSlotHoldsAFileFromAnotherSource_QueuesNothing()
    {
        // Arrange
        RuvEpisode mover = _series.Episode(101);
        _series.Episode(102);
        _series.Imported(mover, 101, 1);
        _series.InSonarr(101, 2);
        _series.InSonarr(102, 1, "NTb");

        // Act & Assert
        _series.Next().ShouldBeEmpty();
    }

    [Fact]
    public void WhenTheMoverIsAwaitingImportAtItsNewSlot_QueuesNothing()
    {
        // Arrange
        RuvEpisode mover = _series.Episode(101);
        _series.Episode(102);
        DownloadQueueItem misplaced = _series.Imported(mover, 101, 1);
        misplaced.MarkMoverRedownloadQueued();
        _series.AwaitingImport(mover, (101, 1, 2));
        _series.InSonarr(101, 2, Ruv);
        _series.InSonarr(102, 1, Ruv);

        // Act & Assert
        _series.Next().ShouldBeEmpty();
    }

    [Fact]
    public void WhenTheMoverIsConfirmedAtItsNewSlot_QueuesTheTaker()
    {
        // Arrange
        RuvEpisode mover = _series.Episode(101);
        RuvEpisode taker = _series.Episode(102);
        DownloadQueueItem misplaced = _series.Imported(mover, 101, 1);
        misplaced.MarkMoverRedownloadQueued();
        _series.Imported(mover, 101, 2);
        _series.InSonarr(101, 2, Ruv);
        _series.InSonarr(102, 1, Ruv);

        // Act
        Redownload redownload = _series.Next().ShouldHaveSingleItem();

        // Assert
        redownload.ShouldSatisfyAllConditions(
            () => redownload.Episode.ShouldBeSameAs(taker),
            () => redownload.TakerOf.ShouldBe([misplaced]),
            () => redownload.MoverOf.ShouldBeEmpty());
    }

    [Fact]
    public void WhenTheMoverWasAlreadyQueued_DoesNotQueueItAgain()
    {
        // Arrange
        RuvEpisode mover = _series.Episode(101);
        _series.Episode(102);
        DownloadQueueItem misplaced = _series.Imported(mover, 101, 1);
        misplaced.MarkMoverRedownloadQueued();
        _series.InSonarr(101, 2);
        _series.InSonarr(102, 1, Ruv);

        // Act & Assert
        _series.Next().ShouldBeEmpty();
    }

    [Fact]
    public void WhenTheTakerWasAlreadyQueued_DoesNotQueueItAgain()
    {
        // Arrange
        RuvEpisode mover = _series.Episode(101);
        _series.Episode(102);
        DownloadQueueItem misplaced = _series.Imported(mover, 101, 1);
        misplaced.MarkMoverRedownloadQueued();
        misplaced.MarkTakerRedownloadQueued();
        _series.Imported(mover, 101, 2);
        _series.InSonarr(101, 2, Ruv);
        _series.InSonarr(102, 1, Ruv);

        // Act & Assert
        _series.Next().ShouldBeEmpty();
    }

    [Fact]
    public void WhenNoRuvEpisodeIsLinkedToTheIdAtTheOldSlot_QueuesNoTaker()
    {
        // Arrange
        RuvEpisode mover = _series.Episode(101);
        DownloadQueueItem misplaced = _series.Imported(mover, 101, 1);
        misplaced.MarkMoverRedownloadQueued();
        _series.Imported(mover, 101, 2);
        _series.InSonarr(101, 2, Ruv);
        _series.InSonarr(102, 1, Ruv);

        // Act & Assert
        _series.Next().ShouldBeEmpty();
    }

    [Fact]
    public void WhenSonarrDoesNotListTheMoversId_QueuesNothing()
    {
        // Arrange
        RuvEpisode mover = _series.Episode(101);
        _series.Episode(102);
        _series.Imported(mover, 101, 1);
        _series.InSonarr(102, 1, Ruv);

        // Act & Assert
        _series.Next().ShouldBeEmpty();
    }

    [Fact]
    public void WhenAMultiEpisodeFilesIdsSwappedWithinIt_QueuesNothing()
    {
        // Arrange
        RuvEpisode episode = _series.Episode([101, 102]);
        _series.Imported(episode, (101, 1, 1), (102, 1, 2));
        _series.InSonarr(101, 2, Ruv);
        _series.InSonarr(102, 1, Ruv);

        // Act & Assert
        _series.Next().ShouldBeEmpty();
    }

    [Fact]
    public void WhenAMultiEpisodeFileMovedToEmptySlots_QueuesItsEpisode()
    {
        // Arrange
        RuvEpisode mover = _series.Episode([101, 102]);
        _series.Episode(103);
        _series.Episode(104);
        DownloadQueueItem misplaced = _series.Imported(mover, (101, 1, 1), (102, 1, 2));
        _series.InSonarr(101, 3);
        _series.InSonarr(102, 4);
        _series.InSonarr(103, 1, Ruv);
        _series.InSonarr(104, 2, Ruv);

        // Act
        Redownload redownload = _series.Next().ShouldHaveSingleItem();

        // Assert
        redownload.Episode.ShouldBeSameAs(mover);
        redownload.MoverOf.ShouldBe([misplaced]);
    }

    [Fact]
    public void WhenAMultiEpisodeFileWasConfirmedAtItsNewSlots_QueuesEveryTaker()
    {
        // Arrange
        RuvEpisode mover = _series.Episode([101, 102]);
        RuvEpisode first = _series.Episode(103);
        RuvEpisode second = _series.Episode(104);
        DownloadQueueItem misplaced = _series.Imported(mover, (101, 1, 1), (102, 1, 2));
        misplaced.MarkMoverRedownloadQueued();
        _series.Imported(mover, (101, 1, 3), (102, 1, 4));
        _series.InSonarr(101, 3, Ruv);
        _series.InSonarr(102, 4, Ruv);
        _series.InSonarr(103, 1, Ruv);
        _series.InSonarr(104, 2, Ruv);

        // Act
        IReadOnlyList<Redownload> next = _series.Next();

        // Assert
        next.Select(x => x.Episode).ShouldBe([first, second], ignoreOrder: true);
        next.ShouldAllBe(x => x.TakerOf.Single() == misplaced);
    }

    [Fact]
    public void WhenAnOlderItemRecordedTheSlot_JudgesOnlyTheNewestItem()
    {
        // Arrange
        RuvEpisode a = _series.Episode(101);
        RuvEpisode b = _series.Episode(102);
        _series.Imported(a, 101, 1);
        _series.Imported(b, 102, 1);
        _series.InSonarr(101, 2);
        _series.InSonarr(102, 1, Ruv);

        // Act & Assert
        _series.Next().ShouldBeEmpty();
    }
}
