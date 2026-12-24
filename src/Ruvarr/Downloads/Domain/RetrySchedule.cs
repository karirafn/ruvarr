namespace Ruvarr.Downloads.Domain;

internal static class RetrySchedule
{
    internal const int MaxRetries = 5;
    internal const int MaxTries = MaxRetries + 1;

    // A retry that would land on or after the expiry date is brought forward to halfway there, so the remaining
    // tries happen while RÚV still serves the episode (ADR 0004). Iceland keeps UTC all year, so the date starts
    // at midnight UTC.
    internal static DateTime ComputeNextRetry(int retryCount, DateOnly? expiryDate)
    {
        DateTime now = DateTime.UtcNow;
        DateTime normal = now.Add(Rung(retryCount));

        if (expiryDate is not { } date)
        {
            return normal;
        }

        DateTime start = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        if (now >= start || normal < start)
        {
            return normal;
        }

        return now + ((start - now) / 2);
    }

    private static TimeSpan Rung(int retryCount) => retryCount switch
    {
        1 => TimeSpan.FromHours(1),
        2 => TimeSpan.FromHours(2),
        3 => TimeSpan.FromHours(4),
        4 => TimeSpan.FromDays(1),
        _ => TimeSpan.FromDays(7),
    };
}
