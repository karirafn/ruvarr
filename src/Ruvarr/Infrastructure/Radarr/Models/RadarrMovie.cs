namespace Ruvarr.Infrastructure.Radarr.Models;

// The fields of Radarr's MovieResource that the movie status needs.
public sealed record class RadarrMovie(
    int Id,
    int TmdbId,
    bool HasFile,
    bool Monitored,
    bool IsAvailable);