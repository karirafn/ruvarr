using Ruvarr.Contracts;

namespace Ruvarr.Programs.Domain;

internal sealed class TvdbEpisode
{
    private TvdbEpisode()
    {
    }

    public required int TvdbId { get; init; }

    public int SeasonNumber { get; private set; }

    public int EpisodeNumber { get; private set; }

    public SonarrEpisodeStatus SonarrStatus { get; internal set; }

    public bool HasIslTranslation { get; internal set; }

    internal bool UpdateNumbers(int seasonNumber, int episodeNumber)
    {
        if (SeasonNumber == seasonNumber && EpisodeNumber == episodeNumber)
        {
            return false;
        }

        SeasonNumber = seasonNumber;
        EpisodeNumber = episodeNumber;
        return true;
    }

    internal static TvdbEpisode Create(int tvdbId, int seasonNumber, int episodeNumber, bool hasIslTranslation = false)
    {
        return new TvdbEpisode
        {
            TvdbId = tvdbId,
            SeasonNumber = seasonNumber,
            EpisodeNumber = episodeNumber,
            HasIslTranslation = hasIslTranslation,
        };
    }
}