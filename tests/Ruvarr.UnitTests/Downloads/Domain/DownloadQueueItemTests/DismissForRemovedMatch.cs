using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.Domain.DownloadQueueItemTests;

public sealed class DismissForRemovedMatch
{
    public static TheoryData<string> DismissableStates => ["Pending", "PendingRepair", "Failed", "Exhausted"];

    [Theory]
    [MemberData(nameof(DismissableStates))]
    public void RaisesDownloadDismissedEvent(string state)
    {
        // Arrange
        DownloadQueueItem sut = state switch
        {
            "Pending" => new DownloadQueueItemBuilder().Build(),
            "PendingRepair" => new DownloadQueueItemBuilder().AsRepair().Build(),
            "Failed" => new DownloadQueueItemBuilder().Failed("reason").Build(),
            _ => new DownloadQueueItemBuilder().Exhausted().Build(),
        };
        sut.ClearDomainEvents();

        // Act
        sut.DismissForRemovedMatch();

        // Assert
        sut.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DownloadDismissedEvent>().Item.ShouldBe(sut);
    }

    [Fact]
    public void ThrowsInvalidOperation_WhenDownloading()
    {
        // Arrange
        DownloadQueueItem sut = new DownloadQueueItemBuilder().Build();
        sut.MarkDownloading();

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => sut.DismissForRemovedMatch());
    }

    [Fact]
    public void ThrowsInvalidOperation_WhenComplete()
    {
        // Arrange
        DownloadQueueItem sut = new DownloadQueueItemBuilder().Downloaded().Build();

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => sut.DismissForRemovedMatch());
    }
}
