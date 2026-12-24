using Ruvarr.Downloads.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.Domain.DownloadQueueItemTests;

public sealed class ImportedEpisodes
{
    private static DownloadQueueItem DownloadingItem()
    {
        DownloadQueueItem item = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());
        item.MarkDownloading();
        return item;
    }

    [Fact]
    public void NewItem_HasNoImportedEpisodes()
    {
        // Act
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());

        // Assert
        sut.ImportedEpisodes.ShouldBeEmpty();
    }

    [Fact]
    public void MarkImportRequestedWithEpisodes_RecordsThemInOrder()
    {
        // Arrange
        DownloadQueueItem sut = DownloadingItem();

        // Act
        sut.MarkImportRequested([new ImportedEpisode(5002, 1, 2), new ImportedEpisode(5001, 0, 1)]);

        // Assert
        sut.ImportedEpisodes.ShouldBe([new ImportedEpisode(5002, 1, 2), new ImportedEpisode(5001, 0, 1)]);
    }

    [Fact]
    public void MarkImportRequestedWithEpisodes_SetsAwaitingImportSinceToUtcNow()
    {
        // Arrange
        DownloadQueueItem sut = DownloadingItem();
        DateTime before = DateTime.UtcNow;

        // Act
        sut.MarkImportRequested([new ImportedEpisode(5001, 1, 1)]);

        // Assert
        sut.AwaitingImportSince.ShouldNotBeNull();
        sut.AwaitingImportSince.Value.ShouldBeInRange(before, DateTime.UtcNow);
    }

    [Fact]
    public void MarkImportRequestedWithEpisodes_WhenNotDownloading_ThrowsAndRecordsNothing()
    {
        // Arrange
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => sut.MarkImportRequested([new ImportedEpisode(5001, 1, 1)]));
        sut.ImportedEpisodes.ShouldBeEmpty();
    }

    [Fact]
    public void MarkImportRequestedAgain_ReplacesTheRecords()
    {
        // Arrange
        DownloadQueueItem sut = DownloadingItem();
        sut.MarkImportRequested([new ImportedEpisode(5001, 1, 1), new ImportedEpisode(5002, 1, 2)]);

        // Act
        sut.MarkImportRequested([new ImportedEpisode(5003, 2, 1)]);

        // Assert
        sut.ImportedEpisodes.ShouldBe([new ImportedEpisode(5003, 2, 1)]);
    }

    [Fact]
    public void MarkImportRequestedWithoutEpisodes_RecordsNothing()
    {
        // Arrange
        DownloadQueueItem sut = DownloadingItem();

        // Act
        sut.MarkImportRequested();

        // Assert
        sut.ImportedEpisodes.ShouldBeEmpty();
    }

    [Fact]
    public void MarkFailed_ClearsImportedEpisodes()
    {
        // Arrange
        DownloadQueueItem sut = DownloadingItem();
        sut.MarkImportRequested([new ImportedEpisode(5001, 1, 1)]);
        sut.MarkDownloaded();

        // Act
        sut.MarkFailed("Sonarr did not import the file");

        // Assert
        sut.ImportedEpisodes.ShouldBeEmpty();
    }
}
