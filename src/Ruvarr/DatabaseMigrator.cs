using System.Globalization;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ruvarr;

/// <summary>
/// Applies pending migrations at startup, first writing a backup of an existing database so a faulty
/// migration cannot damage the only copy of the data.
/// </summary>
internal sealed class DatabaseMigrator(RuvarrDbContext dbContext, TimeProvider timeProvider, ILogger<DatabaseMigrator> logger)
{
    private const int BackupsKept = 3;
    private const string BackupExtension = ".db";
    private const string TemporaryExtension = ".tmp";

    public async Task MigrateAsync(CancellationToken cancellationToken)
    {
        await BackUpBeforeMigratingAsync(cancellationToken);
        await dbContext.Database.MigrateAsync(cancellationToken);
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
    }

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
        // Names start with the migration id, which starts with a timestamp, so ordinal order is age order.
        IEnumerable<string> oldBackups = Directory.EnumerateFileSystemEntries(backupsDirectory, prefix + "*" + BackupExtension)
            .Where(path => Path.GetFileName(path).StartsWith(prefix, StringComparison.Ordinal)
                && path.EndsWith(BackupExtension, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .SkipLast(BackupsKept);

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
}
