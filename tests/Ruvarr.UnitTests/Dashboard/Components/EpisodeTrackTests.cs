using AngleSharp.Dom;

using Bunit;

using Ruvarr.Abstractions;
using Ruvarr.Activity;
using Ruvarr.Dashboard.Components;
using Ruvarr.Dashboard.Queries.GetShowsFeed;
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
    [InlineData(EpisodeProgress.AlreadyInSonarr, "already in Sonarr")]
    [InlineData(EpisodeProgress.ViaRuvarr, "via Ruvarr")]
    [InlineData(EpisodeProgress.WaitingForSonarr, "waiting for Sonarr")]
    [InlineData(EpisodeProgress.DownloadFailed, "download failed")]
    [InlineData(EpisodeProgress.NotMatched, "not matched")]
    [InlineData(EpisodeProgress.Downloading, "downloading")]
    public void LabelsTheTrack_AsAnImageWithTheSameText(EpisodeProgress progress, string label)
    {
        // Act
        IRenderedComponent<EpisodeTrack> cut = Render<EpisodeTrack>(p => p.Add(x => x.Progress, progress));

        // Assert
        IElement track = cut.Find(".track");
        track.GetAttribute("role").ShouldBe("img");
        track.GetAttribute("aria-label").ShouldBe(label);
        cut.Find(".track__label").TextContent.ShouldBe(label);
    }

    [Fact]
    public void TurnsTheGapRed_WhenTheDownloadFailed()
    {
        // Act
        IRenderedComponent<EpisodeTrack> cut = Render<EpisodeTrack>(p => p.Add(x => x.Progress, EpisodeProgress.DownloadFailed));

        // Assert
        cut.FindAll(".track__seg--failed").Count.ShouldBe(1);
    }

    [Fact]
    public void FillsTheGapWithThePercentFromActivityMonitor_OnceTheDownloadIsShown()
    {
        // Arrange
        DownloadQueueItem item = new DownloadQueueItemBuilder().Build();
        _h.StartDownload(item, totalSize: 1000);
        IRenderedComponent<EpisodeTrack> cut = Render<EpisodeTrack>(p => p.Add(x => x.Progress, EpisodeProgress.Downloading));
        cut.Find(".track").GetAttribute("aria-label").ShouldBe("downloading");

        // Act
        _h.Downloads.ReportProgress(new FfmpegProgressData(420, TimeSpan.Zero));
        _h.Monitor.OnDownloadProgress();
        _h.Time.Advance(ActivityMonitor.VisibleAfter);

        // Assert
        cut.WaitForAssertion(() =>
        {
            cut.Find(".track").GetAttribute("aria-label").ShouldBe("downloading 42%");
            cut.Find(".track__seg--fill").GetAttribute("style")!.ShouldContain("--track-fill: 42%");
        }, TimeSpan.FromSeconds(10));
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _h.DisposeAsync();
    }
}
