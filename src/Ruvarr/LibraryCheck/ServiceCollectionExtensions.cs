namespace Ruvarr.LibraryCheck;

internal static class ServiceCollectionExtensions
{
    internal static IServiceCollection AddLibraryCheck(this IServiceCollection services)
    {
        services.AddSingleton(sp => new LibraryCheckFrames(
            LibraryCheckFrames.DefaultDirectory, sp.GetRequiredService<ILogger<LibraryCheckFrames>>()));
        services.AddSingleton<LibraryCheckService>();
        services.AddHostedService(sp => sp.GetRequiredService<LibraryCheckService>());
        services.AddScoped<LibraryChecker>();
        services.AddScoped<LibraryReplacer>();

        return services;
    }
}
