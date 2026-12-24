namespace Ruvarr.Contracts;

/// <summary>
/// What Radarr says about one movie. <see cref="IsInRadarr"/> is separate from <see cref="Status"/> because an
/// unmonitored movie that Radarr holds is <see cref="RadarrMovieStatus.NotTracked"/> too.
/// </summary>
public sealed record RadarrMovieLookup
{
    private RadarrMovieLookup(RadarrMovieStatus status, bool isInRadarr)
    {
        Status = status;
        IsInRadarr = isInRadarr;
    }

    public RadarrMovieStatus Status { get; }

    public bool IsInRadarr { get; }

    public static RadarrMovieLookup Absent { get; } = new(RadarrMovieStatus.NotTracked, isInRadarr: false);

    public static RadarrMovieLookup Held(RadarrMovieStatus status) => new(status, isInRadarr: true);
}
