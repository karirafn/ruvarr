namespace Ruvarr.Contracts;

public sealed record TmdbMovieSuggestion(int TmdbId, string Title, int? Year, int? RuntimeMinutes, Uri? PosterUrl);
