using Ruvarr.Abstractions;

namespace Ruvarr.Infrastructure.Radarr;

internal interface IRadarrClient
{
    /// <summary>
    /// Checks <paramref name="baseAddress"/> and <paramref name="apiKey"/> as given, not the saved
    /// Radarr settings, so values can be tested before they are saved.
    /// </summary>
    Task<RuvarrResult> TestConnectionAsync(Uri baseAddress, string apiKey, CancellationToken cancellationToken = default);
}
