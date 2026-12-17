using Ruvarr.Contracts;
using Ruvarr.Dashboard.Queries.GetShowsFeed;

using Shouldly;

namespace Ruvarr.UnitTests.Dashboard.Queries.GetShowsFeedHandlerTests;

public sealed class EpisodeProgressRuleTests
{
    [Fact]
    public void IsNotMatched_WhenUnmatched_EvenWithADownload()
    {
        // Act
        EpisodeProgress progress = EpisodeProgressRule.From(false, [DownloadQueueStatus.Downloading], null);

        // Assert
        progress.ShouldBe(EpisodeProgress.NotMatched);
    }

    [Fact]
    public void IsDownloading_BeforeAnyEarlierFailureOrSonarrStatus()
    {
        // Act
        EpisodeProgress progress = EpisodeProgressRule.From(true, [DownloadQueueStatus.Failed, DownloadQueueStatus.Downloading], SonarrEpisodeStatus.Downloaded);

        // Assert
        progress.ShouldBe(EpisodeProgress.Downloading);
    }

    [Theory]
    [InlineData(DownloadQueueStatus.Failed)]
    [InlineData(DownloadQueueStatus.Exhausted)]
    public void IsDownloadFailed_WhenADownloadFailed_BeforeAComplete(DownloadQueueStatus failed)
    {
        // Act
        EpisodeProgress progress = EpisodeProgressRule.From(true, [DownloadQueueStatus.Complete, failed], SonarrEpisodeStatus.Downloaded);

        // Assert
        progress.ShouldBe(EpisodeProgress.DownloadFailed);
    }

    [Fact]
    public void IsViaRuvarr_WhenADownloadCompleted_EvenIfSonarrHasIt()
    {
        // Act
        EpisodeProgress progress = EpisodeProgressRule.From(true, [DownloadQueueStatus.Complete], SonarrEpisodeStatus.Downloaded);

        // Assert
        progress.ShouldBe(EpisodeProgress.ViaRuvarr);
    }

    [Fact]
    public void IsAlreadyInSonarr_WhenSonarrHasItWithoutARuvarrDownload()
    {
        // Act
        EpisodeProgress progress = EpisodeProgressRule.From(true, [], SonarrEpisodeStatus.Downloaded);

        // Assert
        progress.ShouldBe(EpisodeProgress.AlreadyInSonarr);
    }

    [Theory]
    [InlineData(SonarrEpisodeStatus.Missing)]
    [InlineData(SonarrEpisodeStatus.NotTracked)]
    public void IsWaitingForSonarr_WhenMatchedAndNotDownloaded(SonarrEpisodeStatus status)
    {
        // Act
        EpisodeProgress progress = EpisodeProgressRule.From(true, [DownloadQueueStatus.Pending], status);

        // Assert
        progress.ShouldBe(EpisodeProgress.WaitingForSonarr);
    }

    [Theory]
    [InlineData(false, false, false, NewProgramAction.Match)]
    [InlineData(true, false, false, NewProgramAction.AddToSonarr)]
    [InlineData(true, false, true, NewProgramAction.None)]
    [InlineData(false, true, false, NewProgramAction.None)]
    public void NewProgramAction_FollowsMatchAndMonitoredState(bool hasSeries, bool hasMovie, bool isMonitored, NewProgramAction expected)
    {
        // Act
        NewProgramAction action = NewProgram.ActionFor(hasSeries, hasMovie, isMonitored);

        // Assert
        action.ShouldBe(expected);
    }
}
