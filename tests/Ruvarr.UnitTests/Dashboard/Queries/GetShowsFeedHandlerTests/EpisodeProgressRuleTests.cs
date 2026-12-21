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

    [Theory]
    [InlineData(false, true, false, false, true, RadarrMovieStatus.NotTracked, NewProgramAction.AddToRadarr)]
    [InlineData(false, true, false, false, false, RadarrMovieStatus.NotTracked, NewProgramAction.None)]
    [InlineData(false, true, false, false, true, RadarrMovieStatus.Missing, NewProgramAction.None)]
    [InlineData(false, true, false, true, true, RadarrMovieStatus.NotTracked, NewProgramAction.AddToRadarr)]
    [InlineData(false, false, false, true, true, null, NewProgramAction.MatchMovie)]
    [InlineData(false, false, false, true, false, null, NewProgramAction.MatchMovie)]
    [InlineData(false, false, true, true, true, null, NewProgramAction.MatchMovie)]
    [InlineData(true, false, false, true, true, null, NewProgramAction.AddToSonarr)]
    public void NewProgramAction_ForMovies(bool hasSeries, bool hasMovie, bool isMonitored, bool isMovieCandidate, bool isRadarrConfigured, RadarrMovieStatus? status, NewProgramAction expected)
    {
        // Act
        NewProgramAction action = NewProgram.ActionFor(hasSeries, hasMovie, isMonitored, isMovieCandidate, isRadarrConfigured, status);

        // Assert
        action.ShouldBe(expected);
    }

    [Theory]
    [InlineData(true, true, true, NewProgramKind.Series)]
    [InlineData(false, true, false, NewProgramKind.Movie)]
    [InlineData(false, false, true, NewProgramKind.Movie)]
    [InlineData(false, false, false, NewProgramKind.OneOff)]
    public void NewProgramKind_ReadsMovieForCandidatesAndMatches(bool multiple, bool candidate, bool hasMovie, NewProgramKind expected)
    {
        // Act & Assert
        NewProgram.KindFor(multiple, candidate, hasMovie).ShouldBe(expected);
    }
}
