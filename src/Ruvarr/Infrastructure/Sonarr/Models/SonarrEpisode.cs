namespace Ruvarr.Infrastructure.Sonarr.Models;

// EpisodeFile is only sent when the list is read with includeEpisodeFile=true.
internal sealed record class SonarrEpisode(
    int Id,
    int SeriesId,
    int TvdbId,
    int SeasonNumber,
    int EpisodeNumber,
    bool HasFile,
    bool Monitored,
    int? EpisodeFileId = null,
    SonarrEpisodeFile? EpisodeFile = null);
