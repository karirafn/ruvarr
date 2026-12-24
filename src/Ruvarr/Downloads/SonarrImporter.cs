using Ruvarr.Abstractions;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.Settings;
using Ruvarr.SonarrFolderCheck;

namespace Ruvarr.Downloads;

internal sealed class SonarrImporter(
    ISonarrClient sonarr,
    RuvarrDbContext dbContext,
    SonarrFolderCheckHealth folderCheck,
    ILogger<SonarrImporter> logger)
{
    public async Task ImportAsync(
        DownloadQueueItem item,
        RuvarrSettings settings,
        string fileName,
        string completedPath,
        CancellationToken cancellationToken)
    {
        if (item.Episode.TvdbEpisodes.Count == 0)
        {
            logger.LogDebug("Episode is not matched with TVDB. Skipping Sonarr import");
            return;
        }

        // The outcomeWrite token is CancellationToken.None so that genuine failure
        // writes succeed even when the scheduler is concurrently shutting down — a cancelled save
        // would leave the failure unrecorded. Interruption (cancellation with no failure) takes a
        // different path: the OCE propagates out of ImportAsync unhandled and the catch-all carries
        // when (ex is not OperationCanceledException) and does not match. The item is left Downloading,
        // so the processor does not complete it and the startup sweep returns it to Pending.
        CancellationToken outcomeWrite = CancellationToken.None;

        try
        {
            Result<IReadOnlyList<Series>> seriesResult = await sonarr.GetSeriesAsync(cancellationToken);

            if (seriesResult.IsFailure)
            {
                logger.LogError(
                    "Sonarr GetSeriesAsync failed for {Episode} ({ErrorCode}). Marking failed",
                    item.Episode.ToString(),
                    seriesResult.Error.Code);
                item.MarkFailed("Sonarr series lookup failed");
                await dbContext.SaveChangesAsync(outcomeWrite);
                return;
            }

            IReadOnlyList<Series> sonarrSeries = seriesResult.FromResult();
            int? sonarrSeriesId = sonarrSeries
                .FirstOrDefault(s => s.TvdbId == item.Episode.Program.Series?.TvdbId)
                ?.Id;

            Result<IReadOnlyList<ManualImportFile>> manualImportResult = await sonarr.GetManualImportsAsync(
                settings.ResolvedEpisodeDownloadDirectory,
                seriesId: null,
                cancellationToken);

            if (manualImportResult.IsFailure)
            {
                logger.LogError(
                    "Sonarr manual import scan of {Folder} failed for {Episode} ({ErrorCode}). Marking failed",
                    settings.ResolvedEpisodeDownloadDirectory,
                    item.Episode.ToString(),
                    manualImportResult.Error.Code);
                item.MarkFailed("Sonarr manual import scan failed");
                await dbContext.SaveChangesAsync(outcomeWrite);
                return;
            }

            ManualImportFile? file = manualImportResult.FromResult()
                .FirstOrDefault(x => string.Equals(Path.GetFileName(x.Path), fileName, StringComparison.OrdinalIgnoreCase));
            if (file is null)
            {
                MarkMissingFromScan(item, settings, fileName);
                await dbContext.SaveChangesAsync(outcomeWrite);
                return;
            }

            int? resolvedSeriesId = sonarrSeriesId ?? file.Series?.Id;
            if (resolvedSeriesId is null)
            {
                logger.LogWarning(
                    "Sonarr has no series for {Episode} (no TVDB-id match and no scan-matched series). Marking failed",
                    item.Episode.ToString());
                item.MarkFailed("Sonarr has no matching series");
                await dbContext.SaveChangesAsync(outcomeWrite);
                return;
            }

            Result<IReadOnlyList<SonarrEpisode>> episodesResult = await sonarr.GetEpisodesAsync(
                resolvedSeriesId.Value, cancellationToken);

            if (episodesResult.IsFailure)
            {
                logger.LogError(
                    "Sonarr episode lookup for series {SeriesId} failed for {Episode} ({ErrorCode}). Marking failed",
                    resolvedSeriesId.Value,
                    item.Episode.ToString(),
                    episodesResult.Error.Code);
                item.MarkFailed("Sonarr episode lookup failed");
                await dbContext.SaveChangesAsync(outcomeWrite);
                return;
            }

            Dictionary<int, SonarrEpisode> sonarrEpisodesByTvdbId = [];
            foreach (SonarrEpisode sonarrEpisode in episodesResult.FromResult())
            {
                if (sonarrEpisode.TvdbId != 0)
                {
                    sonarrEpisodesByTvdbId.TryAdd(sonarrEpisode.TvdbId, sonarrEpisode);
                }
            }

            Dictionary<int, int> tvdbIdToSonarrEpisodeId = sonarrEpisodesByTvdbId
                .ToDictionary(pair => pair.Key, pair => pair.Value.Id);

            if (!item.Episode.TryResolveSonarrEpisodeIds(tvdbIdToSonarrEpisodeId, out IReadOnlyList<int> episodeIds))
            {
                IEnumerable<int> unresolved = item.Episode.TvdbEpisodes
                    .Select(e => e.TvdbId)
                    .Where(id => !tvdbIdToSonarrEpisodeId.ContainsKey(id));
                logger.LogWarning(
                    "Sonarr series {SeriesId} is missing episodes for TVDB ids {UnresolvedTvdbIds}. Marking {Episode} failed",
                    resolvedSeriesId.Value, string.Join(", ", unresolved), item.Episode.ToString());
                item.MarkFailed("Sonarr is missing episodes");
                await dbContext.SaveChangesAsync(outcomeWrite);
                return;
            }

            ManualImportRequest request = new(
                Path: completedPath,
                SeriesId: resolvedSeriesId.Value,
                EpisodeIds: episodeIds,
                Quality: file.Quality,
                Languages: file.Languages,
                ReleaseGroup: "RUV");

            logger.LogInformation("Importing {Episode} into Sonarr", item.Episode.ToString());
            RuvarrResult importResult = await sonarr.ManualImportFilesAsync([request], cancellationToken);

            if (importResult.IsFailure)
            {
                logger.LogError(
                    "Sonarr manual import command failed for {Episode} ({ErrorCode}). Marking failed",
                    item.Episode.ToString(),
                    importResult.Error.Code);
                item.MarkFailed("Sonarr manual import command failed");
                await dbContext.SaveChangesAsync(outcomeWrite);
                return;
            }

            List<ImportedEpisode> importedEpisodes = [.. item.Episode.TvdbEpisodes
                .Select(link => sonarrEpisodesByTvdbId[link.TvdbId])
                .Select(e => new ImportedEpisode(e.TvdbId, e.SeasonNumber, e.EpisodeNumber))];
            item.MarkImportRequested(importedEpisodes);
        }
#pragma warning disable CA1031 // Catch all exceptions to prevent download items from getting stuck in Downloading state
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            logger.LogError(ex, "Sonarr import failed for {Episode}", item.Episode.ToString());
            item.MarkFailed("Sonarr import failed");
            await dbContext.SaveChangesAsync(outcomeWrite);
        }
    }

    private void MarkMissingFromScan(DownloadQueueItem item, RuvarrSettings settings, string fileName)
    {
        string folder = settings.ResolvedEpisodeDownloadDirectory;

        // A file that exists on Ruvarr's side but is absent from Sonarr's scan of the same path almost
        // always means the two containers mount the downloads share at different paths. While the folder
        // check passes, Sonarr can see the folder, so the cause is something else; classifying it as the
        // folder kind would let every Passing check re-queue it again.
        if (folderCheck.Status != SonarrFolderCheckStatus.Passing
            && DownloadFileStore.CompletedFileExists(settings, DownloadKind.Episode, fileName))
        {
            logger.LogWarning(
                "Sonarr can't see the download folder {Folder}: its scan did not include {Filename}, which is on disk. Marking {Episode} failed",
                folder, fileName, item.Episode.ToString());
            item.MarkFailed(
                $"Sonarr can't see the download folder {folder}; retries when the folder check passes",
                DownloadFailureKind.SonarrCannotSeeDownloadFolder);
            return;
        }

        logger.LogWarning(
            "Sonarr scan of {Folder} did not include {Filename}. Marking {Episode} failed",
            folder, fileName, item.Episode.ToString());
        item.MarkFailed("Sonarr scan did not include the file");
    }
}
