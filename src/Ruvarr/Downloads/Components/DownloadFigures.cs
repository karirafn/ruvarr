using Ruvarr.Activity;
using Ruvarr.Dashboard;

namespace Ruvarr.Downloads.Components;

public enum DownloadBar
{
    Known,
    Unknown,
    Finishing,
}

/// <summary>What the download panel shows of the running download's progress.</summary>
public sealed record DownloadFigures(
    string State,
    // Null while the size is unknown, so the bar moves without a value.
    int? Percent,
    string ValueText,
    DownloadBar Bar,
    string? Size = null,
    string? Rate = null,
    string? Left = null)
{
    internal static DownloadFigures Of(DownloadActivity? activity) => activity switch
    {
        DownloadRunning { Percent: { } percent, TotalSize: { } total } running => new DownloadFigures(
            $"{percent}%",
            percent,
            $"{percent}%",
            DownloadBar.Known,
            $"{DashboardFormat.FormatBytes(running.BytesDownloaded)} of {DashboardFormat.FormatBytes(total)}",
            RateOf(running),
            running.EstimatedRemaining is { } remaining ? DownloadsFormat.FormatTimeLeft(remaining) : null),
        DownloadRunning running => new DownloadFigures(
            "Downloading",
            null,
            $"{DashboardFormat.FormatBytes(running.BytesDownloaded)} downloaded",
            DownloadBar.Unknown,
            $"{DashboardFormat.FormatBytes(running.BytesDownloaded)} downloaded",
            RateOf(running)),
        DownloadFinishing => new DownloadFigures("Finishing up", null, "Finishing up", DownloadBar.Finishing),

        // No figures yet: ActivityMonitor has not published this download, or still holds the last one's outcome.
        _ => new DownloadFigures("Downloading", null, "Downloading", DownloadBar.Unknown),
    };

    private static string? RateOf(DownloadRunning running) =>
        running.RateBytesPerSecond is { } bytesPerSecond ? $"{DashboardFormat.FormatBytes((long)bytesPerSecond)}/s" : null;
}
