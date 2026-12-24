namespace Ruvarr.Contracts;

/// <summary>
/// What Sonarr holds for an episode (the combined Sonarr episode status) or Radarr holds for a movie, as the Library status rule reads it.
/// </summary>
public enum ArrStatus
{
    NotTracked,
    Downloaded,
    Missing,
}
