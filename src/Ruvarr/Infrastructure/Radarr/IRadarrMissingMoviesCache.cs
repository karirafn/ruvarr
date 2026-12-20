namespace Ruvarr.Infrastructure.Radarr;

internal interface IRadarrMissingMoviesCache
{
    void InvalidateMissingMovies();
}