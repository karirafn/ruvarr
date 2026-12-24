using Ruvarr.Contracts;
using Ruvarr.Dashboard.Queries.GetShowsFeed;

using Shouldly;

namespace Ruvarr.UnitTests.Dashboard.Queries.GetShowsFeedHandlerTests;

public sealed class EpisodeProgressRuleTests
{
    private static LibraryStatusItem Item(DownloadQueueStatus status) => new("ep", status, null, null, DateTime.UtcNow);

    [Fact]
    public void IsDownloading_BeforeAnyEarlierFailureOrSonarrStatus()
    {
        // Act
        LibraryStatusView? view = LibraryStatusRule.From([Item(DownloadQueueStatus.Failed), Item(DownloadQueueStatus.Downloading)], SonarrEpisodeStatus.Downloaded);

        // Assert
        view!.Status.ShouldBe(LibraryStatus.Downloading);
    }

    [Theory]
    [InlineData(DownloadQueueStatus.Failed, LibraryStatus.Failed)]
    [InlineData(DownloadQueueStatus.Exhausted, LibraryStatus.Exhausted)]
    public void IsFailed_WhenADownloadFailed_BeforeAComplete(DownloadQueueStatus failed, LibraryStatus expected)
    {
        // Act
        LibraryStatusView? view = LibraryStatusRule.From([Item(DownloadQueueStatus.Complete), Item(failed)], SonarrEpisodeStatus.Downloaded);

        // Assert
        view!.Status.ShouldBe(expected);
    }

    [Fact]
    public void IsViaRuvarr_WhenADownloadCompleted_AndSonarrHasIt()
    {
        // Act
        LibraryStatusView? view = LibraryStatusRule.From([Item(DownloadQueueStatus.Complete)], SonarrEpisodeStatus.Downloaded);

        // Assert
        view!.Words.ShouldBe("In library · via Ruvarr");
    }

    [Fact]
    public void IsInLibrary_WhenSonarrHasItWithoutARuvarrDownload()
    {
        // Act
        LibraryStatusView? view = LibraryStatusRule.From([], SonarrEpisodeStatus.Downloaded);

        // Assert
        view!.Words.ShouldBe("In library");
    }

    [Theory]
    [InlineData(SonarrEpisodeStatus.Missing, "Missing")]
    [InlineData(SonarrEpisodeStatus.NotTracked, "Not tracked")]
    public void DoesNotSayViaRuvarr_WhenCompleteButSonarrHasNoFile(SonarrEpisodeStatus status, string words)
    {
        // Act
        LibraryStatusView? view = LibraryStatusRule.From([Item(DownloadQueueStatus.Complete)], status);

        // Assert
        view!.Words.ShouldBe(words);
    }

    [Theory]
    [InlineData(SonarrEpisodeStatus.Missing)]
    [InlineData(SonarrEpisodeStatus.NotTracked)]
    public void IsPending_WhenMatchedAndNotDownloaded(SonarrEpisodeStatus status)
    {
        // Act
        LibraryStatusView? view = LibraryStatusRule.From([Item(DownloadQueueStatus.Pending)], status);

        // Assert
        view!.Status.ShouldBe(LibraryStatus.Pending);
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
