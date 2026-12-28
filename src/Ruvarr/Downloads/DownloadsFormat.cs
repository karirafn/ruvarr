using System.Globalization;

using Ruvarr.Dashboard;

namespace Ruvarr.Downloads;

internal static class DownloadsFormat
{
    // The toast says "<1 min left"; the page has room to count the last seconds.
    public static string FormatTimeLeft(TimeSpan remaining) =>
        remaining < TimeSpan.FromMinutes(1)
            ? string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds))} s left")
            : string.Create(CultureInfo.InvariantCulture, $"{(int)Math.Ceiling(remaining.TotalMinutes)} min left");

    public static string? FormatLength(TimeSpan length)
    {
        if (length <= TimeSpan.Zero)
        {
            return null;
        }

        int minutes = Math.Max(1, (int)Math.Round(length.TotalMinutes, MidpointRounding.AwayFromZero));
        (int hours, int rest) = Math.DivRem(minutes, 60);
        return (hours, rest) switch
        {
            (0, _) => string.Create(CultureInfo.InvariantCulture, $"{rest} min"),
            (_, 0) => string.Create(CultureInfo.InvariantCulture, $"{hours} h"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{hours} h {rest} min"),
        };
    }

    public static string? FormatExpiry(DateOnly? expiryDate, DateOnly today) =>
        DashboardFormat.FormatExpiry(expiryDate, today) is { Length: > 0 } text
            ? string.Concat(char.ToUpperInvariant(text[0]).ToString(), text[1..])
            : null;

    public static bool ExpiresSoon(DateOnly? expiryDate, DateOnly today) =>
        expiryDate is { } date && date.DayNumber - today.DayNumber <= 1;

    // The share of the list's longest length, as a CSS number, so every row's block is drawn on one scale.
    public static string LengthShare(TimeSpan length, TimeSpan longest) =>
        longest <= TimeSpan.Zero || length <= TimeSpan.Zero
            ? "0"
            : Math.Round(length / longest, 4).ToString("0.####", CultureInfo.InvariantCulture);

    // The block's flex weight: its minutes, so each episode takes its own share of the group's strip.
    public static string BlockWeight(TimeSpan length) =>
        Math.Max(0, Math.Round(length.TotalMinutes, 2)).ToString("0.##", CultureInfo.InvariantCulture);
}
