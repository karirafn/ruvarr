using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Ruvarr;
using Ruvarr.Components;
using Ruvarr.Health;
using Ruvarr.Infrastructure.Tvdb;
using Ruvarr.LibraryCheck;
using Ruvarr.RadarrWebhook;
using Ruvarr.Settings;
using Ruvarr.SonarrWebhook;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddRuvarr(
    builder.Configuration.GetConnectionString("Default")
        ?? throw new ArgumentException("Connection string not found"),
    Path.Combine("data", "settings.json"));

if (builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Tvdb:UseFake"))
{
    builder.Services.Replace(ServiceDescriptor.Transient<ITvdbClient, FakeTvdbClient>());
}

WebApplication app = builder.Build();

string? connectionString = builder.Configuration.GetConnectionString("Default");
if (connectionString is not null)
{
    string dataSource = new SqliteConnectionStringBuilder(connectionString).DataSource;
    string? dir = Path.GetDirectoryName(dataSource);
    if (!string.IsNullOrEmpty(dir))
        Directory.CreateDirectory(dir);
}

using (IServiceScope scope = app.Services.CreateScope())
{
    await ActivatorUtilities.CreateInstance<DatabaseMigrator>(scope.ServiceProvider).MigrateAsync(CancellationToken.None);
}

DownloadDirectories.EnsureCreated(app.Services.GetRequiredService<ISettingsStore>().Current, app.Logger);

app.MapStaticAssets();
app.UseAntiforgery();
app.MapSonarrWebhook();
app.MapRadarrWebhook();
app.MapHealth();
app.MapLibraryCheckFrames();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

await app.RunAsync();
