using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

namespace Ruvarr.IntegrationTests.Migrations;

public sealed class AddMovieRadarrStatusTests : IAsyncLifetime
{
    private const string PreviousMigration = "20261220184825_AddMovieYearAndClearMovieMatches";
    private const string Migration = "20261220190619_AddMovieRadarrStatus";

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _services = new ServiceCollection().BuildServiceProvider();
    private RuvarrDbContext _dbContext = null!;

    public async ValueTask InitializeAsync()
    {
        await _connection.OpenAsync();
        DbContextOptions<RuvarrDbContext> options = new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseSqlite(_connection)
            .UseSnakeCaseNamingConvention()
            .Options;
        _dbContext = new RuvarrDbContext(options, _services);
        await _dbContext.GetService<IMigrator>().MigrateAsync(PreviousMigration, TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static async Task<object?> ScalarAsync(SqliteCommand command)
    {
        await using (command)
        {
            return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        }
    }

    private async Task InsertMovieAsync()
    {
        SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "INSERT INTO movies (id, tmdb_id, name, year) VALUES (1, 771, 'Home Alone', 1990);";
        await ScalarAsync(command);
    }

    private async Task<object?> RadarrStatusAsync()
    {
        SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT radarr_status FROM movies WHERE id = 1;";
        return await ScalarAsync(command);
    }

    private async Task<object?> RadarrStatusColumnCountAsync()
    {
        SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('movies') WHERE name = 'radarr_status';";
        return await ScalarAsync(command);
    }

    private async Task MigrateAsync(string target) =>
        await _dbContext.GetService<IMigrator>().MigrateAsync(target, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Up_SetsExistingMoviesToNotTracked()
    {
        // Arrange
        await InsertMovieAsync();

        // Act
        await MigrateAsync(Migration);

        // Assert
        (await RadarrStatusAsync()).ShouldBe("NotTracked");
    }

    [Fact]
    public async Task Down_DropsTheRadarrStatusColumn()
    {
        // Arrange
        await MigrateAsync(Migration);

        // Act
        await MigrateAsync(PreviousMigration);

        // Assert
        (await RadarrStatusColumnCountAsync()).ShouldBe(0L);
    }
}