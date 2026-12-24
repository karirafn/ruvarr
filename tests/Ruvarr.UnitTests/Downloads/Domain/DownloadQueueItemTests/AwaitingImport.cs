using Ruvarr.Downloads.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.Domain.DownloadQueueItemTests;

public sealed class AwaitingImport
{
    private static DownloadQueueItem DownloadingItem()
    {
        DownloadQueueItem item = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());
        item.MarkDownloading();
        return item;
    }

    [Fact]
    public void NewItem_IsNotAwaitingImport()
    {
        // Act
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());

        // Assert
        sut.AwaitingImportSince.ShouldBeNull();
    }

    [Fact]
    public void MarkImportRequested_SetsAwaitingImportSinceToUtcNow()
    {
        // Arrange
        DownloadQueueItem sut = DownloadingItem();
        DateTime before = DateTime.UtcNow;

        // Act
        sut.MarkImportRequested();

        // Assert
        sut.AwaitingImportSince.ShouldNotBeNull();
        sut.AwaitingImportSince.Value.ShouldBeInRange(before, DateTime.UtcNow);
    }

    [Fact]
    public void MarkImportRequested_WhenNotDownloading_Throws()
    {
        // Arrange
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());

        // Act & Assert
        Should.Throw<InvalidOperationException>(sut.MarkImportRequested);
        sut.AwaitingImportSince.ShouldBeNull();
    }

    [Fact]
    public void MarkDownloaded_KeepsAwaitingImportSince()
    {
        // Arrange
        DownloadQueueItem sut = DownloadingItem();
        sut.MarkImportRequested();
        DateTime? requested = sut.AwaitingImportSince;

        // Act
        sut.MarkDownloaded();

        // Assert
        sut.AwaitingImportSince.ShouldBe(requested);
    }

    [Fact]
    public void ClearAwaitingImport_ClearsAwaitingImportSince()
    {
        // Arrange
        DownloadQueueItem sut = DownloadingItem();
        sut.MarkImportRequested();
        sut.MarkDownloaded();

        // Act
        sut.ClearAwaitingImport();

        // Assert
        sut.AwaitingImportSince.ShouldBeNull();
    }

    [Fact]
    public void MarkFailed_ClearsAwaitingImportSince()
    {
        // Arrange
        DownloadQueueItem sut = DownloadingItem();
        sut.MarkImportRequested();
        sut.MarkDownloaded();

        // Act
        sut.MarkFailed("Sonarr did not import the file");

        // Assert
        sut.AwaitingImportSince.ShouldBeNull();
    }
}
