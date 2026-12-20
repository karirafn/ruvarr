namespace Ruvarr.Programs.Domain;

/// <summary>
/// Whether a movie runtime in minutes is within ±10 % (inclusive) of a RÚV broadcast. RÚV broadcast cuts differ from
/// the catalogued runtime by a few minutes, while remakes and other same-title films usually differ by far more, so
/// the window separates them; a missing or zero runtime never matches.
/// </summary>
internal static class RuntimeWindow
{
    public static bool Contains(TimeSpan ruvDuration, int? runtimeMinutes)
    {
        if (runtimeMinutes is not > 0)
        {
            return false;
        }

        double minutes = ruvDuration.TotalMinutes;
        return Math.Abs(runtimeMinutes.Value - minutes) <= 0.10 * minutes;
    }
}
