using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.Domain.DownloadQueueItemTests;

public sealed class Repair
{
    [Fact]
    public void Create_IsNotARepair()
    {
        // Act
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());

        // Assert
        sut.IsRepair.ShouldBeFalse();
    }

    [Fact]
    public void CreateRepair_IsAPendingRepairOfTheEpisode()
    {
        // Arrange
        RuvEpisode episode = new RuvEpisodeBuilder().Build();

        // Act
        DownloadQueueItem sut = DownloadQueueItem.CreateRepair(episode);

        // Assert
        sut.ShouldSatisfyAllConditions(
            () => sut.IsRepair.ShouldBeTrue(),
            () => sut.Episode.ShouldBeSameAs(episode),
            () => sut.Status.ShouldBe(DownloadQueueStatus.Pending));
    }

    [Fact]
    public void NewItem_HasQueuedNoRedownload()
    {
        // Act
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());

        // Assert
        sut.ShouldSatisfyAllConditions(
            () => sut.MoverRedownloadQueuedAt.ShouldBeNull(),
            () => sut.TakerRedownloadQueuedAt.ShouldBeNull());
    }

    [Fact]
    public void MarkMoverRedownloadQueued_RecordsUtcNow()
    {
        // Arrange
        DownloadQueueItem sut = new DownloadQueueItemBuilder().Downloaded().Build();
        DateTime before = DateTime.UtcNow;

        // Act
        sut.MarkMoverRedownloadQueued();

        // Assert
        sut.MoverRedownloadQueuedAt.ShouldNotBeNull().ShouldBeInRange(before, DateTime.UtcNow);
        sut.TakerRedownloadQueuedAt.ShouldBeNull();
    }

    [Fact]
    public void MarkTakerRedownloadQueued_RecordsUtcNow()
    {
        // Arrange
        DownloadQueueItem sut = new DownloadQueueItemBuilder().Downloaded().Build();
        DateTime before = DateTime.UtcNow;

        // Act
        sut.MarkTakerRedownloadQueued();

        // Assert
        sut.TakerRedownloadQueuedAt.ShouldNotBeNull().ShouldBeInRange(before, DateTime.UtcNow);
        sut.MoverRedownloadQueuedAt.ShouldBeNull();
    }

    [Fact]
    public void MarkMoverRedownloadQueued_KeepsTheFirstTime()
    {
        // Arrange
        DownloadQueueItem sut = new DownloadQueueItemBuilder().Downloaded().Build();
        sut.MarkMoverRedownloadQueued();
        DateTime first = sut.MoverRedownloadQueuedAt!.Value;

        // Act
        sut.MarkMoverRedownloadQueued();

        // Assert
        sut.MoverRedownloadQueuedAt.ShouldBe(first);
    }
}
