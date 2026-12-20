using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

namespace Ruvarr.IntegrationTests.Migrations;

public sealed class AddMovieYearAndClearMovieMatchesTests : IAsyncLifetime
{
    private const string PreviousMigration = "20261220183154_AddProgramIsMovieCandidate";
    private const string Migration = "20261220184825_AddMovieYearAndClearMovieMatches";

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

    private async Task InsertMovieAsync(int id)
    {
        await using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "INSERT INTO movies (id, tmdb_id, name) VALUES ($id, $id + 1000, 'Movie');";
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task InsertProgramAsync(int id, int? movieId)
    {
        await using SqliteCommand command = _connection.CreateCommand();
        command.CommandText =
            "INSERT INTO programs (id, ruv_id, channel, name, created, has_multiple_episodes, is_movie_candidate, " +
            "lookup_count, is_monitored, has_missing_episodes, match_recheck_requested, matched, next_lookup, movie_id) " +
            "VALUES ($id, $id, 'ruv', 'Program', '2026-01-01', 0, 1, 3, 0, 0, 0, '2026-01-02', '2026-02-01', $movieId);";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$movieId", movieId is null ? DBNull.Value : movieId.Value);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<object?> ScalarAsync(SqliteCommand command)
    {
        await using (command)
        {
            return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        }
    }

    private async Task<object?> MovieMatchClearedAsync(int programId)
    {
        SqliteCommand command = _connection.CreateCommand();
        command.CommandText =
            "SELECT movie_id IS NULL AND matched IS NULL AND next_lookup IS NULL AND lookup_count = 0 FROM programs WHERE id = $id;";
        command.Parameters.AddWithValue("$id", programId);
        return await ScalarAsync(command);
    }

    private async Task<object?> LookupCountAsync(int programId)
    {
        SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT lookup_count FROM programs WHERE id = $id;";
        command.Parameters.AddWithValue("$id", programId);
        return await ScalarAsync(command);
    }

    private async Task<object?> MovieCountAsync()
    {
        SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM movies;";
        return await ScalarAsync(command);
    }

    private async Task<object?> YearColumnCountAsync()
    {
        SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('movies') WHERE name = 'year';";
        return await ScalarAsync(command);
    }

    private async Task MigrateAsync() =>
        await _dbContext.GetService<IMigrator>().MigrateAsync(Migration, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Up_ClearsTheMovieMatchAndLookupStateOfMatchedPrograms()
    {
        // Arrange
        await InsertMovieAsync(1);
        await InsertProgramAsync(10, movieId: 1);

        // Act
        await MigrateAsync();

        // Assert
        (await MovieMatchClearedAsync(10)).ShouldBe(1L);
    }

    [Fact]
    public async Task Up_KeepsTheLookupStateOfProgramsWithoutAMovie()
    {
        // Arrange
        await InsertProgramAsync(11, movieId: null);

        // Act
        await MigrateAsync();

        // Assert
        (await LookupCountAsync(11)).ShouldBe(3L);
    }

    [Fact]
    public async Task Up_DeletesMoviesNoProgramReferences()
    {
        // Arrange
        await InsertMovieAsync(1);
        await InsertMovieAsync(2);
        await InsertProgramAsync(10, movieId: 1);

        // Act
        await MigrateAsync();

        // Assert
        (await MovieCountAsync()).ShouldBe(0L);
    }

    [Fact]
    public async Task Down_DropsTheYearColumn()
    {
        // Arrange
        await MigrateAsync();

        // Act
        await _dbContext.GetService<IMigrator>().MigrateAsync(PreviousMigration, TestContext.Current.CancellationToken);

        // Assert
        (await YearColumnCountAsync()).ShouldBe(0L);
    }
}
