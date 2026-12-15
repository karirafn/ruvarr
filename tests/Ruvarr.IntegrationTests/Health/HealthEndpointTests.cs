using System.Net;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Ruvarr.Settings;

using Shouldly;

namespace Ruvarr.IntegrationTests.Health;

public sealed class HealthEndpointTests(IntegrationTestFactory factory) : IClassFixture<IntegrationTestFactory>, IDisposable
{
    private const string Path = "/health";

    private readonly string _downloadsRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{Guid.NewGuid()}-downloads");
    private readonly string _settingsPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{Guid.NewGuid()}-settings.json");

    [Fact]
    public async Task ReturnsHealthy_WhenDatabaseOpensAndDownloadsRootExists()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_downloadsRoot);
        await using WebApplicationFactory<Program> app = WithDownloadsRoot(_downloadsRoot);
        using HttpClient client = app.CreateClient();

        // Act
        using HttpResponseMessage response = await client.GetAsync(Path, cancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(cancellationToken)).ShouldBe("Healthy");
    }

    [Fact]
    public async Task ReturnsUnhealthy_WhenDownloadsRootIsMissing()
    {
        // Arrange: startup creates the downloads root, so it is removed once the app runs,
        // as when the downloads share is unmounted.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> app = WithDownloadsRoot(_downloadsRoot);
        using HttpClient client = app.CreateClient();
        Directory.Delete(_downloadsRoot, recursive: true);

        // Act
        using HttpResponseMessage response = await client.GetAsync(Path, cancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadAsStringAsync(cancellationToken)).ShouldBe("Unhealthy");
    }

    public void Dispose()
    {
        if (Directory.Exists(_downloadsRoot))
        {
            Directory.Delete(_downloadsRoot, recursive: true);
        }

        if (File.Exists(_settingsPath))
        {
            File.Delete(_settingsPath);
        }
    }

    private WebApplicationFactory<Program> WithDownloadsRoot(string downloadsRoot) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<SettingsStore>();
            services.RemoveAll<ISettingsStore>();
            services.AddSingleton<SettingsStore>(_ => new SettingsStore(_settingsPath, downloadsRoot));
            services.AddSingleton<ISettingsStore>(sp => sp.GetRequiredService<SettingsStore>());
        }));
}
