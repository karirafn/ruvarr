using Ruvarr.Contracts;

namespace Ruvarr.Programs.Components;

internal static class RadarrPill
{
    public static (string CssClass, string Label) Describe(RadarrMovieStatus status) => status switch
    {
        RadarrMovieStatus.Downloaded => ("status-pill--done", "Downloaded"),
        RadarrMovieStatus.Missing => ("status-pill--waiting", "Missing"),
        _ => ("status-pill--unmonitored", "Not tracked"),
    };
}
