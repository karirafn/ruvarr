namespace Ruvarr.Contracts;

public sealed record ProgramSummary(
    string Channel,
    string ProgramName,
    int ProgramRuvId,
    bool IsMonitored,
    bool HasMissingEpisodes,
    string? SeriesName,
    Uri? TvdbUrl,
    int? TvdbSeriesId,
    Uri? RuvUrl,
    EpisodeMatchStatus EpisodeMatchStatus,
    Uri? ImageUrl,
    bool IsMovieMatch,
    string? Description,
    int EpisodeCount,
    IReadOnlyList<int> ManualSeasons,
    string? ParsedSeasonToken,
    int? ParsedSeasonNumber,
    bool IsMovieCandidate,
    string? ForeignName,
    int? RuvRuntimeMinutes,
    int? TmdbMovieId,
    string? TmdbTitle = null,
    int? TmdbYear = null,
    RadarrMovieStatus? RadarrStatus = null,
    LibraryStatusView? LibraryStatus = null,
    Uri? SonarrUrl = null,
    Uri? RadarrUrl = null,
    DateTime? NextLookup = null,
    int? StatedSeasonLength = null,
    bool IsLeftUnmatched = false,
    DateTime? Created = null)
{
    public bool IsMovie => IsMovieMatch || IsMovieCandidate;
}