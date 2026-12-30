using AngleSharp.Dom;

using Bunit;

using Ruvarr.Abstractions;
using Ruvarr.Activity;
using Ruvarr.Dashboard.Components;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Testing.Builders;
using Ruvarr.UnitTests.Activity;

using Shouldly;

namespace Ruvarr.UnitTests.Dashboard.Components;

public sealed class EpisodeTrackTests : BunitContext
{
    private readonly ActivityHarness _h = new();

    public EpisodeTrackTests()
    {
        Services.AddSingleton(_h.Monitor);
        Services.AddSingleton<IDomainEventBroadcaster>(_h.Broadcaster);
    }

    [Theory]
    [InlineData(LibraryStatus.InLibrary, "In library")]
    [InlineData(LibraryStatus.InLibraryViaRuvarr, "In library · via Ruvarr")]
    [InlineData(LibraryStatus.Pending, "Pending")]
    [InlineData(LibraryStatus.Importing, "Importing")]
    [InlineData(LibraryStatus.Missing, "Missing")]
    [InlineData(LibraryStatus.NotTracked, "Not tracked")]
    [InlineData(LibraryStatus.Failed, "Failed")]
    [InlineData(LibraryStatus.Exhausted, "Failed")]
    [InlineData(LibraryStatus.Downloading, "Downloading")]
    public void LabelsTheTrack_AsAnImageWithTheSameText(LibraryStatus status, string label)
    {
        // Act
        IRenderedComponent<EpisodeTrack> cut = Render<EpisodeTrack>(p => p.Add(x => x.Status, new LibraryStatusView(status)));

        // Assert
        IElement track = cut.Find(".track");
        track.GetAttribute("role").ShouldBe("img");
        track.GetAttribute("aria-label").ShouldBe(label);
        cut.Find(".track__label").TextContent.ShouldBe(label);
    }

    [Fact]
    public void ReadsNotMatched_WhenThereIsNoStatus()
    {
        // Act
        IRenderedComponent<EpisodeTrack> cut = Render<EpisodeTrack>(p => p.Add(x => x.Status, null));

        // Assert
        cut.Find(".track").ClassList.ShouldContain("track--notmatched");
        cut.Find(".track").GetAttribute("aria-label").ShouldBe("Not matched");
        cut.Find(".track__label").TextContent.ShouldBe("Not matched");
    }

    [Theory]
    [InlineData(LibraryStatus.Missing)]
    [InlineData(LibraryStatus.NotTracked)]
    [InlineData(LibraryStatus.Pending)]
    [InlineData(LibraryStatus.Importing)]
    public void DrawsTheTrackAsNotYetInTheLibrary(LibraryStatus status)
    {
        // Act
        IRenderedComponent<EpisodeTrack> cut = Render<EpisodeTrack>(p => p.Add(x => x.Status, new LibraryStatusView(status)));

        // Assert
        cut.FindAll(".track__dot--in").Count.ShouldBe(0);
        cut.FindAll(".track__seg--todo").Count.ShouldBe(1);
    }

    [Theory]
    [InlineData(LibraryStatus.Failed)]
    [InlineData(LibraryStatus.Exhausted)]
    public void TurnsTheGapRed_WhenTheDownloadFailed(LibraryStatus status)
    {
        // Act
        IRenderedComponent<EpisodeTrack> cut = Render<EpisodeTrack>(p => p.Add(x => x.Status, new LibraryStatusView(status)));

        // Assert
        cut.FindAll(".track__seg--failed").Count.ShouldBe(1);
    }

    [Fact]
    public void FillsTheGapWithThePercentFromActivityMonitor_OnceTheDownloadIsShown()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Build();
        _h.StartDownload(item, streamSeconds: 100);
        IRenderedComponent<EpisodeTrack> cut = Render<EpisodeTrack>(p => p.Add(x => x.Status, new LibraryStatusView(LibraryStatus.Downloading)));
        cut.Find(".track").GetAttribute("aria-label").ShouldBe("Downloading");

        // Act
        _h.Downloads.ReportProgress(new FfmpegProgressData(420, TimeSpan.FromSeconds(42)));
        _h.Monitor.OnDownloadProgress();
        _h.Time.Advance(ActivityMonitor.VisibleAfter);

        // Assert
        cut.WaitForAssertion(() =>
        {
            cut.Find(".track").GetAttribute("aria-label").ShouldBe("Downloading 42%");
            cut.Find(".track__seg--fill").GetAttribute("style")!.ShouldContain("--track-fill: 42%");
        }, TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void ReadsFinishingUpWithAFullGap_OnceTheFileHasArrived()
    {
        // Arrange
        _h.StartDownload(new DownloadQueueItemBuilder().Build(), streamSeconds: 100);
        IRenderedComponent<EpisodeTrack> cut = Render<EpisodeTrack>(p => p.Add(x => x.Status, new LibraryStatusView(LibraryStatus.Downloading)));

        // Act
        _h.FinishDownload();
        _h.Time.Advance(ActivityMonitor.VisibleAfter);

        // Assert
        cut.WaitForAssertion(() =>
        {
            cut.Find(".track").GetAttribute("aria-label").ShouldBe("Finishing up");
            cut.Find(".track__seg--fill").GetAttribute("style")!.ShouldContain("--track-fill: 100%");
        }, TimeSpan.FromSeconds(10));
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _h.DisposeAsync();
    }
}
