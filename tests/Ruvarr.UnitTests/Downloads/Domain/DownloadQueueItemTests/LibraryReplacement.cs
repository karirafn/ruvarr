using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.Domain.DownloadQueueItemTests;

public sealed class LibraryReplacement
{
    [Fact]
    public void Create_ImportsUntrimmedFiles()
    {
        // Act
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());

        // Assert
        sut.ImportUntrimmed.ShouldBeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CreateLibraryReplacement_IsAPendingRepairThatKeepsTheUntrimmedChoice(bool importUntrimmed)
    {
        // Arrange
        RuvEpisode episode = new RuvEpisodeBuilder().Build();

        // Act
        DownloadQueueItem sut = DownloadQueueItem.CreateLibraryReplacement(episode, importUntrimmed);

        // Assert
        sut.ShouldSatisfyAllConditions(
            () => sut.IsRepair.ShouldBeTrue(),
            () => sut.ImportUntrimmed.ShouldBe(importUntrimmed),
            () => sut.Episode.ShouldBeSameAs(episode),
            () => sut.Status.ShouldBe(DownloadQueueStatus.Pending));
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(0.5, 0, false)]
    [InlineData(0, 1.2, false)]
    public void IsUntrimmed_IsTrueOnlyWithoutACut(double startCut, double endCut, bool expected)
    {
        // Arrange
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());

        // Act
        sut.RecordTrim(5, startCut, endCut);

        // Assert
        sut.IsUntrimmed.ShouldBe(expected);
    }

    [Fact]
    public void IsUntrimmed_TrimmingNeverRan_IsTrue() =>
        DownloadQueueItem.Create(new RuvEpisodeBuilder().Build()).IsUntrimmed.ShouldBeTrue();

    [Fact]
    public void DiscardUntrimmed_RaisesDownloadDiscarded()
    {
        // Arrange
        DownloadQueueItem sut = DownloadQueueItem.CreateLibraryReplacement(new RuvEpisodeBuilder().Build(), importUntrimmed: false);
        sut.MarkDownloading();
        sut.RecordTrim(5, 0, 0);

        // Act
        sut.DiscardUntrimmed();

        // Assert
        sut.DomainEvents.OfType<DownloadDiscardedEvent>().ShouldHaveSingleItem().Item.ShouldBeSameAs(sut);
    }

    [Fact]
    public void DiscardUntrimmed_ItemMayImportUntrimmed_Throws()
    {
        // Arrange
        DownloadQueueItem sut = DownloadQueueItem.CreateLibraryReplacement(new RuvEpisodeBuilder().Build(), importUntrimmed: true);
        sut.MarkDownloading();
        sut.RecordTrim(5, 0, 0);

        // Act & Assert
        Should.Throw<InvalidOperationException>(sut.DiscardUntrimmed);
    }

    [Fact]
    public void DiscardUntrimmed_TrimmedItem_Throws()
    {
        // Arrange
        DownloadQueueItem sut = DownloadQueueItem.CreateLibraryReplacement(new RuvEpisodeBuilder().Build(), importUntrimmed: false);
        sut.MarkDownloading();
        sut.RecordTrim(5, 1.5, 0);

        // Act & Assert
        Should.Throw<InvalidOperationException>(sut.DiscardUntrimmed);
    }
}
