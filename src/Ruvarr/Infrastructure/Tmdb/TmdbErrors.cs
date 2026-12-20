using Ruvarr.Abstractions;

namespace Ruvarr.Infrastructure.Tmdb;

public static class TmdbErrors
{
    public const string MovieNotFoundCode = "Tmdb.MovieNotFound";
    public const string MovieWithoutReleaseDateCode = "Tmdb.MovieWithoutReleaseDate";
    public const string UnreachableCode = "Tmdb.Unreachable";

    public static readonly RuvarrError MovieNotFound = new(MovieNotFoundCode, "Movie was not found in TMDB.");
    public static readonly RuvarrError MovieWithoutReleaseDate = new(MovieWithoutReleaseDateCode, "The TMDB movie has no release date, so its year is unknown.");
    public static readonly RuvarrError Unreachable = new(UnreachableCode, "Could not connect to TMDB.");
}
