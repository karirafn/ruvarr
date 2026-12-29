namespace Ruvarr.Contracts;

public sealed record EpisodeSummary(
    string EpisodeTitle,
    string EpisodeRuvId,
    string EpisodeDescription,
    IReadOnlyList<TvdbEpisodeSummary> TvdbMatches,
    DateTime FirstRun,
    Uri? RuvUrl,
    TimeSpan Duration,
    SonarrEpisodeStatus? SonarrStatus,
    LibraryStatusView? LibraryStatus = null,
    DateOnly? ExpiryDate = null,
    int? RuvEpisodeNumber = null,
    bool IsLeftUnmatched = false);