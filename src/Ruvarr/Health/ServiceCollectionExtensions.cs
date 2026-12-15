namespace Ruvarr.Health;

internal static class ServiceCollectionExtensions
{
    // Checks cover only what Ruvarr needs to serve. Outbound services (Sonarr, TVDB, TMDB, RÚV) are
    // left out, because the deploy rolls back an unhealthy container and their outages are not a release fault.
    internal static IServiceCollection AddHealth(this IServiceCollection services)
    {
        services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>("database")
            .AddCheck<DownloadsRootHealthCheck>("downloads-root");

        return services;
    }
}
