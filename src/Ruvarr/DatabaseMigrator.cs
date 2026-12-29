using System.Globalization;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ruvarr;

/// <summary>
/// Applies pending migrations at startup, first writing a backup of an existing database so a faulty
/// migration cannot damage the only copy of the data. Retries after a failed migration keep the backup from
/// before the first attempt instead of writing more backups of a possibly damaged database.
/// </summary>
internal sealed class DatabaseMigrator(RuvarrDbContext dbContext, TimeProvider timeProvider, ILogger<DatabaseMigrator> logger)
{
    private const int BackupsKept = 3;
    private const string BackupExtension = ".db";
    private const string TemporaryExtension = ".tmp";

    // PRAGMA user_version 1 marks a migration attempt that started after a backup was written and has not
    // yet finished. A failed migration can leave the database partly migrated, so while the mark is set a
    // retry keeps the earlier backup: writing another would copy a possibly damaged database, and rotation
    // would eventually delete the good backup. The mark lives in the database file, not in a file beside it, so a restored backup
    // or any other replacement copy carries its own state: backups are taken before the mark is set, so
    // they hold 0 and restoring one starts a new attempt with its own backup. SQLite itself never uses
    // user_version (https://www.sqlite.org/pragma.html#pragma_user_version); other values are not the mark.
    private const long UnfinishedAttemptMark = 1;

    public async Task MigrateAsync(CancellationToken cancellationToken)
    {
        await BackUpBeforeMigratingAsync(cancellationToken);
        await dbContext.Database.MigrateAsync(cancellationToken);
        await ClearUnfinishedAttemptMarkAsync(cancellationToken);
    }

    private async Task BackUpBeforeMigratingAsync(CancellationToken cancellationToken)
    {
        // Read from the context's own connection, not configuration, so a replaced database is the one backed up.
        SqliteConnectionStringBuilder connection = new(dbContext.Database.GetConnectionString());
        if (IsInMemory(connection))
            return;

        List<string> applied = [.. await dbContext.Database.GetAppliedMigrationsAsync(cancellationToken)];
        if (applied.Count == 0)
            return;

        if (!(await dbContext.Database.GetPendingMigrationsAsync(cancellationToken)).Any())
            return;

        string databasePath = Path.GetFullPath(connection.DataSource);
        string lastApplied = applied.Order(StringComparer.Ordinal).Last();
        string backupsDirectory = Path.Combine(Path.GetDirectoryName(databasePath)!, "backups");
        string prefix = Path.GetFileNameWithoutExtension(databasePath) + "-";

        string? keptBackup = CompletedBackups(backupsDirectory, prefix).LastOrDefault();
        if (keptBackup is not null && await ReadUserVersionAsync(cancellationToken) == UnfinishedAttemptMark)
        {
            logger.LogInformation(
                "Kept the database backup {BackupPath} from an earlier unfinished migration attempt; no new backup was written.",
                keptBackup);
            return;
        }

        string timestamp = timeProvider.GetUtcNow().UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        string backupPath = Path.Combine(backupsDirectory, prefix + lastApplied + "-" + timestamp + BackupExtension);

        try
        {
            await WriteBackupAsync(backupPath, cancellationToken);
        }
#pragma warning disable S2139 // Startup must fail with the original exception, and the log names the backup path it lacks.
        catch (Exception exception)
#pragma warning restore S2139
        {
            logger.LogError(exception, "Could not back up the database to {BackupPath}; no migration was applied.", backupPath);
            throw;
        }

        logger.LogInformation("Backed up the database to {BackupPath} before applying migrations.", backupPath);
        DeleteOldBackups(backupsDirectory, prefix);
        await SetUnfinishedAttemptMarkAsync(cancellationToken);
    }

    private async Task ClearUnfinishedAttemptMarkAsync(CancellationToken cancellationToken)
    {
        if (await ReadUserVersionAsync(cancellationToken) == UnfinishedAttemptMark)
            await dbContext.Database.ExecuteSqlRawAsync("PRAGMA user_version = 0;", cancellationToken);
    }

    private Task<long> ReadUserVersionAsync(CancellationToken cancellationToken) =>
        dbContext.Database.SqlQuery<long>($"SELECT user_version AS Value FROM pragma_user_version")
            .SingleAsync(cancellationToken);

    private Task<int> SetUnfinishedAttemptMarkAsync(CancellationToken cancellationToken) =>
        dbContext.Database.ExecuteSqlRawAsync("PRAGMA user_version = 1;", cancellationToken);

    private static bool IsInMemory(SqliteConnectionStringBuilder connection) =>
        connection.Mode == SqliteOpenMode.Memory
        || string.IsNullOrEmpty(connection.DataSource)
        || connection.DataSource == ":memory:";

    private async Task WriteBackupAsync(string backupPath, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);

        // VACUUM INTO fails when its target exists, and a copy cut short by a crash would otherwise
        // look like a complete backup, so the copy goes to a temporary name that is renamed when done.
        string temporaryPath = backupPath + TemporaryExtension;
        File.Delete(temporaryPath);

        // VACUUM INTO, unlike copying the file, includes changes still in the write-ahead log.
        await dbContext.Database.ExecuteSqlAsync($"VACUUM INTO {temporaryPath}", cancellationToken);
        File.Move(temporaryPath, backupPath, overwrite: true);
    }

    private void DeleteOldBackups(string backupsDirectory, string prefix)
    {
        IEnumerable<string> oldBackups = CompletedBackups(backupsDirectory, prefix).SkipLast(BackupsKept);

        foreach (string oldBackup in oldBackups)
        {
            try
            {
                File.Delete(oldBackup);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(exception, "Could not delete the old database backup {BackupPath}.", oldBackup);
            }
        }
    }

    private static List<string> CompletedBackups(string backupsDirectory, string prefix)
    {
        if (!Directory.Exists(backupsDirectory))
            return [];

        // Names start with the migration id, which starts with a timestamp, so ordinal order is age order.
        return [.. Directory.EnumerateFileSystemEntries(backupsDirectory, prefix + "*" + BackupExtension)
            .Where(path => Path.GetFileName(path).StartsWith(prefix, StringComparison.Ordinal)
                && path.EndsWith(BackupExtension, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)];
    }
}
