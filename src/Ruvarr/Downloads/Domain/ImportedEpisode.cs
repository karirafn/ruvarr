namespace Ruvarr.Downloads.Domain;

// Season and number are the ones Sonarr's episode list reported at import, kept so a file can be found
// in its old slot after TVDB renumbers the episode. Seasons follow TvdbEpisode, so 0 is a special.
internal sealed record ImportedEpisode(int TvdbId, int SeasonNumber, int EpisodeNumber);
