using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.Domain.DownloadQueueItemTests;

public sealed class DismissForPlainVersion
{
    public static TheoryData<string> DismissableStates => ["Pending", "PendingRepair", "Failed", "Exhausted"];

    private static DownloadQueueItemBuilder EnglishItem()
    {
        RuvProgram program = new RuvProgramBuilder().WithName("Show (with English subtitles)").Build();
        return new DownloadQueueItemBuilder().WithEpisode(new RuvEpisodeBuilder().WithProgram(program).Build());
    }

    [Theory]
    [MemberData(nameof(DismissableStates))]
    public void RaisesDownloadDismissedEvent(string state)
    {
        // Arrange
        DownloadQueueItem sut = state switch
        {
            "Pending" => EnglishItem().Build(),
            "PendingRepair" => EnglishItem().AsRepair().Build(),
            "Failed" => EnglishItem().Failed("reason").Build(),
            _ => EnglishItem().Exhausted().Build(),
        };
        sut.ClearDomainEvents();

        // Act
        sut.DismissForPlainVersion();

        // Assert
        sut.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<DownloadDismissedEvent>().Item.ShouldBe(sut);
    }

    [Fact]
    public void ThrowsInvalidOperation_WhenDownloading()
    {
        // Arrange
        DownloadQueueItem sut = EnglishItem().Build();
        sut.MarkDownloading();

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => sut.DismissForPlainVersion());
    }

    [Fact]
    public void ThrowsInvalidOperation_WhenComplete()
    {
        // Arrange
        DownloadQueueItem sut = EnglishItem().Downloaded().Build();

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => sut.DismissForPlainVersion());
    }

    [Fact]
    public void ThrowsInvalidOperation_WhenTheEpisodeIsPlain()
    {
        // Arrange
        DownloadQueueItem sut = new DownloadQueueItemBuilder().Build();

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => sut.DismissForPlainVersion());
    }
}
