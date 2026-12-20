using Microsoft.Extensions.Caching.Memory;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr.Models;

namespace Ruvarr.Infrastructure.Radarr;

internal sealed class CachingRadarrClient(
    Func<IRadarrClient> innerClientFactory,
    IMemoryCache cache) : IRadarrClient, IRadarrMissingMoviesCache, IDisposable
{
    private const string CacheKey = "radarr-missing-movies";
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _semaphore = new(1, 1);

    public async Task<Result<IReadOnlyCollection<RadarrMovie>>> GetMissingMoviesAsync(CancellationToken cancellationToken = default)
    {
        if (cache.TryGetValue(CacheKey, out IReadOnlyCollection<RadarrMovie>? cached))
        {
            return new Result<IReadOnlyCollection<RadarrMovie>>(cached!);
        }

        bool acquired = false;
        try
        {
            await _semaphore.WaitAsync(cancellationToken);
            acquired = true;

            if (cache.TryGetValue(CacheKey, out cached))
            {
                return new Result<IReadOnlyCollection<RadarrMovie>>(cached!);
            }

            Result<IReadOnlyCollection<RadarrMovie>> result =
                await innerClientFactory().GetMissingMoviesAsync(cancellationToken);

            // A failure is never cached: "Radarr is down" must not be served later as "Radarr has nothing".
            if (result.IsSuccess)
            {
                cache.Set(CacheKey, result.FromResult(), new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = CacheDuration,
                    Size = 1
                });
            }

            return result;
        }
        finally
        {
            if (acquired) _semaphore.Release();
        }
    }

    public Task<RuvarrResult> TestConnectionAsync(Uri baseAddress, string apiKey, CancellationToken cancellationToken = default) =>
        innerClientFactory().TestConnectionAsync(baseAddress, apiKey, cancellationToken);

    public Task<Result<IReadOnlyList<RadarrMovie>>> GetMoviesAsync(int tmdbId, CancellationToken cancellationToken = default) =>
        innerClientFactory().GetMoviesAsync(tmdbId, cancellationToken);

    public Task<Result<IReadOnlyList<RadarrManualImportFile>>> GetManualImportsAsync(string folder, CancellationToken cancellationToken = default) =>
        innerClientFactory().GetManualImportsAsync(folder, cancellationToken);

    public Task<RuvarrResult> ManualImportFilesAsync(IEnumerable<RadarrManualImportRequest> files, CancellationToken cancellationToken = default) =>
        innerClientFactory().ManualImportFilesAsync(files, cancellationToken);

    public Task<Result<IReadOnlyList<RadarrRootFolder>>> GetRootFoldersAsync(CancellationToken cancellationToken = default) =>
        innerClientFactory().GetRootFoldersAsync(cancellationToken);

    public Task<Result<IReadOnlyList<RadarrQualityProfile>>> GetQualityProfilesAsync(CancellationToken cancellationToken = default) =>
        innerClientFactory().GetQualityProfilesAsync(cancellationToken);

    public Task<RuvarrResult> AddMovieAsync(RadarrAddMovieRequest request, CancellationToken cancellationToken = default) =>
        innerClientFactory().AddMovieAsync(request, cancellationToken);

    public Task<Result<IReadOnlyList<RadarrNotification>>> GetNotificationsAsync(CancellationToken cancellationToken = default) =>
        innerClientFactory().GetNotificationsAsync(cancellationToken);

    public Task<RuvarrResult> TestNotificationAsync(RadarrNotification notification, CancellationToken cancellationToken = default) =>
        innerClientFactory().TestNotificationAsync(notification, cancellationToken);

    public Task<RuvarrResult> CreateNotificationAsync(RadarrNotification notification, CancellationToken cancellationToken = default) =>
        innerClientFactory().CreateNotificationAsync(notification, cancellationToken);

    public Task<RuvarrResult> UpdateNotificationAsync(int id, RadarrNotification notification, CancellationToken cancellationToken = default) =>
        innerClientFactory().UpdateNotificationAsync(id, notification, cancellationToken);

    public void InvalidateMissingMovies() => cache.Remove(CacheKey);

    public void Dispose() => _semaphore.Dispose();
}