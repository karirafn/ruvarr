using Ruvarr.Contracts;

namespace Ruvarr.Dashboard.Queries.GetShowsFeed;

public sealed record ShowsFeed(
    DateOnly Today,
    IReadOnlyList<FeedDay> YourShows,
    IReadOnlyList<NewProgram> NewOnRuv)
{
    public static ShowsFeed Empty(DateOnly today) => new(today, [], []);
}

public sealed record FeedDay(DateOnly Date, IReadOnlyList<FeedProgram> Programs)
{
    public int EpisodeCount => Programs.Sum(p => p.Episodes.Count);
}

public sealed record FeedProgram(int RuvId, string Name, Uri? ImageUrl, IReadOnlyList<FeedEpisode> Episodes);

public sealed record FeedEpisode(string RuvId, string? SeasonEpisodeLabel, string Title, EpisodeProgress Progress);

public enum EpisodeProgress
{
    NotMatched,
    Downloading,
    DownloadFailed,
    ViaRuvarr,
    AlreadyInSonarr,
    WaitingForSonarr,
}

public enum NewProgramAction
{
    None,
    Match,
    AddToSonarr,
    MatchMovie,
    AddToRadarr,
}

public enum NewProgramKind
{
    Series,
    Movie,
    OneOff,
}

public sealed record NewProgram(
    int RuvId,
    string Name,
    Uri? ImageUrl,
    NewProgramKind Kind,
    NewProgramAction Action,
    string? ForeignName = null,
    int? RuntimeMinutes = null,
    string? MovieTitle = null,
    int? MovieYear = null,
    int? TmdbId = null)
{
    internal static NewProgramKind KindFor(bool hasMultipleEpisodes, bool isMovieCandidate, bool hasMovie)
    {
        if (hasMultipleEpisodes)
        {
            return NewProgramKind.Series;
        }

        return isMovieCandidate || hasMovie ? NewProgramKind.Movie : NewProgramKind.OneOff;
    }

    internal static NewProgramAction ActionFor(
        bool hasSeries,
        bool hasMovie,
        bool isMonitored,
        bool isMovieCandidate = false,
        bool isRadarrConfigured = false,
        RadarrMovieStatus? radarrStatus = null)
    {
        if (hasSeries)
        {
            return isMonitored ? NewProgramAction.None : NewProgramAction.AddToSonarr;
        }

        if (hasMovie)
        {
            return isRadarrConfigured && radarrStatus == RadarrMovieStatus.NotTracked
                ? NewProgramAction.AddToRadarr
                : NewProgramAction.None;
        }

        if (isMovieCandidate)
        {
            return NewProgramAction.MatchMovie;
        }

        return isMonitored ? NewProgramAction.None : NewProgramAction.Match;
    }
}

internal static class EpisodeProgressRule
{
    // First match wins: a live or failed download says more than the Sonarr status it will change.
    internal static EpisodeProgress From(
        bool isMatched,
        IReadOnlyCollection<DownloadQueueStatus> downloadStatuses,
        SonarrEpisodeStatus? sonarrStatus)
    {
        if (!isMatched)
        {
            return EpisodeProgress.NotMatched;
        }

        if (downloadStatuses.Contains(DownloadQueueStatus.Downloading))
        {
            return EpisodeProgress.Downloading;
        }

        if (downloadStatuses.Contains(DownloadQueueStatus.Failed) || downloadStatuses.Contains(DownloadQueueStatus.Exhausted))
        {
            return EpisodeProgress.DownloadFailed;
        }

        if (downloadStatuses.Contains(DownloadQueueStatus.Complete))
        {
            return EpisodeProgress.ViaRuvarr;
        }

        return sonarrStatus == SonarrEpisodeStatus.Downloaded
            ? EpisodeProgress.AlreadyInSonarr
            : EpisodeProgress.WaitingForSonarr;
    }
}
