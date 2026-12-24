using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

namespace Ruvarr.IntegrationTests.Migrations;

public sealed class AddImportedEpisodesTests : IAsyncLifetime
{
    private const string PreviousMigration = "20261224041312_AddSonarrTitleSlugAndMovieIsInRadarr";
    private const string Migration = "20261224164521_AddImportedEpisodes";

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

    private async Task InsertQueueItemAsync(int id, int episodeId, string created, string status)
    {
        await using SqliteCommand command = _connection.CreateCommand();
        command.CommandText =
            "INSERT INTO download_queue (id, episode_id, created, status, retry_count, failure_kind) " +
            "VALUES ($id, $episodeId, $created, $status, 0, 'Unclassified');";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$episodeId", episodeId);
        command.Parameters.AddWithValue("$created", created);
        command.Parameters.AddWithValue("$status", status);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task InsertLinkAsync(int id, int episodeId, int tvdbId, int season, int number)
    {
        await using SqliteCommand command = _connection.CreateCommand();
        command.CommandText =
            "INSERT INTO tvdb_episodes (id, episode_id, tvdb_id, season_number, episode_number, sonarr_status, has_isl_translation) " +
            "VALUES ($id, $episodeId, $tvdbId, $season, $number, 'Downloaded', 0);";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$episodeId", episodeId);
        command.Parameters.AddWithValue("$tvdbId", tvdbId);
        command.Parameters.AddWithValue("$season", season);
        command.Parameters.AddWithValue("$number", number);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task<List<(int DownloadQueueId, int TvdbId, int Season, int Number)>> ImportedEpisodesAsync()
    {
        await using SqliteCommand command = _connection.CreateCommand();
        command.CommandText =
            "SELECT download_queue_id, tvdb_id, season_number, episode_number FROM imported_episodes " +
            "ORDER BY download_queue_id, tvdb_id;";
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        List<(int, int, int, int)> rows = [];
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.Add((reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3)));
        }

        return rows;
    }

    private Task MigrateAsync() =>
        _dbContext.GetService<IMigrator>().MigrateAsync(Migration, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Up_RecordsTheLinksOnlyForTheNewestCompleteItemOfAnEpisode()
    {
        // Arrange
        await InsertLinkAsync(id: 1, episodeId: 1, tvdbId: 5001, season: 1, number: 1);
        await InsertQueueItemAsync(id: 10, episodeId: 1, created: "2026-01-02 00:00:00", status: "Complete");
        await InsertQueueItemAsync(id: 11, episodeId: 1, created: "2026-01-01 00:00:00", status: "Complete");

        // Act
        await MigrateAsync();

        // Assert
        (await ImportedEpisodesAsync()).ShouldBe([(10, 5001, 1, 1)]);
    }

    [Fact]
    public async Task Up_WhenCompleteItemsWereCreatedAtTheSameTime_RecordsTheLinksForTheGreatestId()
    {
        // Arrange
        await InsertLinkAsync(id: 1, episodeId: 1, tvdbId: 5001, season: 1, number: 1);
        await InsertQueueItemAsync(id: 11, episodeId: 1, created: "2026-01-01 00:00:00", status: "Complete");
        await InsertQueueItemAsync(id: 10, episodeId: 1, created: "2026-01-01 00:00:00", status: "Complete");

        // Act
        await MigrateAsync();

        // Assert
        (await ImportedEpisodesAsync()).ShouldBe([(11, 5001, 1, 1)]);
    }

    [Fact]
    public async Task Up_RecordsOneRowPerLinkOfAnEpisodeWithTwoLinks()
    {
        // Arrange
        await InsertLinkAsync(id: 1, episodeId: 2, tvdbId: 6001, season: 2, number: 3);
        await InsertLinkAsync(id: 2, episodeId: 2, tvdbId: 6002, season: 0, number: 4);
        await InsertQueueItemAsync(id: 20, episodeId: 2, created: "2026-01-01 00:00:00", status: "Complete");

        // Act
        await MigrateAsync();

        // Assert
        (await ImportedEpisodesAsync()).ShouldBe([(20, 6001, 2, 3), (20, 6002, 0, 4)]);
    }

    [Fact]
    public async Task Up_RecordsNothingForAnEpisodeWithOnlyAFailedItem()
    {
        // Arrange
        await InsertLinkAsync(id: 1, episodeId: 3, tvdbId: 7001, season: 1, number: 1);
        await InsertQueueItemAsync(id: 30, episodeId: 3, created: "2026-01-01 00:00:00", status: "Failed");

        // Act
        await MigrateAsync();

        // Assert
        (await ImportedEpisodesAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Up_RecordsTheLinksForACompleteItemEvenWhenANewerItemFailed()
    {
        // Arrange
        await InsertLinkAsync(id: 1, episodeId: 5, tvdbId: 9001, season: 1, number: 1);
        await InsertQueueItemAsync(id: 50, episodeId: 5, created: "2026-01-01 00:00:00", status: "Complete");
        await InsertQueueItemAsync(id: 51, episodeId: 5, created: "2026-01-02 00:00:00", status: "Failed");

        // Act
        await MigrateAsync();

        // Assert
        (await ImportedEpisodesAsync()).ShouldBe([(50, 9001, 1, 1)]);
    }

    [Fact]
    public async Task Up_RecordsNothingForAnEpisodeWithoutLinks()
    {
        // Arrange
        await InsertQueueItemAsync(id: 40, episodeId: 4, created: "2026-01-01 00:00:00", status: "Complete");

        // Act
        await MigrateAsync();

        // Assert
        (await ImportedEpisodesAsync()).ShouldBeEmpty();
    }
}
