using System.Text.Json;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Tvdb.Models;

namespace Ruvarr.Infrastructure.Tvdb;

internal sealed class TvdbClient(ILogger<TvdbClient> logger, HttpClient client) : ApiClient(logger, client), ITvdbClient
{
    internal const int MaxPageCount = 20;

    public async Task<SearchResponse> SearchAsync(
        string? query = null,
        string? type = null,
        int? year = null,
        string? company = null,
        string? country = null,
        string? directory = null,
        string? language = null,
        string? network = null,
        string? remoteId = null,
        int? offset = null,
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        string path = new TvdbSearchPathBuilder()
            .WithQuery(query)
            .WithType(type)
            .WithYear(year)
            .WithCompany(company)
            .WithCountry(country)
            .WithDirectory(directory)
            .WithLanguage(language)
            .WithNetwork(network)
            .WithRemoteId(remoteId)
            .WithOffset(offset)
            .WithLimit(limit)
            .Build();

        Result<SearchResponse> result = await GetAsync<SearchResponse>(path, cancellationToken);
        return result.Match(v => v, _ => throw new InvalidOperationException("Failed to search the TVDB"));
    }

    public async Task<SeriesData?> GetSeriesAsync(int id, CancellationToken cancellationToken = default)
    {
        Result<SeriesResponse> firstPageResult = await GetAsync<SeriesResponse>($"v4/series/{id}/episodes/default?page=0", cancellationToken);

        if (firstPageResult.IsFailure)
        {
            return null;
        }

        SeriesResponse firstPage = firstPageResult.FromResult();

        if (firstPage.Data is null)
        {
            return null;
        }

        if (firstPage.Links.Next is null)
        {
            return firstPage.Data;
        }

        List<Episode> allEpisodes = [..firstPage.Data.Episodes];
        int page = 1;

        while (page < MaxPageCount)
        {
            Result<SeriesResponse> nextPageResult = await GetAsync<SeriesResponse>($"v4/series/{id}/episodes/default?page={page}", cancellationToken);

            if (nextPageResult.IsFailure)
            {
                return null;
            }

            SeriesResponse nextPage = nextPageResult.FromResult();

            if (nextPage.Data is null)
            {
                return null;
            }

            allEpisodes.AddRange(nextPage.Data.Episodes);

            if (nextPage.Links.Next is null)
            {
                break;
            }

            page++;
        }

        if (page >= MaxPageCount)
        {
            logger.LogWarning(
                "GetSeriesAsync for series {SeriesId} hit the page cap of {MaxPageCount}. Some episodes may be missing.",
                id,
                MaxPageCount);
        }

        return firstPage.Data with { Episodes = allEpisodes };
    }

    public async Task<Result<SeriesNetworks>> GetSeriesNetworksAsync(int id, CancellationToken cancellationToken = default)
    {
        string path = $"v4/series/{id}/extended?short=true";

        try
        {
            Result<TvdbResponse<SeriesNetworks?>> result = await GetAsync<TvdbResponse<SeriesNetworks?>>(path, cancellationToken);

            return result.Match<Result<SeriesNetworks>>(
                v => v.Data is null ? ApiClientErrors.RequestFailed : v.Data,
                error => error);
        }
        // GetAsync lets both through: JsonException from an unreadable body, InvalidOperationException from a refused TVDB login.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            logger.LogError(ex, "GET {Path} failed.", path);
            return ApiClientErrors.RequestFailed;
        }
    }

    public async Task<Episode?> GetEpisodeAsync(int id, CancellationToken cancellationToken = default)
    {
        Result<TvdbResponse<Episode?>> result = await GetAsync<TvdbResponse<Episode?>>($"v4/episodes/{id}", cancellationToken);
        return result.Match(v => v.Data, _ => null);
    }

    public async Task<EpisodeTranslation?> GetEpisodeTranslationAsync(
        int id,
        string language = "isl",
        CancellationToken cancellationToken = default)
    {
        Result<TvdbResponse<EpisodeTranslation?>> result = await GetAsync<TvdbResponse<EpisodeTranslation?>>($"v4/episodes/{id}/translations/{language}", cancellationToken);
        return result.Match(v => v.Data, _ => null);
    }
}
