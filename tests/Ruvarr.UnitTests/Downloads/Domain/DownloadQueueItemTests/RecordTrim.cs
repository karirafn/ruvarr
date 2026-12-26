using Ruvarr.Downloads.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.Domain.DownloadQueueItemTests;

public sealed class RecordTrim
{
    [Fact]
    public void NewItem_HasNoTrimValues()
    {
        // Act
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());

        // Assert
        sut.Surplus.ShouldBeNull();
        sut.StartCut.ShouldBeNull();
        sut.EndCut.ShouldBeNull();
    }

    [Fact]
    public void StoresSurplusAndCuts()
    {
        // Arrange
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());

        // Act
        sut.RecordTrim(7.4, 1.82, 4.88);

        // Assert
        sut.Surplus.ShouldBe(7.4);
        sut.StartCut.ShouldBe(1.82);
        sut.EndCut.ShouldBe(4.88);
    }

    [Fact]
    public void UnknownSurplus_StoresZeroCuts()
    {
        // Arrange
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());

        // Act
        sut.RecordTrim(null, 0, 0);

        // Assert
        sut.Surplus.ShouldBeNull();
        sut.StartCut.ShouldBe(0);
        sut.EndCut.ShouldBe(0);
    }

    [Theory]
    [InlineData(-0.1, 0)]
    [InlineData(0, -0.1)]
    public void NegativeCut_Throws(double startCut, double endCut)
    {
        // Arrange
        DownloadQueueItem sut = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());

        // Act & Assert
        Should.Throw<ArgumentOutOfRangeException>(() => sut.RecordTrim(5, startCut, endCut));
    }
}
