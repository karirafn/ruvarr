using System.Globalization;
using Ruvarr.Dashboard;

namespace Ruvarr.Components.Lists;

internal static class ListDates
{
    /// <summary>"added 2026-12-24", the date in the server's time zone.</summary>
    internal static string FormatAdded(DateTime createdUtc, TimeZoneInfo zone)
    {
        DateTimeOffset instant = new(DateTime.SpecifyKind(createdUtc, DateTimeKind.Utc));
        return "added " + DashboardFormat.LocalDate(instant, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    internal static DateOnly TodayUtc(TimeProvider time) => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

    internal static string JoinParts(params string?[] parts)
    {
        string joined = string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
        return joined;
    }
}
