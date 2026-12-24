namespace Ruvarr.Contracts;

internal static class RelativeTime
{
    public static string Format(DateTime nextUtc, DateTime nowUtc)
    {
        TimeSpan remaining = nextUtc - nowUtc;
        if (remaining <= TimeSpan.Zero)
        {
            return "due now";
        }

        if (remaining.TotalHours < 1)
        {
            return $"in ~{Math.Max(1, (int)remaining.TotalMinutes)}m";
        }

        if (remaining.TotalHours < 24)
        {
            return $"in ~{(int)remaining.TotalHours}h";
        }

        return $"in ~{(int)remaining.TotalDays}d";
    }
}
