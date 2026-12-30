using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.LibraryCheck;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.LibraryCheck;

public sealed class LibraryCheckRuleTests
{
    // Listed 1719 s, so not whole minutes.
    private const double Listed = 1719;

    // A start cut at 2 s and an end cut of 3 s, as in the processor's trimming tests.
    private static readonly EdgeMeasurements Leftovers = new(
        StartSceneCuts: [2.0],
        StartSilences: [new Silence(1.5, 2.5)],
        StartMotion: 0.1,
        EndSceneCuts: [5.0],
        EndSilences: [new Silence(4.0, 5.1)]);

    private static readonly EdgeMeasurements NoLeftovers = Leftovers with { StartSilences = [], EndSilences = [] };

    [Theory]
    [InlineData(1720, true)]
    [InlineData(1729, true)]
    [InlineData(1719, false)]
    [InlineData(1730, false)]
    public void HasLeftoverLength_LibraryRunsOneToTenSecondsLonger(int librarySeconds, bool expected) =>
        LibraryCheckRule.HasLeftoverLength(new LibraryCheckLengths(Listed, 1728, librarySeconds)).ShouldBe(expected);

    [Theory]
    [InlineData(1719, true)]
    [InlineData(1719.01, false)]
    [InlineData(1710, true)]
    [InlineData(1709.99, false)]
    public void HasLeftoverLength_BoundsOfOneAndTenSecondsAreInclusive(double listed, bool expected) =>
        LibraryCheckRule.HasLeftoverLength(new LibraryCheckLengths(listed, 1728, 1720)).ShouldBe(expected);

    [Theory]
    [InlineData(1680)]
    [InlineData(0)]
    public void HasLeftoverLength_ListedLengthOfWholeMinutesOrNone_IsFalse(double listed) =>
        LibraryCheckRule.HasLeftoverLength(new LibraryCheckLengths(listed, listed + 8, (int)listed + 5)).ShouldBeFalse();

    [Theory]
    [InlineData(1720.3, true)]
    [InlineData(1720.29, false)]
    [InlineData(1736, true)]
    [InlineData(1736.01, false)]
    public void HasMissingPicture_StreamRunsPointThreeToSixteenSecondsLonger(double streamSeconds, bool expected) =>
        LibraryCheckRule.HasMissingPicture(new LibraryCheckLengths(Listed, streamSeconds, 1720), "RUV", cutByOldTrimming: true)
            .ShouldBe(expected);

    [Theory]
    [InlineData("RUV", true)]
    [InlineData("ruv", true)]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("  ", true)]
    [InlineData("NTb", false)]
    public void HasMissingPicture_OnlyForReleaseGroupRuvOrNone(string? releaseGroup, bool expected) =>
        LibraryCheckRule.HasMissingPicture(new LibraryCheckLengths(Listed, 1728, 1720), releaseGroup, cutByOldTrimming: true)
            .ShouldBe(expected);

    [Fact]
    public void HasMissingPicture_FileNotCutByTheOldTrimming_IsFalse() =>
        LibraryCheckRule.HasMissingPicture(new LibraryCheckLengths(Listed, 1728, 1720), "RUV", cutByOldTrimming: false)
            .ShouldBeFalse();

    [Fact]
    public void IsCutByOldTrimming_NewestCompleteDownloadWithoutStoredCuts_IsTrue()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Downloaded().Build();

        // Act & Assert
        LibraryCheckRule.IsCutByOldTrimming([item]).ShouldBeTrue();
    }

    [Fact]
    public void IsCutByOldTrimming_NewestCompleteDownloadWithStoredCuts_IsFalse()
    {
        // Arrange
        RuvEpisode episode = new RuvEpisodeBuilder().Build();
        DownloadQueueItem item = DownloadQueueItem.Create(episode);
        item.MarkDownloading();
        item.RecordTrim(5, 0, 0);
        item.MarkDownloaded();

        // Act & Assert
        LibraryCheckRule.IsCutByOldTrimming([item]).ShouldBeFalse();
    }

    [Fact]
    public void IsCutByOldTrimming_NoCompleteDownload_IsFalse() =>
        LibraryCheckRule.IsCutByOldTrimming([new DownloadQueueItemBuilder().Failed("x").Build()]).ShouldBeFalse();

    [Fact]
    public void Decide_LeftoverLengthAndACutInTheStream_ListsTheCuts()
    {
        // Act
        LibraryCheckFinding? finding = LibraryCheckRule.Decide(new LibraryCheckLengths(Listed, 1728, 1725), LibraryCheckReason.Leftovers, Leftovers);

        // Assert
        finding.ShouldBe(new LibraryCheckFinding(2.0, 3.0, LibraryCheckReason.Leftovers));
    }

    [Fact]
    public void Decide_LeftoverLengthButNoCutInTheStream_ListsNothing() =>
        LibraryCheckRule.Decide(new LibraryCheckLengths(Listed, 1728, 1725), LibraryCheckReason.Leftovers, NoLeftovers).ShouldBeNull();

    [Fact]
    public void ReasonFor_NoLeftoverLengthOrMissingPicture_IsNone() =>
        LibraryCheckRule.ReasonFor(new LibraryCheckLengths(Listed, 1728, 1719), missingPicture: false).ShouldBeNull();

    [Fact]
    public void Decide_MissingPictureWithoutACut_StillListsTheRepair() =>
        LibraryCheckRule.Decide(new LibraryCheckLengths(Listed, 1728, 1715), LibraryCheckReason.MissingPicture, NoLeftovers)
            .ShouldBe(new LibraryCheckFinding(null, null, LibraryCheckReason.MissingPicture));

    [Fact]
    public void ReasonFor_MissingPictureAndLeftoverLength_IsMissingPicture() =>
        LibraryCheckRule.ReasonFor(new LibraryCheckLengths(Listed, 1728, 1725), missingPicture: true)
            .ShouldBe(LibraryCheckReason.MissingPicture);

    [Fact]
    public void Decide_MissingPictureWithACut_ListsTheRepairWithItsCuts() =>
        LibraryCheckRule.Decide(new LibraryCheckLengths(Listed, 1728, 1725), LibraryCheckReason.MissingPicture, Leftovers)
            .ShouldBe(new LibraryCheckFinding(2.0, 3.0, LibraryCheckReason.MissingPicture));

    [Fact]
    public void NeedsMeasuring_StreamSurplusTheTrimmingRuleSkips_IsFalse() =>
        LibraryCheckRule.NeedsMeasuring(new LibraryCheckLengths(Listed, 1740, 1725)).ShouldBeFalse();

    [Fact]
    public void NeedsMeasuring_TrimmableStream_IsTrue() =>
        LibraryCheckRule.NeedsMeasuring(new LibraryCheckLengths(Listed, 1728, 1725)).ShouldBeTrue();

    [Theory]
    [InlineData("Pending", true)]
    [InlineData("Downloading", true)]
    [InlineData("Failed", true)]
    [InlineData("Exhausted", true)]
    [InlineData("Complete", false)]
    public void HasDownloadUnderway_UnfinishedDownloads(string state, bool expected)
    {
        // Arrange
        DownloadQueueItemBuilder builder = new();
        DownloadQueueItem item = state switch
        {
            "Downloading" => Downloading(),
            "Failed" => builder.Failed("x").Build(),
            "Exhausted" => builder.Exhausted().Build(),
            "Complete" => builder.Downloaded().Build(),
            _ => builder.Build(),
        };

        // Act & Assert
        LibraryCheckRule.HasDownloadUnderway([item]).ShouldBe(expected);
    }

    [Fact]
    public void HasDownloadUnderway_CompleteWithAnUnconfirmedImport_IsTrue()
    {
        // Arrange
        DownloadQueueItem item = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());
        item.MarkDownloading();
        item.MarkImportRequested();
        item.MarkDownloaded();

        // Act & Assert
        LibraryCheckRule.HasDownloadUnderway([item]).ShouldBeTrue();
    }

    [Fact]
    public void Choose_WithoutCompleteDownloads_TakesTheStreamLengthClosestToTheFile()
    {
        // Arrange
        LibraryCheckCandidate far = new(new RuvEpisodeBuilder().Build(), 1700);
        LibraryCheckCandidate near = new(new RuvEpisodeBuilder().Build(), 1724);

        // Act & Assert
        LibraryCheckRule.Choose([far, near], 1720).ShouldBeSameAs(near);
    }

    private static DownloadQueueItem Downloading()
    {
        DownloadQueueItem item = DownloadQueueItem.Create(new RuvEpisodeBuilder().Build());
        item.MarkDownloading();
        return item;
    }
}
