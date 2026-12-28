using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.Domain.DownloadQueueItemTests;

public sealed class DomainEvents
{
    public static TheoryData<string> Factories => ["Create", "CreateRepair", "CreateLibraryReplacement"];

    [Theory]
    [MemberData(nameof(Factories))]
    public void Factory_RaisesDownloadQueuedEvent(string factory)
    {
        // Arrange
        RuvEpisode episode = new RuvEpisodeBuilder().Build();

        // Act
        DownloadQueueItem sut = factory switch
        {
            "Create" => DownloadQueueItem.Create(episode),
            "CreateRepair" => DownloadQueueItem.CreateRepair(episode),
            _ => DownloadQueueItem.CreateLibraryReplacement(episode, importUntrimmed: false),
        };

        // Assert
        DownloadQueuedEvent @event = sut.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DownloadQueuedEvent>();
        @event.Item.ShouldBeSameAs(sut);
    }

    [Fact]
    public void MarkDownloading_RaisesDownloadStartedEvent()
    {
        // Arrange
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());
        sut.ClearDomainEvents();

        // Act
        sut.MarkDownloading();

        // Assert
        DownloadStartedEvent @event = sut.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DownloadStartedEvent>();
        @event.Item.ShouldBe(sut);
    }

    [Fact]
    public void MarkDownloaded_RaisesDownloadCompletedEvent()
    {
        // Arrange
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());
        sut.ClearDomainEvents();

        // Act
        sut.MarkDownloaded();

        // Assert
        DownloadCompletedEvent @event = sut.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DownloadCompletedEvent>();
        @event.Item.ShouldBe(sut);
    }

    [Fact]
    public void MarkFailed_RaisesDownloadFailedEvent()
    {
        // Arrange
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());
        sut.ClearDomainEvents();

        // Act
        sut.MarkFailed("test reason");

        // Assert
        DownloadFailedEvent @event = sut.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DownloadFailedEvent>();
        @event.Item.ShouldBe(sut);
    }

    [Fact]
    public void ClearDomainEvents_ClearsAllEvents()
    {
        // Arrange
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());
        sut.MarkDownloading();

        // Act
        sut.ClearDomainEvents();

        // Assert
        sut.DomainEvents.ShouldBeEmpty();
    }
}
