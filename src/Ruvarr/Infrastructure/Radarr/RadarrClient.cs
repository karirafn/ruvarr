using Polly;

using Ruvarr.Abstractions;
using Ruvarr.Settings;

namespace Ruvarr.Infrastructure.Radarr;

internal sealed class RadarrClient(HttpClient httpClient) : IRadarrClient
{
    private const string SystemStatusPath = "/api/v3/system/status";

    public async Task<RuvarrResult> TestConnectionAsync(Uri baseAddress, string apiKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);

        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(baseAddress, SystemStatusPath));
        request.Headers.TryAddWithoutValidation(RadarrDelegatingHandler.ApiKeyHeader, apiKey);

        try
        {
            using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

            return response.IsSuccessStatusCode
                ? RuvarrResult.Success
                : SettingsErrors.RadarrRespondedWithStatus((int)response.StatusCode);
        }
        catch (HttpRequestException ex)
        {
            return SettingsErrors.RadarrUnreachable(ex.Message);
        }
        catch (ExecutionRejectedException ex)
        {
            // The resilience pipeline rejects with its own exceptions on timeout or an open circuit.
            return SettingsErrors.RadarrUnreachable(ex.Message);
        }
    }
}
