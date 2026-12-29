using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.Domain.DownloadQueueItemTests;

public sealed class Discard
{
    [Fact]
    public void RaisesDownloadDiscardedEvent_WhenDownloading()
    {
        // Arrange
        DownloadQueueItem sut = new DownloadQueueItemBuilder().Build();
        sut.MarkDownloading();
        sut.ClearDomainEvents();

        // Act
        sut.Discard();

        // Assert
        sut.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DownloadDiscardedEvent>().Item.ShouldBeSameAs(sut);
    }

    [Fact]
    public void ThrowsInvalidOperation_WhenPending()
    {
        // Arrange
        DownloadQueueItem sut = new DownloadQueueItemBuilder().Build();

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => sut.Discard());
    }

    [Fact]
    public void ThrowsInvalidOperation_WhenFailed()
    {
        // Arrange
        DownloadQueueItem sut = new DownloadQueueItemBuilder().Failed("reason").Build();

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => sut.Discard());
    }

    [Fact]
    public void ThrowsInvalidOperation_WhenComplete()
    {
        // Arrange
        DownloadQueueItem sut = new DownloadQueueItemBuilder().Downloaded().Build();

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => sut.Discard());
    }
}
