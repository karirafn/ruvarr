namespace Ruvarr.Contracts;

public sealed record MovieDownloadSummary(
    string EpisodeRuvId,
    DownloadQueueStatus Status,
    DateTime? NextRetryAt,
    DateTime? Downloaded,
    bool CanRetry);

public sealed record MovieSummary(
    int ProgramRuvId,
    string ProgramName,
    string? ForeignName,
    int? RuntimeMinutes,
    Uri? ImageUrl,
    string? TmdbTitle,
    int? TmdbYear,
    int? TmdbMovieId,
    DateTime? NextLookup,
    RadarrMovieStatus? RadarrStatus,
    MovieDownloadSummary? Download);
