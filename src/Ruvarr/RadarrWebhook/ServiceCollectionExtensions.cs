using Ruvarr.Abstractions;
using Ruvarr.RadarrWebhook.Commands.ReceiveRadarrWebhook;
using Ruvarr.RadarrWebhook.Jobs;

namespace Ruvarr.RadarrWebhook;

internal static class ServiceCollectionExtensions
{
    // ICallbackUrlCandidates is registered once, by AddSonarrWebhook.
    internal static IServiceCollection AddRadarrWebhook(this IServiceCollection services)
    {
        services.AddSingleton<RadarrWebhookHealth>();
        services.AddTransient<RadarrWebhookReconciler>();
        services.AddTransient<IRequestHandler<ReceiveRadarrWebhookCommand>, ReceiveRadarrWebhookHandler>();
        services.AddHostedService<RadarrWebhookStartupReconcile>();

        return services;
    }
}