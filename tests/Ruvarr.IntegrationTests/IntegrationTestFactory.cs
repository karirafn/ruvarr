
using System.Text.Json;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

using NSubstitute;

using Quartz;

using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Settings;

namespace Ruvarr.IntegrationTests;

public sealed class IntegrationTestFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");
    private readonly string _settingsPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}-settings.json");
    private readonly string _downloadsRoot = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}-downloads");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IHostedService>();

            ServiceDescriptor? descriptor = services.SingleOrDefault(
                d => d.ServiceType == typeof(DbContextOptions<RuvarrDbContext>));

            if (descriptor is not null)
            {
                services.Remove(descriptor);
            }

            // Disable connection pooling so that EnsureDeletedAsync's implicit
            // SqliteConnection.ClearAllPools() call cannot dispose connections held
            // by other test classes running in parallel on their own databases.
            SqliteConnectionStringBuilder connectionString = new()
            {
                DataSource = _dbPath,
                Pooling = false,
            };

            services.AddDbContext<RuvarrDbContext>(options =>
                options.UseSqlite(connectionString.ToString())
                       .UseSnakeCaseNamingConvention());

            services.RemoveAll<SettingsStore>();
            services.RemoveAll<ISettingsStore>();

            string settingsJson = JsonSerializer.Serialize(new
            {
                EpisodeDownloadDirectory = "episodes",
                MovieDownloadDirectory = "movies",
            }, SerializerOptions);
            File.WriteAllText(_settingsPath, settingsJson);

            services.AddSingleton<SettingsStore>(_ => new SettingsStore(_settingsPath, _downloadsRoot));
            services.AddSingleton<ISettingsStore>(sp => sp.GetRequiredService<SettingsStore>());

            services.RemoveAll<ISchedulerFactory>();
            IScheduler scheduler = Substitute.For<IScheduler>();
#pragma warning disable CA2012 // NSubstitute's Returns() setup records the call — the ValueTask is not consumed by the caller
            scheduler.QueryTriggers(Arg.Any<TriggerQuery>(), Arg.Any<CancellationToken>())
                .Returns(callInfo => new ValueTask<PagedResult<TriggerHeader>>(
                    new PagedResult<TriggerHeader>([], false, null)));
#pragma warning restore CA2012
            ISchedulerFactory schedulerFactory = Substitute.For<ISchedulerFactory>();
            schedulerFactory.GetScheduler(Arg.Any<CancellationToken>())
                .Returns(scheduler);
            services.AddSingleton(schedulerFactory);
        });
    }

    public async ValueTask InitializeAsync()
    {
        using IServiceScope scope = Services.CreateScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        await dbContext.Database.EnsureDeletedAsync();
        await dbContext.Database.MigrateAsync();
    }

    /// <summary>
    /// A host whose Sonarr client sends through <paramref name="handler"/> instead of the network,
    /// keeping SonarrDelegatingHandler and the resilience pipeline in front of it.
    /// </summary>
    public WebApplicationFactory<Program> WithSonarrHandler(
        HttpMessageHandler handler,
        Action<IServiceCollection>? configureServices = null) =>
        WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient<SonarrClient>().ConfigurePrimaryHttpMessageHandler(() => handler);
            configureServices?.Invoke(services);
        }));

    public async Task ResetSettingsAsync(CancellationToken cancellationToken = default)
    {
        await using AsyncServiceScope scope = Services.CreateAsyncScope();
        ISettingsStore store = scope.ServiceProvider.GetRequiredService<ISettingsStore>();
        await store.SaveAsync(store.Current with { IgnoredChannels = [], IgnoredPrograms = [] }, cancellationToken);
    }

    public new async Task DisposeAsync()
    {
        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }

        if (File.Exists(_settingsPath))
        {
            File.Delete(_settingsPath);
        }

        if (Directory.Exists(_downloadsRoot))
        {
            Directory.Delete(_downloadsRoot, recursive: true);
        }

        await base.DisposeAsync();
    }
}