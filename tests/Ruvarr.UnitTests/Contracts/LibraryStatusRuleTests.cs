using Ruvarr.Contracts;

using Shouldly;

namespace Ruvarr.UnitTests.Contracts;

public sealed class LibraryStatusRuleTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);

    private static LibraryStatusItem Item(
        DownloadQueueStatus status,
        string episode = "E1",
        DateTime? nextRetryAt = null,
        DateTime? awaitingImportSince = null,
        int createdMinutesAgo = 60) =>
        new(episode, status, nextRetryAt, awaitingImportSince, Now.AddMinutes(-createdMinutesAgo));

    [Fact]
    public void PendingDownloadReadsPending()
    {
        LibraryStatusView view = LibraryStatusRule.From([Item(DownloadQueueStatus.Pending)], ArrStatus.Missing)!;

        view.Status.ShouldBe(LibraryStatus.Pending);
        view.WordsAt(Now).ShouldBe("Pending");
        view.Icon.ShouldBe(LibraryStatusIcon.Clock);
        view.ColourToken.ShouldBe("--color-text-muted");
    }

    [Fact]
    public void DownloadingShowsThePercent()
    {
        LibraryStatusView view = LibraryStatusRule.From([Item(DownloadQueueStatus.Downloading)], ArrStatus.Missing)!.WithProgress(new PercentDownloaded(42));

        view.Status.ShouldBe(LibraryStatus.Downloading);
        view.WordsAt(Now).ShouldBe("Downloading 42%");
        view.Icon.ShouldBe(LibraryStatusIcon.ProgressRing);
        view.ColourToken.ShouldBe("--color-accent");
    }

    [Fact]
    public void DownloadingWithoutAPercentReadsDownloading()
    {
        LibraryStatusView view = LibraryStatusRule.From([Item(DownloadQueueStatus.Downloading)], ArrStatus.Missing)!;

        view.Percent.ShouldBeNull();
        view.WordsAt(Now).ShouldBe("Downloading");
    }

    [Fact]
    public void DownloadingWhileFinishingUpReadsFinishingUp()
    {
        LibraryStatusView view = LibraryStatusRule.From([Item(DownloadQueueStatus.Downloading)], ArrStatus.Missing)!.WithProgress(new FinishingUp());

        view.WordsAt(Now).ShouldBe("Finishing up");
        view.Percent.ShouldBe(100);
    }

    [Fact]
    public void ProgressIsIgnored_WhenTheStatusIsNotDownloading()
    {
        LibraryStatusView view = LibraryStatusRule.From([Item(DownloadQueueStatus.Pending)], ArrStatus.Missing)!.WithProgress(new FinishingUp());

        view.WordsAt(Now).ShouldBe("Pending");
    }

    [Fact]
    public void FailedShowsTheRetryTime()
    {
        LibraryStatusView view = LibraryStatusRule.From(
            [Item(DownloadQueueStatus.Failed, nextRetryAt: Now.AddHours(2).AddMinutes(1))], ArrStatus.Missing)!;

        view.Status.ShouldBe(LibraryStatus.Failed);
        view.WordsAt(Now).ShouldBe("Failed · retry in ~2h");
        view.Icon.ShouldBe(LibraryStatusIcon.CircleX);
        view.ColourToken.ShouldBe("--color-status-failing");
    }

    [Fact]
    public void FailedWhoseRetryIsDueReadsRetryDueNow()
    {
        LibraryStatusView view = LibraryStatusRule.From(
            [Item(DownloadQueueStatus.Failed, nextRetryAt: Now.AddMinutes(-1))], ArrStatus.Missing)!;

        view.WordsAt(Now).ShouldBe("Failed · retry due now");
    }

    [Fact]
    public void ExhaustedShowsFailedWithoutARetryTime()
    {
        LibraryStatusView view = LibraryStatusRule.From([Item(DownloadQueueStatus.Exhausted)], ArrStatus.Missing)!;

        view.Status.ShouldBe(LibraryStatus.Exhausted);
        view.WordsAt(Now).ShouldBe("Failed");
        view.Icon.ShouldBe(LibraryStatusIcon.CircleX);
        view.ColourToken.ShouldBe("--color-status-failing");
    }

    [Fact]
    public void CompleteShowsTheImportedDate()
    {
        // A Complete download of something Sonarr or Radarr holds reads as in the library via Ruvarr; the import date is no longer shown.
        LibraryStatusView view = LibraryStatusRule.From([Item(DownloadQueueStatus.Complete)], ArrStatus.Downloaded)!;

        view.Status.ShouldBe(LibraryStatus.InLibraryViaRuvarr);
        view.WordsAt(Now).ShouldBe("In library · via Ruvarr");
        view.Icon.ShouldBe(LibraryStatusIcon.CircleDownArrow);
        view.ColourToken.ShouldBe("--color-status-done");
    }

    [Fact]
    public void DownloadedWithoutACompleteItemReadsInLibrary()
    {
        LibraryStatusView view = LibraryStatusRule.From([], ArrStatus.Downloaded)!;

        view.Status.ShouldBe(LibraryStatus.InLibrary);
        view.WordsAt(Now).ShouldBe("In library");
        view.Icon.ShouldBe(LibraryStatusIcon.CheckmarkCircle);
        view.ColourToken.ShouldBe("--color-status-done");
    }

    [Fact]
    public void CompleteItemAwaitingImportReadsImporting()
    {
        LibraryStatusView view = LibraryStatusRule.From(
            [Item(DownloadQueueStatus.Complete, awaitingImportSince: Now.AddMinutes(-5))], ArrStatus.Missing)!;

        view.Status.ShouldBe(LibraryStatus.Importing);
        view.WordsAt(Now).ShouldBe("Importing");
        view.Icon.ShouldBe(LibraryStatusIcon.Clock);
        view.ColourToken.ShouldBe("--color-text-muted");
    }

    [Fact]
    public void MissingReadsMissing()
    {
        LibraryStatusView view = LibraryStatusRule.From([], ArrStatus.Missing)!;

        view.Status.ShouldBe(LibraryStatus.Missing);
        view.WordsAt(Now).ShouldBe("Missing");
        view.Icon.ShouldBe(LibraryStatusIcon.Warning);
        view.ColourToken.ShouldBe("--color-status-waiting");
    }

    [Fact]
    public void NotTrackedReadsNotTrackedWithADash()
    {
        LibraryStatusView view = LibraryStatusRule.From([], ArrStatus.NotTracked)!;

        view.Status.ShouldBe(LibraryStatus.NotTracked);
        view.WordsAt(Now).ShouldBe("Not tracked");
        view.Icon.ShouldBe(LibraryStatusIcon.Dash);
        view.ColourToken.ShouldBe("--color-text-muted");
    }

    [Fact]
    public void NoStatusAndNoItemGivesNoStatus() =>
        LibraryStatusRule.From([], (ArrStatus?)null).ShouldBeNull();

    [Fact]
    public void CompleteItemWithoutAStatusOrAnImportWaitGivesNoStatus() =>
        LibraryStatusRule.From([Item(DownloadQueueStatus.Complete)], (ArrStatus?)null).ShouldBeNull();

    [Fact]
    public void CompleteItemWhoseImportWasSkippedReadsNotTracked() =>
        LibraryStatusRule.From([Item(DownloadQueueStatus.Complete)], ArrStatus.NotTracked)!.Status.ShouldBe(LibraryStatus.NotTracked);

    [Theory]
    [InlineData(DownloadQueueStatus.Downloading, DownloadQueueStatus.Pending, LibraryStatus.Downloading)]
    [InlineData(DownloadQueueStatus.Downloading, DownloadQueueStatus.Failed, LibraryStatus.Downloading)]
    [InlineData(DownloadQueueStatus.Downloading, DownloadQueueStatus.Exhausted, LibraryStatus.Downloading)]
    [InlineData(DownloadQueueStatus.Downloading, DownloadQueueStatus.Complete, LibraryStatus.Downloading)]
    [InlineData(DownloadQueueStatus.Pending, DownloadQueueStatus.Failed, LibraryStatus.Pending)]
    [InlineData(DownloadQueueStatus.Pending, DownloadQueueStatus.Exhausted, LibraryStatus.Pending)]
    [InlineData(DownloadQueueStatus.Pending, DownloadQueueStatus.Complete, LibraryStatus.Pending)]
    [InlineData(DownloadQueueStatus.Failed, DownloadQueueStatus.Exhausted, LibraryStatus.Failed)]
    [InlineData(DownloadQueueStatus.Failed, DownloadQueueStatus.Complete, LibraryStatus.Failed)]
    [InlineData(DownloadQueueStatus.Exhausted, DownloadQueueStatus.Complete, LibraryStatus.Exhausted)]
    public void AnUnfinishedDownloadWinsOverLaterRows_WhateverTheStatus(DownloadQueueStatus winner, DownloadQueueStatus other, LibraryStatus expected)
    {
        foreach (ArrStatus status in Enum.GetValues<ArrStatus>())
        {
            LibraryStatusRule.From([Item(other, createdMinutesAgo: 1), Item(winner, createdMinutesAgo: 90)], status)!
                .Status.ShouldBe(expected);
        }
    }

    [Fact]
    public void AFailedDownloadWinsOverDownloaded() =>
        LibraryStatusRule.From([Item(DownloadQueueStatus.Failed, nextRetryAt: Now)], ArrStatus.Downloaded)!
            .Status.ShouldBe(LibraryStatus.Failed);

    [Fact]
    public void InLibraryViaRuvarrWinsOverImporting() =>
        LibraryStatusRule.From(
            [Item(DownloadQueueStatus.Complete, awaitingImportSince: Now.AddMinutes(-5))], ArrStatus.Downloaded)!
            .Status.ShouldBe(LibraryStatus.InLibraryViaRuvarr);

    [Theory]
    [InlineData(ArrStatus.Missing)]
    [InlineData(ArrStatus.NotTracked)]
    public void ImportingWinsOverMissingAndNotTracked(ArrStatus status) =>
        LibraryStatusRule.From([Item(DownloadQueueStatus.Complete, awaitingImportSince: Now.AddMinutes(-5))], status)!
            .Status.ShouldBe(LibraryStatus.Importing);

    [Fact]
    public void ImportingShowsWithoutAStatus() =>
        LibraryStatusRule.From([Item(DownloadQueueStatus.Complete, awaitingImportSince: Now.AddMinutes(-5))], (ArrStatus?)null)!
            .Status.ShouldBe(LibraryStatus.Importing);

    [Fact]
    public void FailedUsesTheNewestFailedItem_ForTheRetryTimeAndTarget()
    {
        LibraryStatusView view = LibraryStatusRule.From(
            [
                Item(DownloadQueueStatus.Failed, episode: "OLD", nextRetryAt: Now.AddMinutes(-1), createdMinutesAgo: 120),
                Item(DownloadQueueStatus.Failed, episode: "NEW", nextRetryAt: Now.AddHours(3).AddMinutes(1), createdMinutesAgo: 10),
            ],
            ArrStatus.Missing)!;

        view.RetryEpisodeRuvId.ShouldBe("NEW");
        view.WordsAt(Now).ShouldBe("Failed · retry in ~3h");
    }

    [Fact]
    public void ExhaustedTargetsTheNewestExhaustedItem()
    {
        LibraryStatusView view = LibraryStatusRule.From(
            [
                Item(DownloadQueueStatus.Exhausted, episode: "NEW", createdMinutesAgo: 10),
                Item(DownloadQueueStatus.Exhausted, episode: "OLD", createdMinutesAgo: 120),
            ],
            ArrStatus.Missing)!;

        view.RetryEpisodeRuvId.ShouldBe("NEW");
    }

    [Theory]
    [InlineData(DownloadQueueStatus.Downloading)]
    [InlineData(DownloadQueueStatus.Pending)]
    [InlineData(DownloadQueueStatus.Complete)]
    public void OnlyAFailedOrExhaustedStatusOffersARetry(DownloadQueueStatus status) =>
        LibraryStatusRule.From([Item(status)], ArrStatus.Downloaded)!.RetryEpisodeRuvId.ShouldBeNull();

    [Theory]
    [InlineData(SonarrEpisodeStatus.Downloaded, LibraryStatus.InLibrary)]
    [InlineData(SonarrEpisodeStatus.Missing, LibraryStatus.Missing)]
    [InlineData(SonarrEpisodeStatus.NotTracked, LibraryStatus.NotTracked)]
    public void SonarrEpisodeStatusMapsToTheSameRows(SonarrEpisodeStatus status, LibraryStatus expected) =>
        LibraryStatusRule.From([], status)!.Status.ShouldBe(expected);

    [Theory]
    [InlineData(RadarrMovieStatus.Downloaded, LibraryStatus.InLibrary)]
    [InlineData(RadarrMovieStatus.Missing, LibraryStatus.Missing)]
    [InlineData(RadarrMovieStatus.NotTracked, LibraryStatus.NotTracked)]
    public void RadarrMovieStatusMapsToTheSameRows(RadarrMovieStatus status, LibraryStatus expected) =>
        LibraryStatusRule.From([], status)!.Status.ShouldBe(expected);

    [Fact]
    public void NoSonarrStatusAndNoItemGivesNoStatus() =>
        LibraryStatusRule.From([], (SonarrEpisodeStatus?)null).ShouldBeNull();

    [Fact]
    public void NoRadarrStatusAndNoItemGivesNoStatus() =>
        LibraryStatusRule.From([], (RadarrMovieStatus?)null).ShouldBeNull();
}
