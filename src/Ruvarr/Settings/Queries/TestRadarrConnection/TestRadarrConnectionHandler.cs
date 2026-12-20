using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr;

namespace Ruvarr.Settings.Queries.TestRadarrConnection;

internal sealed class TestRadarrConnectionHandler(
    IRadarrClient radarrClient,
    ISettingsStore store) : IRequestHandler<TestRadarrConnectionQuery>
{
    public async Task<RuvarrResult> Handle(TestRadarrConnectionQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!Uri.TryCreate(request.RadarrBaseAddress, UriKind.Absolute, out Uri? baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
        {
            return SettingsErrors.InvalidRadarrBaseAddress;
        }

        string apiKey = request.UseStoredApiKey
            ? store.Current.RadarrApiKey
            : request.RadarrApiKey;

        return await radarrClient.TestConnectionAsync(baseUri, apiKey, cancellationToken);
    }
}
