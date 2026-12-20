using Ruvarr.Downloads.Domain;
using Ruvarr.Settings;

namespace Ruvarr.Downloads;

internal sealed class DownloadFileStore(ILogger<DownloadFileStore> logger)
{
    public static string IncompletePath(RuvarrSettings settings, string fileName) =>
        Path.Join(settings.ResolvedIncompleteDirectory, fileName);

    public static string CompletedDirectory(RuvarrSettings settings, DownloadKind kind) => kind switch
    {
        DownloadKind.Movie => settings.ResolvedMovieDownloadDirectory,
        _ => settings.ResolvedEpisodeDownloadDirectory,
    };

    public static string CompletedPath(RuvarrSettings settings, DownloadKind kind, string fileName) =>
        Path.Join(CompletedDirectory(settings, kind), fileName);

    public static void EnsureIncompleteDirectory(RuvarrSettings settings) =>
        Directory.CreateDirectory(settings.ResolvedIncompleteDirectory);

    public static bool CompletedFileExists(RuvarrSettings settings, DownloadKind kind, string fileName) =>
        File.Exists(CompletedPath(settings, kind, fileName));

    public static string MoveToCompleted(RuvarrSettings settings, DownloadKind kind, string fileName)
    {
        string incompletePath = IncompletePath(settings, fileName);
        string completedPath = CompletedPath(settings, kind, fileName);

        Directory.CreateDirectory(CompletedDirectory(settings, kind));

        // Overwrite rather than pick a new name: Sonarr and Radarr import only the canonical file name, so a
        // disambiguated copy would be an orphan no queue item ever claims.
        File.Move(incompletePath, completedPath, overwrite: true);

        return completedPath;
    }

    public void DeleteCompleted(RuvarrSettings settings, DownloadKind kind, string fileName) =>
        TryDelete(CompletedPath(settings, kind, fileName));

    public void DeleteIncomplete(RuvarrSettings settings, string fileName)
    {
        string filePath = IncompletePath(settings, fileName);
        string siblingPath = Path.ChangeExtension(filePath, ".tmp" + Path.GetExtension(filePath));

        TryDelete(filePath);
        TryDelete(siblingPath);
    }

    private void TryDelete(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to delete file {Path}", path);
        }
    }
}
