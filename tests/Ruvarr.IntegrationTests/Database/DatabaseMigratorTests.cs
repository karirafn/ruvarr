using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Ruvarr.Testing.Logging;
using Ruvarr.Testing.Time;

using Shouldly;

namespace Ruvarr.IntegrationTests.Database;

public sealed class DatabaseMigratorTests : IAsyncLifetime
{
    private const string FirstMigration = "20260311152014_InitialCreate";
    private const string ExpectedBackupName = "ruvarr-" + FirstMigration + "-20261223143005.db";

    private static readonly DateTimeOffset Now = new(2026, 12, 23, 14, 30, 5, TimeSpan.Zero);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ruvarr-migrator-" + Guid.NewGuid().ToString("N"));
    private readonly ServiceProvider _services = new ServiceCollection().BuildServiceProvider();
    private readonly RecordingLogger<DatabaseMigrator> _logger = new();

    private string DatabasePath => Path.Combine(_directory, "ruvarr.db");

    private string BackupsDirectory => Path.Combine(_directory, "backups");

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_directory);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    private RuvarrDbContext CreateDbContext(string connectionString) =>
        new(new DbContextOptionsBuilder<RuvarrDbContext>()
                .UseSqlite(connectionString)
                .UseSnakeCaseNamingConvention()
                .Options,
            _services);

    private RuvarrDbContext CreateDbContext() => CreateDbContext($"Data Source={DatabasePath}");

    private Task RunMigratorAsync() => RunMigratorAsync(Now);

    private async Task RunMigratorAsync(DateTimeOffset now)
    {
        await using RuvarrDbContext dbContext = CreateDbContext();
        await new DatabaseMigrator(dbContext, new FixedTimeProvider(now), _logger)
            .MigrateAsync(TestContext.Current.CancellationToken);
    }

    private async Task CreateDatabaseAtFirstMigrationAsync()
    {
        await using RuvarrDbContext dbContext = CreateDbContext();
        await dbContext.GetService<IMigrator>().MigrateAsync(FirstMigration, TestContext.Current.CancellationToken);
        await dbContext.Database.ExecuteSqlRawAsync(
            "INSERT INTO movies (tmdb_id, name) VALUES (603, 'Hrútar');",
            TestContext.Current.CancellationToken);
    }

    private async Task<List<string>> AppliedMigrationsAsync(string path)
    {
        await using RuvarrDbContext dbContext = CreateDbContext($"Data Source={path}");
        return [.. await dbContext.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken)];
    }

    private static async Task<List<string>> MovieNamesAsync(string path)
    {
        await using SqliteConnection connection = new($"Data Source={path};Mode=ReadOnly");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM movies;";
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        List<string> names = [];
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            names.Add(reader.GetString(0));
        return names;
    }

    private async Task<SqliteConnection> OpenWritableAsync()
    {
        SqliteConnection connection = new($"Data Source={DatabasePath};Pooling=False");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        return connection;
    }

    private async Task MarkAttemptUnfinishedAsync()
    {
        await using SqliteConnection connection = await OpenWritableAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version = 1;";
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<long> UserVersionAsync(string path)
    {
        await using SqliteConnection connection = new($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    // AddImportedEpisodes creates imported_episodes, so a table of that name makes it fail.
    private async Task CreateCauseOfFailingMigrationAsync()
    {
        await using SqliteConnection connection = await OpenWritableAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE imported_episodes (id INTEGER);";
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task RemoveCauseOfFailingMigrationAsync()
    {
        await using SqliteConnection connection = await OpenWritableAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "DROP TABLE imported_episodes;";
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task RunFailingMigratorAsync(DateTimeOffset now) =>
        await Should.ThrowAsync<SqliteException>(() => RunMigratorAsync(now));

    private Dictionary<string, DateTime> BackupWriteTimes() =>
        Directory.EnumerateFileSystemEntries(BackupsDirectory)
            .ToDictionary(path => Path.GetFileName(path), File.GetLastWriteTimeUtc);

    private string[] BackupFileNames() =>
        [.. Directory.EnumerateFileSystemEntries(BackupsDirectory).Select(Path.GetFileName).Order(StringComparer.Ordinal)!];

    private void CreateBackupsEntry(string name, string content = "x")
    {
        Directory.CreateDirectory(BackupsDirectory);
        File.WriteAllText(Path.Combine(BackupsDirectory, name), content);
    }

    [Fact]
    public async Task PendingMigration_WritesBackupNamedAfterLastAppliedMigrationAndUtcTime()
    {
        await CreateDatabaseAtFirstMigrationAsync();

        await RunMigratorAsync();

        BackupFileNames().ShouldBe([ExpectedBackupName]);
    }

    [Fact]
    public async Task PendingMigration_BackupHoldsRowsAndMigrationHistoryFromBeforeTheMigration()
    {
        await CreateDatabaseAtFirstMigrationAsync();

        await RunMigratorAsync();

        string backup = Path.Combine(BackupsDirectory, ExpectedBackupName);
        (await MovieNamesAsync(backup)).ShouldBe(["Hrútar"]);
        (await AppliedMigrationsAsync(backup)).ShouldBe([FirstMigration]);
    }

    [Fact]
    public async Task PendingMigration_AppliesTheMigrationAfterTheBackup()
    {
        await CreateDatabaseAtFirstMigrationAsync();

        await RunMigratorAsync();

        await using RuvarrDbContext dbContext = CreateDbContext();
        (await dbContext.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
    }

    [Fact]
    public async Task NewDatabase_WritesNoBackupAndCreatesTheDatabase()
    {
        await RunMigratorAsync();

        Directory.Exists(BackupsDirectory).ShouldBeFalse();
        (await AppliedMigrationsAsync(DatabasePath)).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task NoPendingMigrations_WritesNoBackup()
    {
        await using (RuvarrDbContext dbContext = CreateDbContext())
            await dbContext.Database.MigrateAsync(TestContext.Current.CancellationToken);

        await RunMigratorAsync();

        Directory.Exists(BackupsDirectory).ShouldBeFalse();
    }

    [Fact]
    public async Task InMemoryDataSource_WritesNoBackupAndAppliesMigrations()
    {
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using RuvarrDbContext dbContext = new(
            new DbContextOptionsBuilder<RuvarrDbContext>().UseSqlite(connection).UseSnakeCaseNamingConvention().Options,
            _services);
        await dbContext.GetService<IMigrator>().MigrateAsync(FirstMigration, TestContext.Current.CancellationToken);

        await new DatabaseMigrator(dbContext, new FixedTimeProvider(Now), _logger)
            .MigrateAsync(TestContext.Current.CancellationToken);

        (await dbContext.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
        Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "backups")).ShouldBeFalse();
    }

    [Fact]
    public async Task LeftoverTemporaryFileFromEarlierAttempt_DoesNotFailTheBackup()
    {
        await CreateDatabaseAtFirstMigrationAsync();
        CreateBackupsEntry(ExpectedBackupName + ".tmp", "partial copy");

        await RunMigratorAsync();

        BackupFileNames().ShouldBe([ExpectedBackupName]);
        (await MovieNamesAsync(Path.Combine(BackupsDirectory, ExpectedBackupName))).ShouldBe(["Hrútar"]);
    }

    [Fact]
    public async Task CompletedBackup_KeepsOnlyNewestThreeBackupsOfThisDatabase()
    {
        await CreateDatabaseAtFirstMigrationAsync();
        CreateBackupsEntry("ruvarr-20250101000000_A-20250102000000.db");
        CreateBackupsEntry("ruvarr-20250201000000_B-20250202000000.db");
        CreateBackupsEntry("ruvarr-20250301000000_C-20250302000000.db");

        await RunMigratorAsync();

        BackupFileNames().ShouldBe(
        [
            "ruvarr-20250201000000_B-20250202000000.db",
            "ruvarr-20250301000000_C-20250302000000.db",
            ExpectedBackupName,
        ]);
    }

    [Fact]
    public async Task CompletedBackup_LeavesOtherFilesInTheFolderAlone()
    {
        await CreateDatabaseAtFirstMigrationAsync();
        CreateBackupsEntry("ruvarr-20250101000000_A-20250102000000.db.tmp");
        CreateBackupsEntry("other-20250101000000_A-20250102000000.db");
        CreateBackupsEntry("notes.txt");
        CreateBackupsEntry("ruvarr-20250201000000_B-20250202000000.db");
        CreateBackupsEntry("ruvarr-20250301000000_C-20250302000000.db");
        CreateBackupsEntry("ruvarr-20250401000000_D-20250402000000.db");

        await RunMigratorAsync();

        BackupFileNames().ShouldBe(
        [
            "notes.txt",
            "other-20250101000000_A-20250102000000.db",
            "ruvarr-20250101000000_A-20250102000000.db.tmp",
            "ruvarr-20250301000000_C-20250302000000.db",
            "ruvarr-20250401000000_D-20250402000000.db",
            ExpectedBackupName,
        ]);
    }

    [Fact]
    public async Task BackupFails_LogsErrorRethrowsAndAppliesNoMigration()
    {
        await CreateDatabaseAtFirstMigrationAsync();
        await File.WriteAllTextAsync(BackupsDirectory, "a file where the backups folder belongs", TestContext.Current.CancellationToken);

        await Should.ThrowAsync<IOException>(RunMigratorAsync);

        _logger.Entries.ShouldContain(entry => entry.Level == LogLevel.Error);
        (await AppliedMigrationsAsync(DatabasePath)).ShouldBe([FirstMigration]);
    }

    [Fact]
    public async Task OldBackupCannotBeDeleted_LogsWarningAndAppliesTheMigration()
    {
        await CreateDatabaseAtFirstMigrationAsync();
        string undeletable = Path.Combine(BackupsDirectory, "ruvarr-20250101000000_A-20250102000000.db");
        Directory.CreateDirectory(undeletable);
        await File.WriteAllTextAsync(Path.Combine(undeletable, "keep"), "x", TestContext.Current.CancellationToken);
        CreateBackupsEntry("ruvarr-20250201000000_B-20250202000000.db");
        CreateBackupsEntry("ruvarr-20250301000000_C-20250302000000.db");

        await RunMigratorAsync();

        _logger.Entries.ShouldContain(entry => entry.Level == LogLevel.Warning);
        Directory.Exists(undeletable).ShouldBeTrue();
        await using RuvarrDbContext dbContext = CreateDbContext();
        (await dbContext.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
    }

    [Fact]
    public async Task FailingMigrationRetried_KeepsOnlyTheBackupFromBeforeTheFirstAttempt()
    {
        await CreateDatabaseAtFirstMigrationAsync();
        await CreateCauseOfFailingMigrationAsync();

        for (int attempt = 0; attempt < 5; attempt++)
            await RunFailingMigratorAsync(Now.AddHours(attempt));

        BackupFileNames().ShouldBe([ExpectedBackupName]);
        string backup = Path.Combine(BackupsDirectory, ExpectedBackupName);
        (await MovieNamesAsync(backup)).ShouldBe(["Hrútar"]);
        (await AppliedMigrationsAsync(backup)).ShouldBe([FirstMigration]);
    }

    [Fact]
    public async Task FailingMigrationRetried_WritesAndDeletesNoBackup()
    {
        await CreateDatabaseAtFirstMigrationAsync();
        await CreateCauseOfFailingMigrationAsync();
        CreateBackupsEntry("ruvarr-20250101000000_A-20250102000000.db");
        CreateBackupsEntry("ruvarr-20250201000000_B-20250202000000.db");
        CreateBackupsEntry("ruvarr-20250301000000_C-20250302000000.db");
        await RunFailingMigratorAsync(Now);
        Dictionary<string, DateTime> afterFirstAttempt = BackupWriteTimes();

        await RunFailingMigratorAsync(Now.AddHours(1));

        BackupWriteTimes().ShouldBe(afterFirstAttempt);
    }

    [Fact]
    public async Task FailingMigrationRetried_LogsThePathOfTheKeptBackup()
    {
        await CreateDatabaseAtFirstMigrationAsync();
        await CreateCauseOfFailingMigrationAsync();
        await RunFailingMigratorAsync(Now);
        _logger.Entries.Clear();

        await RunFailingMigratorAsync(Now.AddHours(1));

        _logger.Entries.ShouldContain(entry => entry.Level == LogLevel.Information
            && entry.Message.Contains(Path.Combine(BackupsDirectory, ExpectedBackupName), StringComparison.Ordinal));
    }

    [Fact]
    public async Task CauseOfFailedMigrationRemoved_AppliesMigrationsWithoutSecondBackupAndClearsTheMark()
    {
        await CreateDatabaseAtFirstMigrationAsync();
        await CreateCauseOfFailingMigrationAsync();
        await RunFailingMigratorAsync(Now);
        SqliteConnection.ClearAllPools();
        await RemoveCauseOfFailingMigrationAsync();

        await RunMigratorAsync(Now.AddHours(1));

        BackupFileNames().ShouldBe([ExpectedBackupName]);
        (await UserVersionAsync(DatabasePath)).ShouldBe(0L);
        await using RuvarrDbContext dbContext = CreateDbContext();
        (await dbContext.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
    }

    [Fact]
    public async Task DatabaseReplacedAfterFailedMigration_WritesNewBackupOfTheReplacement()
    {
        await CreateDatabaseAtFirstMigrationAsync();
        await CreateCauseOfFailingMigrationAsync();
        await RunFailingMigratorAsync(Now);
        SqliteConnection.ClearAllPools();
        File.Delete(DatabasePath + "-wal");
        File.Delete(DatabasePath + "-shm");
        File.Copy(Path.Combine(BackupsDirectory, ExpectedBackupName), DatabasePath, overwrite: true);

        await RunFailingMigratorAsync(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero));

        BackupFileNames().ShouldBe([ExpectedBackupName, "ruvarr-" + FirstMigration + "-20261224090000.db"]);
    }

    [Fact]
    public async Task MarkSetAndNoPendingMigrations_ClearsTheMarkAndWritesNoBackup()
    {
        await using (RuvarrDbContext dbContext = CreateDbContext())
            await dbContext.Database.MigrateAsync(TestContext.Current.CancellationToken);
        SqliteConnection.ClearAllPools();
        await MarkAttemptUnfinishedAsync();

        await RunMigratorAsync();

        (await UserVersionAsync(DatabasePath)).ShouldBe(0L);
        Directory.Exists(BackupsDirectory).ShouldBeFalse();
    }

    [Fact]
    public async Task MarkSetButNoBackupOfThisDatabase_WritesBackup()
    {
        await CreateDatabaseAtFirstMigrationAsync();
        SqliteConnection.ClearAllPools();
        await MarkAttemptUnfinishedAsync();
        CreateBackupsEntry("ruvarr-20250101000000_A-20250102000000.db.tmp");
        CreateBackupsEntry("other-20250101000000_A-20250102000000.db");

        await RunMigratorAsync();

        BackupFileNames().ShouldContain(ExpectedBackupName);
        (await MovieNamesAsync(Path.Combine(BackupsDirectory, ExpectedBackupName))).ShouldBe(["Hrútar"]);
    }
}
