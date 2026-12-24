using Ruvarr.Abstractions;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.Programs.Domain;
using Ruvarr.RadarrFolderCheck;
using Ruvarr.Settings;

namespace Ruvarr.Downloads;

internal sealed class RadarrImporter(
    IRadarrClient radarr,
    RuvarrDbContext dbContext,
    RadarrFolderCheckHealth folderCheck,
    ILogger<RadarrImporter> logger)
{
    public async Task ImportAsync(
        DownloadQueueItem item,
        TmdbMovie movie,
        RuvarrSettings settings,
        string fileName,
        string completedPath,
        CancellationToken cancellationToken)
    {
        // The outcomeWrite token is CancellationToken.None so that genuine failure
        // writes succeed even when the scheduler is concurrently shutting down — a cancelled save
        // would leave the failure unrecorded. Interruption (cancellation with no failure) takes a
        // different path: the OCE propagates out of ImportAsync unhandled and the catch-all carries
        // when (ex is not OperationCanceledException) and does not match. The item is left Downloading,
        // so the processor does not complete it and the startup sweep returns it to Pending.
        CancellationToken outcomeWrite = CancellationToken.None;

        try
        {
            Result<IReadOnlyList<RadarrMovie>> moviesResult = await radarr.GetMoviesAsync(movie.TmdbId, cancellationToken);

            if (moviesResult.IsFailure)
            {
                logger.LogError(
                    "Radarr movie lookup for TMDB id {TmdbId} failed for {Episode} ({ErrorCode}). Marking failed",
                    movie.TmdbId,
                    item.Episode.ToString(),
                    moviesResult.Error.Code);
                item.MarkFailed("Radarr movie lookup failed");
                await dbContext.SaveChangesAsync(outcomeWrite);
                return;
            }

            // The id comes from the movie's own TMDB id, never from the file name, so the wrong movie cannot be imported.
            if (moviesResult.FromResult().FirstOrDefault(m => m.TmdbId == movie.TmdbId) is not { } radarrMovie)
            {
                logger.LogInformation(
                    "Radarr does not hold TMDB movie {TmdbId}. Skipping Radarr import of {Episode}",
                    movie.TmdbId,
                    item.Episode.ToString());
                return;
            }

            string folder = DownloadFileStore.CompletedDirectory(settings, DownloadKind.Movie);
            Result<IReadOnlyList<RadarrManualImportFile>> scanResult = await radarr.GetManualImportsAsync(folder, cancellationToken);

            if (scanResult.IsFailure)
            {
                logger.LogError(
                    "Radarr manual import scan of {Folder} failed for {Episode} ({ErrorCode}). Marking failed",
                    folder,
                    item.Episode.ToString(),
                    scanResult.Error.Code);
                item.MarkFailed("Radarr manual import scan failed");
                await dbContext.SaveChangesAsync(outcomeWrite);
                return;
            }

            RadarrManualImportFile? file = scanResult.FromResult()
                .FirstOrDefault(x => string.Equals(Path.GetFileName(x.Path), fileName, StringComparison.OrdinalIgnoreCase));
            if (file is null)
            {
                MarkMissingFromScan(item, settings, folder, fileName);
                await dbContext.SaveChangesAsync(outcomeWrite);
                return;
            }

            RadarrManualImportRequest request = new(
                Path: completedPath,
                MovieId: radarrMovie.Id,
                Quality: file.Quality,
                Languages: file.Languages,
                ReleaseGroup: "RUV");

            logger.LogInformation("Importing {Episode} into Radarr", item.Episode.ToString());
            RuvarrResult importResult = await radarr.ManualImportFilesAsync([request], cancellationToken);

            if (importResult.IsFailure)
            {
                logger.LogError(
                    "Radarr manual import command failed for {Episode} ({ErrorCode}). Marking failed",
                    item.Episode.ToString(),
                    importResult.Error.Code);
                item.MarkFailed("Radarr manual import command failed");
                await dbContext.SaveChangesAsync(outcomeWrite);
                return;
            }

            item.MarkImportRequested();
        }
#pragma warning disable CA1031 // Catch all exceptions to prevent download items from getting stuck in Downloading state
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            logger.LogError(ex, "Radarr import failed for {Episode}", item.Episode.ToString());
            item.MarkFailed("Radarr import failed");
            await dbContext.SaveChangesAsync(outcomeWrite);
        }
    }

    private void MarkMissingFromScan(DownloadQueueItem item, RuvarrSettings settings, string folder, string fileName)
    {
        // A file on Ruvarr's side that is absent from Radarr's scan of the same path almost always means the
        // two containers mount the downloads share at different paths. While the folder check passes, Radarr
        // can see the folder, so the cause is something else; classifying it as the folder kind would let
        // every Passing check re-queue it again.
        if (folderCheck.Status != RadarrFolderCheckStatus.Passing
            && DownloadFileStore.CompletedFileExists(settings, DownloadKind.Movie, fileName))
        {
            logger.LogWarning(
                "Radarr can't see the download folder {Folder}: its scan did not include {Filename}, which is on disk. Marking {Episode} failed",
                folder, fileName, item.Episode.ToString());
            item.MarkFailed(
                $"Radarr can't see the download folder {folder}; retries when the folder check passes",
                DownloadFailureKind.RadarrCannotSeeDownloadFolder);
            return;
        }

        logger.LogWarning(
            "Radarr scan of {Folder} did not include {Filename}. Marking {Episode} failed",
            folder, fileName, item.Episode.ToString());
        item.MarkFailed("Radarr scan did not include the file");
    }
}
