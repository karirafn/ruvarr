using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.Settings;

namespace Ruvarr.RadarrFolderCheck;

// Radarr's manual-import scan returns an empty list for a folder it cannot see, so the check writes a
// file that Radarr's scan lists only if Radarr sees the same folder. The .mkv extension makes the scan list it.
internal sealed class RadarrFolderChecker(
    ISettingsStore settingsStore,
    IRadarrClient radarr,
    RadarrFolderCheckHealth health,
    IDomainEventBroadcaster broadcaster,
    TimeProvider timeProvider,
    ILogger<RadarrFolderChecker> logger)
{
    internal const string ProbeFileName = "ruvarr-folder-check.mkv";

    public async Task<RadarrFolderCheckResult> CheckAsync(CancellationToken cancellationToken)
    {
        RuvarrSettings settings = settingsStore.Current;
        string folder = settings.ResolvedMovieDownloadDirectory;

        if (!settings.IsRadarrConfigured)
        {
            logger.LogDebug("Skipping Radarr folder check: Radarr is not configured");
            health.Clear();
            broadcaster.Publish(new RadarrFolderCheckedEvent());
            return new RadarrFolderCheckResult(RadarrFolderCheckStatus.Unknown, folder, timeProvider.GetUtcNow());
        }

        RadarrFolderCheckStatus status = await DetermineStatusAsync(folder, cancellationToken);

        RadarrFolderCheckResult result = new(status, folder, timeProvider.GetUtcNow());
        health.Record(result);
        broadcaster.Publish(new RadarrFolderCheckedEvent());
        return result;
    }

    private async Task<RadarrFolderCheckStatus> DetermineStatusAsync(string folder, CancellationToken cancellationToken)
    {
        string probePath = Path.Join(folder, ProbeFileName);
        if (!TryWriteProbe(folder, probePath))
        {
            return RadarrFolderCheckStatus.Unknown;
        }

        try
        {
            Result<IReadOnlyList<RadarrManualImportFile>> scan = await radarr.GetManualImportsAsync(folder, cancellationToken);
            if (scan.IsFailure)
            {
                logger.LogWarning(
                    "Radarr folder check of {Folder} could not run: Radarr's scan failed ({ErrorCode})",
                    folder, scan.Error.Code);
                return RadarrFolderCheckStatus.Unknown;
            }

            if (scan.FromResult().Any(f => string.Equals(Path.GetFileName(f.Path), ProbeFileName, StringComparison.OrdinalIgnoreCase)))
            {
                return RadarrFolderCheckStatus.Passing;
            }

            logger.LogWarning(
                "Radarr can't see the movie folder {Folder}: its scan did not list the folder check file. Mount the downloads share at the same path in Ruvarr and Radarr",
                folder);
            return RadarrFolderCheckStatus.Failing;
        }
        finally
        {
            DeleteProbe(probePath);
        }
    }

    private bool TryWriteProbe(string folder, string probePath)
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(probePath, []);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Radarr folder check could not write {ProbePath}", probePath);
            return false;
        }
    }

    private void DeleteProbe(string probePath)
    {
        try
        {
            File.Delete(probePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Radarr folder check could not delete {ProbePath}; the next check overwrites it", probePath);
        }
    }
}
