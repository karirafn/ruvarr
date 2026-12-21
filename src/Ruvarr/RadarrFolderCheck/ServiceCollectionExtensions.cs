namespace Ruvarr.RadarrFolderCheck;

internal static class ServiceCollectionExtensions
{
    internal static IServiceCollection AddRadarrFolderCheck(this IServiceCollection services)
    {
        services.AddSingleton<RadarrFolderCheckHealth>();
        services.AddTransient<RadarrFolderChecker>();
        services.AddTransient<RadarrFolderCheckRequeuer>();

        return services;
    }
}
