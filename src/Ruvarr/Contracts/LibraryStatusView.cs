namespace Ruvarr.Contracts;

/// <summary>
/// One Library status as shown. <see cref="Percent"/> is filled in by the page from ActivityMonitor (ADR 0017).
/// </summary>
public sealed record LibraryStatusView(
    LibraryStatus Status,
    int? Percent = null,
    DateTime? NextRetryAt = null,
    string? RetryEpisodeRuvId = null)
{
    public LibraryStatusView WithPercent(int? percent) =>
        Status == LibraryStatus.Downloading ? this with { Percent = percent } : this;

    public string Words => WordsAt(DateTime.UtcNow);

    public string WordsAt(DateTime nowUtc) => Status switch
    {
        LibraryStatus.Downloading => Percent is { } percent ? $"Downloading {percent}%" : "Downloading",
        LibraryStatus.Pending => "Pending",
        LibraryStatus.Failed => NextRetryAt is { } next ? $"Failed · retry {RelativeTime.Format(next, nowUtc)}" : "Failed",
        LibraryStatus.Exhausted => "Failed",
        LibraryStatus.InLibraryViaRuvarr => "In library · via Ruvarr",
        LibraryStatus.InLibrary => "In library",
        LibraryStatus.Importing => "Importing",
        LibraryStatus.Missing => "Missing",
        LibraryStatus.NotTracked => "Not tracked",
        _ => throw new InvalidOperationException($"Unknown library status {Status}."),
    };

    public LibraryStatusIcon Icon => Status switch
    {
        LibraryStatus.Downloading => LibraryStatusIcon.ProgressRing,
        LibraryStatus.Pending or LibraryStatus.Importing => LibraryStatusIcon.Clock,
        LibraryStatus.Failed or LibraryStatus.Exhausted => LibraryStatusIcon.CircleX,
        LibraryStatus.InLibraryViaRuvarr => LibraryStatusIcon.CircleDownArrow,
        LibraryStatus.InLibrary => LibraryStatusIcon.CheckmarkCircle,
        LibraryStatus.Missing => LibraryStatusIcon.Warning,
        LibraryStatus.NotTracked => LibraryStatusIcon.Dash,
        _ => throw new InvalidOperationException($"Unknown library status {Status}."),
    };

    public string ColourToken => Status switch
    {
        LibraryStatus.Downloading => "--color-accent",
        LibraryStatus.Pending or LibraryStatus.Importing or LibraryStatus.NotTracked => "--color-text-muted",
        LibraryStatus.Failed or LibraryStatus.Exhausted => "--color-status-failing",
        LibraryStatus.InLibraryViaRuvarr or LibraryStatus.InLibrary => "--color-status-done",
        LibraryStatus.Missing => "--color-status-waiting",
        _ => throw new InvalidOperationException($"Unknown library status {Status}."),
    };
}
