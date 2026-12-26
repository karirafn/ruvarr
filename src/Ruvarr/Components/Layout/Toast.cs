using System.Globalization;

using Ruvarr.Activity;
using Ruvarr.Contracts;
using Ruvarr.Dashboard;

namespace Ruvarr.Components.Layout;

internal enum ToastTone
{
    Running,
    Done,
    Failed,
}

internal enum ToastIcon
{
    Download,
    Sync,
    Done,
    Warning,
}

// Percent is null for an indeterminate bar (download of unknown size).
internal sealed record ToastBar(int? Percent, string ValueText);

// Key changes with the toast's state, so each start, finish and failure is announced once.
// DismissKey is the run's for running and done, and its own for a failure, so hiding a run
// never hides its failure.
internal sealed record Toast(
    string Key,
    string DismissKey,
    ToastTone Tone,
    ToastIcon Icon,
    string Title,
    string Meta,
    string Href,
    ToastBar? Bar,
    string Announcement)
{
    private const string DownloadsHref = "/downloads";
    private const string DashboardHref = "/";
    private const string LibraryCheckHref = "/library-check";

    public static Toast From(DownloadActivity activity, TimeZoneInfo localZone) => activity switch
    {
        DownloadRunning running => Running(running),
        DownloadDone done => new Toast(
            Key: $"{done.RunId.Value}:done",
            DismissKey: done.RunId.Value,
            ToastTone.Done,
            ToastIcon.Done,
            Title: $"{done.Title} sent to Sonarr",
            Meta: $"Downloaded {DashboardFormat.FormatBytes(done.Size)} in {FormatElapsed(done.Duration)}",
            DownloadsHref,
            new ToastBar(100, "Done"),
            Announcement: $"{done.Title} sent to Sonarr"),
        DownloadFailed failed => new Toast(
            Key: $"{failed.RunId.Value}:failed",
            DismissKey: $"{failed.RunId.Value}:failed",
            ToastTone.Failed,
            ToastIcon.Warning,
            Title: $"{failed.Title} failed",
            Meta: $"{FailureDetail(failed, localZone)} · open Downloads",
            DownloadsHref,
            Bar: null,
            Announcement: $"{failed.Title} failed. {FailureDetail(failed, localZone)}"),
        _ => throw new ArgumentOutOfRangeException(nameof(activity), activity, null),
    };

    public static Toast From(SyncActivity activity) => activity switch
    {
        SyncRunning running => Running(running),
        SyncDone done => new Toast(
            Key: $"{done.RunId.Value}:done",
            DismissKey: done.RunId.Value,
            ToastTone.Done,
            ToastIcon.Done,
            Title: $"Synced {Count(done.ProgramCount, "program", "programs")}",
            Meta: $"{Count(done.NewEpisodeCount, "new episode", "new episodes")}",
            DashboardHref,
            new ToastBar(100, "Done"),
            Announcement: $"Synced {Count(done.ProgramCount, "program", "programs")}, {Count(done.NewEpisodeCount, "new episode", "new episodes")}"),
        SyncStalled stalled => Failure(
            stalled.RunId,
            "Episode sync stalled",
            stalled.Reason == StallReason.UpstreamRefreshFailing
                ? $"Program refresh failing {Count(stalled.UpstreamRefreshFailureCount, "run", "runs")} in a row"
                : $"No sync finished in {FormatElapsed(stalled.StalledFor)}"),
        SyncFailing failing => Failure(
            failing.RunId,
            "Episode sync failing",
            $"{Count(failing.ConsecutiveFailures, "run", "runs")} in a row"),
        _ => throw new ArgumentOutOfRangeException(nameof(activity), activity, null),
    };

    public static Toast From(LibraryCheckActivity activity) => activity switch
    {
        LibraryCheckRunning running => Running(running),
        LibraryCheckDone done => new Toast(
            Key: $"{done.RunId.Value}:done",
            DismissKey: done.RunId.Value,
            ToastTone.Done,
            ToastIcon.Done,
            Title: "Library check finished",
            Meta: $"{Count(done.FoundCount, "episode", "episodes")} to replace",
            LibraryCheckHref,
            new ToastBar(100, "Done"),
            Announcement: $"Library check finished, {Count(done.FoundCount, "episode", "episodes")} to replace"),
        LibraryCheckFailed failed => new Toast(
            Key: $"{failed.RunId.Value}:failed",
            DismissKey: $"{failed.RunId.Value}:failed",
            ToastTone.Failed,
            ToastIcon.Warning,
            Title: "Library check failed",
            Meta: $"{failed.Reason} · open Library check",
            LibraryCheckHref,
            Bar: null,
            Announcement: $"Library check failed. {failed.Reason}"),
        _ => throw new ArgumentOutOfRangeException(nameof(activity), activity, null),
    };

    internal static string FormatRemaining(TimeSpan remaining) =>
        remaining < TimeSpan.FromMinutes(1)
            ? "<1 min left"
            : string.Create(CultureInfo.InvariantCulture, $"{(int)Math.Ceiling(remaining.TotalMinutes)} min left");

    internal static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed.TotalHours >= 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalHours} h {elapsed.Minutes} min");
        }

        if (elapsed.TotalMinutes >= 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalMinutes} min {elapsed.Seconds} s");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalSeconds} s");
    }

    private static Toast Running(DownloadRunning running)
    {
        string? rate = running.RateBytesPerSecond is { } bytesPerSecond
            ? $"{DashboardFormat.FormatBytes((long)bytesPerSecond)}/s"
            : null;
        string? left = running.EstimatedRemaining is { } remaining ? FormatRemaining(remaining) : null;

        string meta;
        ToastBar bar;
        if (running.TotalSize is > 0 and { } total)
        {
            int percent = (int)Math.Clamp(running.BytesDownloaded * 100 / total, 0, 100);
            meta = Join($"{percent}%", rate, left);
            bar = new ToastBar(percent, JoinText($"{percent}%", left));
        }
        else
        {
            string downloaded = DashboardFormat.FormatBytes(running.BytesDownloaded);
            meta = Join(downloaded, rate);
            bar = new ToastBar(null, $"{downloaded} downloaded");
        }

        return new Toast(
            Key: $"{running.RunId.Value}:running",
            DismissKey: running.RunId.Value,
            ToastTone.Running,
            ToastIcon.Download,
            running.Title,
            meta,
            DownloadsHref,
            bar,
            Announcement: $"Downloading {running.Title}");
    }

    private static Toast Running(SyncRunning running)
    {
        int percent = running.TotalCount == 0 ? 0 : running.CompletedCount * 100 / running.TotalCount;
        string progress = string.Create(CultureInfo.InvariantCulture, $"{running.CompletedCount} of {running.TotalCount} programs");
        string? left = running.EstimatedRemaining is { } remaining ? FormatRemaining(remaining) : null;

        return new Toast(
            Key: $"{running.RunId.Value}:running",
            DismissKey: running.RunId.Value,
            ToastTone.Running,
            ToastIcon.Sync,
            "Syncing RÚV episodes",
            Join(progress, left),
            DashboardHref,
            new ToastBar(percent, JoinText(progress, left)),
            Announcement: "Syncing RÚV episodes");
    }

    private static Toast Running(LibraryCheckRunning running)
    {
        int percent = running.TotalCount == 0 ? 0 : running.CheckedCount * 100 / running.TotalCount;
        string progress = string.Create(CultureInfo.InvariantCulture, $"{running.CheckedCount} of {running.TotalCount} episodes");

        return new Toast(
            Key: $"{running.RunId.Value}:running",
            DismissKey: running.RunId.Value,
            ToastTone.Running,
            ToastIcon.Sync,
            "Checking library",
            progress,
            LibraryCheckHref,
            new ToastBar(percent, progress),
            Announcement: "Checking library");
    }

    private static Toast Failure(ActivityRunId runId, string title, string detail) => new(
        Key: $"{runId.Value}:failed",
        DismissKey: $"{runId.Value}:failed",
        ToastTone.Failed,
        ToastIcon.Warning,
        title,
        $"{detail} · open Dashboard",
        DashboardHref,
        Bar: null,
        Announcement: $"{title}. {detail}");

    private static string FailureDetail(DownloadFailed failed, TimeZoneInfo localZone)
    {
        if (failed.Status == DownloadQueueStatus.Failed && failed.NextRetryAtUtc is { } nextRetryAt)
        {
            DateTime local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nextRetryAt, DateTimeKind.Utc), localZone);
            return $"Retrying at {local.ToString("HH:mm", CultureInfo.InvariantCulture)}";
        }

        return $"Gave up after {Count(failed.RetryCount, "try", "tries")}";
    }

    private static string Count(int count, string singular, string plural) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {(count == 1 ? singular : plural)}");

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));

    private static string JoinText(params string?[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrEmpty(p)));
}
