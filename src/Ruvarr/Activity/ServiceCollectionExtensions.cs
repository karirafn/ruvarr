using Ruvarr.Components.Layout;

namespace Ruvarr.Activity;

internal static class ServiceCollectionExtensions
{
    internal static IServiceCollection AddActivity(this IServiceCollection services)
    {
        services.AddSingleton<ActivityMonitor>();
        services.AddHostedService(sp => sp.GetRequiredService<ActivityMonitor>());
        services.AddScoped<ToastDismissals>();

        return services;
    }
}
