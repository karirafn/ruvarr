namespace Ruvarr.Settings;

internal static class DownloadDirectories
{
    public static void EnsureCreated(RuvarrSettings settings, ILogger logger)
    {
        string[] directories =
        [
            settings.DownloadsRoot,
            settings.ResolvedIncompleteDirectory,
            settings.ResolvedEpisodeDownloadDirectory,
            settings.ResolvedMovieDownloadDirectory,
        ];

        foreach (string directory in directories)
        {
            try
            {
                Directory.CreateDirectory(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Startup continues when a directory cannot be created: the Sonarr folder check and the download failure kinds report the problem at runtime.
                logger.LogWarning(ex, "Could not create download directory {Directory}; downloads into it will fail until it is writable", directory);
            }
        }
    }
}
