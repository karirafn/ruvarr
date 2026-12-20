using Ruvarr.Settings;

namespace Ruvarr.Infrastructure.Radarr;

internal sealed class RadarrDelegatingHandler(ISettingsStore settingsStore) : DelegatingHandler
{
    internal const string ApiKeyHeader = "X-Api-Key";

    // Never dialled: requests addressed here are rewritten against the saved Radarr base address.
    // It exists only because HttpClient requires an absolute BaseAddress.
    internal static readonly Uri PlaceholderBaseAddress = new("https://unconfigured");

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        RuvarrSettings settings = settingsStore.Current;

        // A request addressed elsewhere carries its own target and key, such as a connection test of unsaved values.
        if (request.RequestUri is null || request.RequestUri.Host != PlaceholderBaseAddress.Host)
        {
            return base.SendAsync(request, cancellationToken);
        }

        if (Uri.TryCreate(settings.RadarrBaseAddress, UriKind.Absolute, out Uri? baseUri))
        {
            request.RequestUri = new Uri(baseUri, request.RequestUri.PathAndQuery);
        }

        if (!string.IsNullOrEmpty(settings.RadarrApiKey))
        {
            request.Headers.Remove(ApiKeyHeader);
            request.Headers.Add(ApiKeyHeader, settings.RadarrApiKey);
        }

        return base.SendAsync(request, cancellationToken);
    }
}
