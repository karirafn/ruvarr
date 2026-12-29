using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

namespace Ruvarr.IntegrationTests.Migrations;

public sealed class AddEpisodeIsLeftUnmatchedTests : IAsyncLifetime
{
    private const string PreviousMigration = "20261226150000_AddDownloadImportUntrimmed";
    private const string Migration = "20261229054711_AddEpisodeIsLeftUnmatched";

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
        await DisableForeignKeysAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private async Task DisableForeignKeysAsync()
    {
        await using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys = OFF;";
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task InsertEpisodeAsync(int id)
    {
        await using SqliteCommand command = _connection.CreateCommand();
        command.CommandText =
            "INSERT INTO episodes (id, ruv_id, uri, title, description, first_run, created, lookup_count, duration_seconds, program_id) " +
            "VALUES ($id, 'ep0001', 'http://ruv.is/a.m3u8', 'Title', '', '2026-01-01', '2026-01-01', 0, 1800, 1);";
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task<object?> StoredIsLeftUnmatchedAsync(int id)
    {
        await using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT is_left_unmatched FROM episodes WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Up_SetsExistingEpisodesToNotLeftUnmatched()
    {
        await InsertEpisodeAsync(1);

        await _dbContext.GetService<IMigrator>().MigrateAsync(Migration, TestContext.Current.CancellationToken);

        (await StoredIsLeftUnmatchedAsync(1)).ShouldBe(0L);
    }
}
