using System.Collections.Specialized;
using System.Web;

using Polly;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.Settings;

namespace Ruvarr.Infrastructure.Radarr;

internal sealed class RadarrClient : ApiClient, IRadarrClient
{
    private const string SystemStatusPath = "/api/v3/system/status";
    private const int MissingPageSize = 500;

    private readonly HttpClient _httpClient;

    public RadarrClient(ILogger<RadarrClient> logger, HttpClient httpClient)
        : base(logger, httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<RuvarrResult> TestConnectionAsync(Uri baseAddress, string apiKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);

        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(baseAddress, SystemStatusPath));
        request.Headers.TryAddWithoutValidation(RadarrDelegatingHandler.ApiKeyHeader, apiKey);

        try
        {
            using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken);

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

    public Task<Result<IReadOnlyList<RadarrMovie>>> GetMoviesAsync(int tmdbId, CancellationToken cancellationToken = default) =>
        GetMany<RadarrMovie>($"api/v3/movie?tmdbId={tmdbId}", cancellationToken);

    public Task<Result<IReadOnlyList<RadarrManualImportFile>>> GetManualImportsAsync(string folder, CancellationToken cancellationToken = default)
    {
        NameValueCollection parameters = HttpUtility.ParseQueryString(string.Empty);
        parameters.Add("folder", folder);

        return GetMany<RadarrManualImportFile>($"api/v3/manualimport?{HttpUtility.UrlPathEncode(parameters.ToString())}", cancellationToken);
    }

    public Task<RuvarrResult> ManualImportFilesAsync(IEnumerable<RadarrManualImportRequest> files, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, "api/v3/command", new RadarrManualImportCommand(files), cancellationToken);

    public Task<Result<IReadOnlyList<RadarrRootFolder>>> GetRootFoldersAsync(CancellationToken cancellationToken = default) =>
        GetMany<RadarrRootFolder>("api/v3/rootfolder", cancellationToken);

    public Task<Result<IReadOnlyList<RadarrQualityProfile>>> GetQualityProfilesAsync(CancellationToken cancellationToken = default) =>
        GetMany<RadarrQualityProfile>("api/v3/qualityprofile", cancellationToken);

    public Task<RuvarrResult> AddMovieAsync(RadarrAddMovieRequest request, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, "api/v3/movie", request, cancellationToken);

    public async Task<Result<IReadOnlyCollection<RadarrMovie>>> GetMissingMoviesAsync(CancellationToken cancellationToken = default)
    {
        List<RadarrMovie> movies = [];
        int page = 1;
        bool more = true;

        while (more)
        {
            Result<RadarrMoviePage> result = await GetAsync<RadarrMoviePage>(
                $"api/v3/wanted/missing?page={page}&pageSize={MissingPageSize}&monitored=true",
                cancellationToken);

            if (result.IsFailure)
            {
                return result.Error;
            }

            RadarrMoviePage current = result.FromResult();
            movies.AddRange(current.Records);
            page++;

            // An empty page also ends the loop, so a total that changes while paging cannot loop forever.
            more = current.Records.Count > 0 && movies.Count < current.TotalRecords;
        }

        return movies;
    }

    public Task<Result<IReadOnlyList<RadarrNotification>>> GetNotificationsAsync(CancellationToken cancellationToken = default) =>
        GetMany<RadarrNotification>("api/v3/notification", cancellationToken);

    public Task<RuvarrResult> TestNotificationAsync(RadarrNotification notification, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, "api/v3/notification/test", notification, cancellationToken);

    public Task<RuvarrResult> CreateNotificationAsync(RadarrNotification notification, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, "api/v3/notification", notification, cancellationToken);

    public Task<RuvarrResult> UpdateNotificationAsync(int id, RadarrNotification notification, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Put, $"api/v3/notification/{id}", notification with { Id = id }, cancellationToken);
}