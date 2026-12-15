namespace Ruvarr.Health;

internal static class HealthEndpoint
{
    internal const string Path = "/health";

    // Unauthenticated: the Docker HEALTHCHECK and the deploy script probe it without credentials.
    // The default response writer emits only the status word.
    internal static IEndpointRouteBuilder MapHealth(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks(Path).AllowAnonymous();

        return endpoints;
    }
}
