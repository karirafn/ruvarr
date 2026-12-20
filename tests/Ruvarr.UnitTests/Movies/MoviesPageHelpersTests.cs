using Ruvarr.Contracts;

using Shouldly;

using MoviesPage = Ruvarr.Movies.Movies;

namespace Ruvarr.UnitTests.Movies;

public sealed class MoviesPageHelpersTests
{
    private static MovieSummary Movie(string? foreign = "Home Alone", int? runtime = 98, string? tmdb = "Home Alone", int? year = 1990) =>
        new(1, "Aleinn heima", foreign, runtime, null, tmdb, year, tmdb is null ? null : 771, null, null, null);

    [Fact]
    public void FormatsTheTmdbTitleWithItsYear() => MoviesPage.FormatTmdb(Movie()).ShouldBe("Home Alone (1990)");

    [Theory]
    [InlineData("Home Alone", 98, "Home Alone · 98 min")]
    [InlineData(null, 98, "98 min")]
    [InlineData("Home Alone", null, "Home Alone")]
    [InlineData(null, null, null)]
    public void SecondaryLineOmitsWhateverIsMissing(string? foreign, int? runtime, string? expected) =>
        MoviesPage.FormatSecondaryLine(Movie(foreign, runtime)).ShouldBe(expected);

    [Theory]
    [InlineData("aleinn", true)]
    [InlineData("HOME", true)]
    [InlineData("nothing", false)]
    public void SearchMatchesRuvForeignAndTmdbNames(string text, bool expected) =>
        MoviesPage.MatchesSearch(Movie(), text).ShouldBe(expected);

    [Fact]
    public void PendingDownloadReadsPending() =>
        MoviesPage.DescribeDownload(new("E", DownloadQueueStatus.Pending, null, null, false), null).Label.ShouldBe("Pending");

    [Fact]
    public void DownloadingShowsThePercent() =>
        MoviesPage.DescribeDownload(new("E", DownloadQueueStatus.Downloading, null, null, false), 42).Label.ShouldBe("Downloading 42%");

    [Fact]
    public void FailedShowsTheRetryTime() =>
        MoviesPage.DescribeDownload(new("E", DownloadQueueStatus.Failed, DateTime.UtcNow.AddHours(2).AddMinutes(1), null, true), null).Label.ShouldBe("Failed · retry in ~2h");

    [Fact]
    public void ExhaustedShowsFailedWithoutARetryTime() =>
        MoviesPage.DescribeDownload(new("E", DownloadQueueStatus.Exhausted, null, null, true), null).Label.ShouldBe("Failed");

    [Fact]
    public void CompleteShowsTheImportedDate()
    {
        DateTime downloaded = new(2025, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        MoviesPage.DescribeDownload(new("E", DownloadQueueStatus.Complete, null, downloaded, false), null).Label
            .ShouldBe($"Imported {downloaded.ToLocalTime():d MMM}");
    }
}
