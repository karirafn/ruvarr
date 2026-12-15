using System.Globalization;

namespace Ruvarr.Dashboard;

internal static class DashboardFormat
{
    internal static double GetProgressPercent(EpisodeSyncCardInfo info)
    {
        int total = info.CompletedCount + info.Depth;
        return total == 0 ? 0 : (double)info.CompletedCount / total * 100;
    }

    internal static TimeSpan? GetEta(EpisodeSyncCardInfo info)
    {
        if (!info.IsRunning || info.LastRunDuration is null)
        {
            return null;
        }

        int total = info.CompletedCount + info.Depth;
        if (total == 0)
        {
            return null;
        }

        double remaining = 1.0 - (double)info.CompletedCount / total;
        return info.LastRunDuration.Value * remaining;
    }

    internal static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
        {
            return $"{(int)duration.TotalHours}h {duration.Minutes:D2}m";
        }

        if (duration.TotalMinutes >= 1)
        {
            return $"{(int)duration.TotalMinutes}m {duration.Seconds:D2}s";
        }

        return $"{(int)duration.TotalSeconds}s";
    }

    internal static double GetDownloadPercent(DownloadCardInfo download)
    {
        if (download.TotalSize is null or 0 || download.BytesDownloaded is null)
        {
            return 0;
        }

        return (double)download.BytesDownloaded.Value / download.TotalSize.Value * 100;
    }

    internal static string FormatBytes(long bytes)
    {
        const double Gigabyte = 1024.0 * 1024 * 1024;
        const double Megabyte = 1024.0 * 1024;
        const double Kilobyte = 1024.0;

        if (bytes >= Gigabyte)
        {
            return $"{bytes / Gigabyte:F1} GB";
        }

        if (bytes >= Megabyte)
        {
            return $"{bytes / Megabyte:F1} MB";
        }

        if (bytes >= Kilobyte)
        {
            return $"{bytes / Kilobyte:F1} KB";
        }

        return $"{bytes} B";
    }

    internal static string FormatTimestamp(DateTimeOffset? ts) =>
        ts?.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture) ?? "Never";

    internal static string FormatNextRun(DateTimeOffset? ts) =>
        ts?.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture) ?? "—";
}
