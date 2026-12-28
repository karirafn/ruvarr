using System.Globalization;

using Ruvarr.Activity;
using Ruvarr.Contracts;
using Ruvarr.Dashboard;
using Ruvarr.ProgramRefreshQueue;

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

// Key changes with the toast's state, so each start, finishing step, finish and failure is announced once.
// DismissKey is the run's for running, finishing and done, and its own for a failure, so hiding a run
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
    private const string FinishingUp = "Finishing up";
    private const string DashboardHref = "/";
    private const string LibraryCheckHref = "/library-check";
    private const string ProgramsHref = "/programs";

    public static Toast From(DownloadActivity activity, TimeZoneInfo localZone) => activity switch
    {
        DownloadRunning running => Running(running),
        DownloadFinishing finishing => new Toast(
            Key: $"{finishing.RunId.Value}:finishing",
            DismissKey: finishing.RunId.Value,
            ToastTone.Running,
            ToastIcon.Download,
            finishing.Title,
            Meta: FinishingUp,
            DownloadsHref,
            new ToastBar(100, FinishingUp),
            Announcement: $"{FinishingUp} {finishing.Title}"),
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

    public static Toast From(RefreshActivity activity) => activity switch
    {
        RefreshRunningOne running => new Toast(
            Key: $"{running.RunId.Value}:running",
            DismissKey: running.RunId.Value,
            ToastTone.Running,
            ToastIcon.Sync,
            Title: $"Refreshing {running.Program.Name}",
            Meta: running.Step == RefreshStep.Ruv ? "Checking RÚV" : "Checking TVDB",
            RefreshHref(running.Program),
            new ToastBar(null, running.Step == RefreshStep.Ruv ? "Checking RÚV" : "Checking TVDB"),
            Announcement: $"Refreshing {running.Program.Name}"),
        RefreshRunningSeveral running => Running(running),
        RefreshDone done => Finished(done.RunId, $"Refreshed {Name(done.Target)}", RefreshMeta(done.Changes), RefreshHref(done.Target)),
        RefreshGone gone => Finished(gone.RunId, $"Refreshed {gone.Name}", "No longer on RÚV", ProgramsHref),
        RefreshFailed failed => RefreshFailure(failed),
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
        if (running.Percent is { } percent)
        {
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

    private static Toast Running(RefreshRunningSeveral running)
    {
        int percent = running.TotalCount == 0 ? 0 : running.DoneCount * 100 / running.TotalCount;
        string progress = string.Create(CultureInfo.InvariantCulture, $"{running.DoneCount} of {running.TotalCount} programs");
        string title = string.Create(CultureInfo.InvariantCulture, $"Refreshing {running.TotalCount} programs");

        return new Toast(
            Key: $"{running.RunId.Value}:running",
            DismissKey: running.RunId.Value,
            ToastTone.Running,
            ToastIcon.Sync,
            title,
            progress,
            ProgramsHref,
            new ToastBar(percent, progress),
            Announcement: title);
    }

    private static Toast Finished(ActivityRunId runId, string title, string meta, string href) => new(
        Key: $"{runId.Value}:done",
        DismissKey: runId.Value,
        ToastTone.Done,
        ToastIcon.Done,
        title,
        meta,
        href,
        new ToastBar(100, "Done"),
        Announcement: $"{title}. {meta}");

    private static Toast RefreshFailure(RefreshFailed failed)
    {
        string title = failed.Target is RefreshOfOne one
            ? $"Refreshing {one.Name} failed"
            : string.Create(CultureInfo.InvariantCulture, $"Refreshing {failed.FailedCount} of {failed.Target.ProgramCount} programs failed");
        string step = failed.FailedSteps switch
        {
            { Ruv: true, Tvdb: true } => "The RÚV and TVDB checks failed",
            { Ruv: true } => "The RÚV check failed",
            _ => "The TVDB check failed",
        };
        string meta = Join([step, .. ChangeCounts(failed.Changes ?? RefreshChanges.None)]);

        return new Toast(
            Key: $"{failed.RunId.Value}:failed",
            DismissKey: $"{failed.RunId.Value}:failed",
            ToastTone.Failed,
            ToastIcon.Warning,
            title,
            meta,
            RefreshHref(failed.Target),
            Bar: null,
            Announcement: $"{title}. {meta}");
    }

    private static string Name(RefreshTarget target) => target switch
    {
        RefreshOfOne one => one.Name,
        _ => string.Create(CultureInfo.InvariantCulture, $"{target.ProgramCount} programs"),
    };

    private static string RefreshHref(RefreshTarget target) => target switch
    {
        RefreshOfOne one => string.Create(CultureInfo.InvariantCulture, $"/program/{one.RuvId}"),
        _ => ProgramsHref,
    };

    // Null changes mean the state before or after could not be read, so nothing can be said about them.
    private static string RefreshMeta(RefreshChanges? changes)
    {
        if (changes is not { } known)
        {
            return "Finished";
        }

        string[] counts = ChangeCounts(known);
        return counts.Length == 0 ? "No changes" : Join(counts);
    }

    private static string[] ChangeCounts(RefreshChanges changes) =>
    [
        .. new[]
        {
            changes.SeriesFound > 0 ? string.Create(CultureInfo.InvariantCulture, $"{changes.SeriesFound} TVDB series found") : null,
            changes.NewEpisodes > 0 ? Count(changes.NewEpisodes, "new episode", "new episodes") : null,
            changes.NewMatches > 0 ? Count(changes.NewMatches, "new match", "new matches") : null,
            changes.MatchesCleared > 0 ? Count(changes.MatchesCleared, "match cleared", "matches cleared") : null,
            changes.EpisodesRemoved > 0 ? Count(changes.EpisodesRemoved, "episode removed", "episodes removed") : null,
        }.OfType<string>(),
    ];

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
