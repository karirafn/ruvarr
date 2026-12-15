using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

using Ruvarr.Health;

using Shouldly;

namespace Ruvarr.UnitTests.Health;

public sealed class DatabaseHealthCheckTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");
    private readonly ServiceProvider _serviceProvider = new ServiceCollection().BuildServiceProvider();

    [Fact]
    public async Task ReportsHealthy_WhenDatabaseOpens()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using RuvarrDbContext dbContext = CreateDbContext();
        await dbContext.Database.EnsureCreatedAsync(cancellationToken);
        DatabaseHealthCheck check = new(dbContext);

        // Act
        HealthCheckResult result = await check.CheckHealthAsync(new HealthCheckContext(), cancellationToken);

        // Assert
        result.Status.ShouldBe(HealthStatus.Healthy);
    }

    [Fact]
    public async Task ReportsUnhealthy_WhenDatabaseCannotConnect()
    {
        // Arrange: the database file was never created, so CanConnectAsync returns false.
        await using RuvarrDbContext dbContext = CreateDbContext();
        DatabaseHealthCheck check = new(dbContext);

        // Act
        HealthCheckResult result = await check.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        // Assert
        result.Status.ShouldBe(HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task ReportsUnhealthy_WithoutException_WhenCanConnectThrows()
    {
        // Arrange: a disposed context throws ObjectDisposedException from CanConnectAsync.
        RuvarrDbContext dbContext = CreateDbContext();
        await dbContext.DisposeAsync();
        DatabaseHealthCheck check = new(dbContext);

        // Act
        HealthCheckResult result = await check.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        // Assert
        result.Status.ShouldBe(HealthStatus.Unhealthy);
        result.Exception.ShouldBeNull();
    }

    public void Dispose()
    {
        _serviceProvider.Dispose();
        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }

    private RuvarrDbContext CreateDbContext()
    {
        DbContextOptions<RuvarrDbContext> options = new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseSqlite($"Data Source={_dbPath};Pooling=False")
            .UseSnakeCaseNamingConvention()
            .Options;

        return new RuvarrDbContext(options, _serviceProvider);
    }
}
