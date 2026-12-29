namespace Ruvarr.Contracts;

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
    LibraryStatusView? LibraryStatus,
    string Channel,
    Uri? RuvUrl,
    bool IsLeftUnmatched = false,
    DateTime? Created = null,
    DateOnly? ExpiryDate = null);
