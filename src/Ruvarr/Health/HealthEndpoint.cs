namespace Ruvarr.Health;

internal static class HealthEndpoint
{
    internal const string Path = "/health";

    // Unauthenticated: the Docker HEALTHCHECK is the caller that has no credentials.
    // The default response writer emits only the status word.
    internal static IEndpointRouteBuilder MapHealth(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks(Path).AllowAnonymous();

        return endpoints;
    }
}
