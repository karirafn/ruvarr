using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr.Models;

namespace Ruvarr.Infrastructure.Radarr;

internal interface IRadarrClient
{
    /// <summary>
    /// Checks <paramref name="baseAddress"/> and <paramref name="apiKey"/> as given, not the saved
    /// Radarr settings, so values can be tested before they are saved.
    /// </summary>
    Task<RuvarrResult> TestConnectionAsync(Uri baseAddress, string apiKey, CancellationToken cancellationToken = default);

    /// <summary>Radarr's movies with <paramref name="tmdbId"/>; empty when Radarr does not hold the movie.</summary>
    Task<Result<IReadOnlyList<RadarrMovie>>> GetMoviesAsync(int tmdbId, CancellationToken cancellationToken = default);

    /// <summary>Every monitored movie on Radarr's wanted/missing list, across all pages.</summary>
    Task<Result<IReadOnlyCollection<RadarrMovie>>> GetMissingMoviesAsync(CancellationToken cancellationToken = default);

    /// <summary>The files Radarr's import scan finds in <paramref name="folder"/>.</summary>
    Task<Result<IReadOnlyList<RadarrManualImportFile>>> GetManualImportsAsync(string folder, CancellationToken cancellationToken = default);

    /// <summary>Posts Radarr's <c>ManualImport</c> command for <paramref name="files"/>.</summary>
    Task<RuvarrResult> ManualImportFilesAsync(IEnumerable<RadarrManualImportRequest> files, CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<RadarrRootFolder>>> GetRootFoldersAsync(CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<RadarrQualityProfile>>> GetQualityProfilesAsync(CancellationToken cancellationToken = default);

    Task<RuvarrResult> AddMovieAsync(RadarrAddMovieRequest request, CancellationToken cancellationToken = default);
}
