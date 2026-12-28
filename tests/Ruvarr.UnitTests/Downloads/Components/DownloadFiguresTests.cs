using Ruvarr.Activity;
using Ruvarr.Downloads.Components;

using Shouldly;

namespace Ruvarr.UnitTests.Downloads.Components;

public sealed class DownloadFiguresTests
{
    private static readonly ActivityRunId RunId = new("run-1");
    private const long Megabyte = 1024 * 1024;

    [Fact]
    public void KnownSize_ShowsPercent_SizeOfTotal_Speed_AndTimeLeft()
    {
        // Arrange
        DownloadRunning running = new(RunId, "Episode", 311 * Megabyte, 486 * Megabyte, 9.2 * Megabyte, TimeSpan.FromSeconds(19.2));

        // Act
        DownloadFigures figures = DownloadFigures.Of(running);

        // Assert
        figures.ShouldBe(new DownloadFigures("63%", 63, "63%", DownloadBar.Known, "311.0 MB of 486.0 MB", "9.2 MB/s", "20 s left"));
    }

    [Fact]
    public void UnknownSize_ShowsBytesDownloaded_WithoutAPercent()
    {
        // Arrange
        DownloadRunning running = new(RunId, "Episode", 311 * Megabyte, null, 9.2 * Megabyte, null);

        // Act
        DownloadFigures figures = DownloadFigures.Of(running);

        // Assert
        figures.ShouldBe(new DownloadFigures("Downloading", null, "311.0 MB downloaded", DownloadBar.Unknown, "311.0 MB downloaded", "9.2 MB/s"));
    }

    [Fact]
    public void Finishing_ReadsFinishingUp_WithAFullBar() =>
        DownloadFigures.Of(new DownloadFinishing(RunId, "Episode"))
            .ShouldBe(new DownloadFigures("Finishing up", null, "Finishing up", DownloadBar.Finishing));

    [Fact]
    public void NoFiguresYet_MovesWithoutAValue() =>
        DownloadFigures.Of(null)
            .ShouldBe(new DownloadFigures("Downloading", null, "Downloading", DownloadBar.Unknown));

    [Fact]
    public void TheLastDownloadsOutcome_IsNotShownAsFigures() =>
        DownloadFigures.Of(new DownloadDone(RunId, "Earlier episode", 486 * Megabyte, TimeSpan.FromMinutes(1)))
            .ShouldBe(new DownloadFigures("Downloading", null, "Downloading", DownloadBar.Unknown));
}
