using System.Globalization;

namespace Ruvarr.Dashboard;

internal static class DashboardFormat
{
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

    internal static DateOnly LocalDate(DateTimeOffset instant, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);

    internal static string FormatDayHeader(DateOnly day, DateOnly today)
    {
        if (day == today)
        {
            return "Today";
        }

        if (day == today.AddDays(-1))
        {
            return "Yesterday";
        }

        return day.ToString("dddd d MMMM", CultureInfo.InvariantCulture);
    }

    internal static string? FormatExpiry(DateOnly? expiryDate, DateOnly todayUtc)
    {
        if (expiryDate is not { } date)
        {
            return null;
        }

        int days = date.DayNumber - todayUtc.DayNumber;
        return days switch
        {
            <= 0 => "expires today",
            1 => "expires tomorrow",
            _ => $"expires in {days} days",
        };
    }

    internal static string FormatClock(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone).ToString("HH:mm", CultureInfo.InvariantCulture);
}
