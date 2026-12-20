using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

using Ruvarr.Abstractions;
using Ruvarr.RadarrWebhook.Commands.ReceiveRadarrWebhook;

namespace Ruvarr.RadarrWebhook;

internal static class RadarrWebhookEndpoint
{
    internal const string Path = "/api/radarr/webhook";

    // Unauthenticated by decision, like the Sonarr webhook: Ruvarr and Radarr share a private network,
    // and a delivery can only refresh a known movie's status from Radarr's API (docs/adr/0014, 0016).
    internal static IEndpointRouteBuilder MapRadarrWebhook(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(Path, ReceiveAsync).AllowAnonymous();

        return endpoints;
    }

    // Radarr refuses to save a webhook whose test delivery fails, so every well-formed delivery is
    // acknowledged, including ones Ruvarr ignores.
    private static async Task<IResult> ReceiveAsync(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReceiveRadarrWebhookCommand? delivery,
        IRequestHandler<ReceiveRadarrWebhookCommand> handler,
        CancellationToken cancellationToken)
    {
        if (delivery is not null)
        {
            await handler.Handle(delivery, cancellationToken);
        }

        return Results.Ok();
    }
}