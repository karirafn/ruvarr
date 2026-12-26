namespace Ruvarr.Infrastructure.Sonarr.Models;

internal sealed record class SonarrEpisodeFile(int Id, string? ReleaseGroup, SonarrMediaInfo? MediaInfo = null);
