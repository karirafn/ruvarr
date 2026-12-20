using Microsoft.Extensions.Caching.Memory;

using Ruvarr.Abstractions;

namespace Ruvarr.Infrastructure.Radarr;

internal static class ServiceCollectionExtensions
{
    internal static IServiceCollection AddRadarr(this IServiceCollection services)
    {
        services.AddTransient<RadarrDelegatingHandler>();
        services.AddHttpClient<RadarrClient>(client =>
            {
                client.BaseAddress = RadarrDelegatingHandler.PlaceholderBaseAddress;
                client.Timeout = Timeout.InfiniteTimeSpan;
            })
            .AddRuvarrResilience()
            .AddHttpMessageHandler<RadarrDelegatingHandler>();

        // The caching client is a singleton for its cache and lock; it resolves a fresh typed RadarrClient per call,
        // so the factory can still rotate the handler.
        services.AddSingleton(sp =>
            new CachingRadarrClient(
                () => sp.GetRequiredService<RadarrClient>(),
                sp.GetRequiredService<IMemoryCache>()));
        services.AddSingleton<IRadarrClient>(sp => sp.GetRequiredService<CachingRadarrClient>());
        services.AddSingleton<IRadarrMissingMoviesCache>(sp => sp.GetRequiredService<CachingRadarrClient>());

        return services;
    }
}