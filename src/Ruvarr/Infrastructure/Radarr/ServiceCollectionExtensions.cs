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

        // Transient, not singleton: a singleton would pin one typed HttpClient and its handler forever,
        // so the factory could never rotate the handler.
        services.AddTransient<IRadarrClient>(sp => sp.GetRequiredService<RadarrClient>());

        return services;
    }
}
