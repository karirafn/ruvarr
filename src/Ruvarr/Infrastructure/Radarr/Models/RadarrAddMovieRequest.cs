namespace Ruvarr.Infrastructure.Radarr.Models;

// The fields of Radarr's MovieResource that an add needs. The movie is added monitored and without an indexer search,
// because Ruvarr's own download supplies the file; a search could grab a release that Ruvarr's file then supersedes.
internal sealed record class RadarrAddMovieRequest(int TmdbId, string Title, int QualityProfileId, string RootFolderPath)
{
    public bool Monitored { get; } = true;

    // Radarr's MovieStatusType value; "released" lets a movie that is already broadcast count as available at once.
    public string MinimumAvailability { get; } = "released";

    public RadarrAddMovieOptions AddOptions { get; } = new(SearchForMovie: false);
}

internal sealed record class RadarrAddMovieOptions(bool SearchForMovie);
