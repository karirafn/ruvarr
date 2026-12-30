using Microsoft.EntityFrameworkCore;

using Quartz;

using Ruvarr.Contracts;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Notifiers;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;

namespace Ruvarr.Jobs;

[DisallowConcurrentExecution]
internal sealed class DownloadQueueProcessor(
    ILogger<DownloadQueueProcessor> logger,
    RuvarrDbContext dbContext,
    IFfmpegService ffmpeg,
    IRuvStreamInspector streamInspector,
    ISettingsStore settingsStore,
    DownloadProgressNotifier progressNotifier,
    DownloadFileStore fileStore,
    SonarrImporter sonarrImporter,
    RadarrImporter radarrImporter,
    IConfiguration configuration) : IJob
{
    // Holds the queue still for visual review of a seeded database; nothing pauses it in production.
    private readonly bool _paused = configuration.GetValue("Ruvarr:PauseDownloadQueue", false);

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        if (_paused)
        {
            logger.LogDebug("Skipping {JobName}: Ruvarr:PauseDownloadQueue is set", nameof(DownloadQueueProcessor));
            return;
        }

        RuvarrSettings settings = settingsStore.Current;
        bool sonarrConfigured = settings.IsSonarrConfigured;
        bool radarrConfigured = settings.IsRadarrConfigured;

        if (!sonarrConfigured && !radarrConfigured)
        {
            logger.LogDebug("Skipping {JobName}: neither Sonarr nor Radarr is configured", nameof(DownloadQueueProcessor));
            return;
        }

        logger.LogDebug("Starting download queue processor job");

        // The outcomeWrite token is CancellationToken.None so that genuine ffmpeg/move failure
        // writes succeed even when the scheduler is concurrently shutting down — a cancelled save
        // would leave the failure unrecorded. Interruption (cancellation with no failure) takes a
        // different path: the OCE propagates out of Execute() unhandled, the catch-alls carry
        // when (ex is not OperationCanceledException) and do not match, and the item is left
        // Downloading. That holds during the import too, because the item is marked Complete only
        // after the importer returns. IncompleteDownloadCleanupService reclaims it as Pending on next
        // startup, and the next run re-imports a file already in the completed directory.
        CancellationToken outcomeWrite = CancellationToken.None;

        DownloadQueueItem? item = await ItemsWithEpisode()
            .Where(x => x.Status == DownloadQueueStatus.Pending)
            .ThatCanRun(sonarrConfigured, radarrConfigured)
            .InPickOrder()
            .FirstOrDefaultAsync(cancellationToken);

        if (item is null)
        {
            logger.LogDebug("No pending items in download queue");
            return;
        }

        // A repair puts back a file Sonarr had, so it downloads the version it was queued for.
        if (!item.IsRepair && await SwapForPlainVersionAsync(item, cancellationToken))
        {
            return;
        }

        int itemId = dbContext.Entry(item).Property<int>("id").CurrentValue;
        EpisodeMatch startMatch = EpisodeMatch.Of(item.Episode);

        bool recordedFileExists = item.FileName is { } recorded
            && DownloadFileStore.CompletedFileExists(settings, item.Kind, recorded)
            && await MayReuseAsync(item, recorded, cancellationToken);

        // Read while the item is still Pending, so a cancelled job leaves it Pending. A kept name needs no format.
        StreamFormat? format = recordedFileExists
            ? null
            : await streamInspector.ReadStreamFormatAsync(item.Episode.Uri, cancellationToken);

        if (!recordedFileExists
            && !await TryClearForeignFileAsync(item, item.Episode.ToFilename(format ?? StreamFormat.Unknown), settings, cancellationToken))
        {
            item.ClearFileName();
            item.MarkFailed(DownloadFailureReason.ExistingFileNotDeleted);
            await dbContext.SaveChangesAsync(outcomeWrite);
            return;
        }

        item.MarkDownloading(recordedFileExists, format);
        await dbContext.SaveChangesAsync(cancellationToken);

        string fileName = item.FileName!;
        DownloadKind kind = item.Kind;
        string completedPath = DownloadFileStore.CompletedPath(settings, kind, fileName);

        // A file in the completed directory is whole (ADR 0002), so a retry after a failed or
        // interrupted import goes straight to the import instead of downloading again.
        bool reuseExisting = DownloadFileStore.CompletedFileExists(settings, kind, fileName);

        if (!reuseExisting)
        {
            string incompletePath = DownloadFileStore.IncompletePath(settings, fileName);
            DownloadFileStore.EnsureIncompleteDirectory(settings);

            logger.LogInformation("Downloading {Episode}", item.Episode.ToString());

            double? streamSeconds = await streamInspector.ReadStreamDurationAsync(item.Episode.Uri, cancellationToken);

            string? seasonEpisodeLabel = item.Episode.SeasonEpisodeLabel;
            progressNotifier.StartDownload(
                item.Episode.Program.Name,
                item.Episode.Title,
                seasonEpisodeLabel,
                item.Episode.DownloadName,
                streamSeconds);

            Progress<FfmpegProgressData> progress = new(data => progressNotifier.ReportProgress(data));

            try
            {
                await ffmpeg.DownloadAsync(item.Episode.Uri, incompletePath, item.Episode.Title, progress, cancellationToken);
            }
#pragma warning disable CA1031 // Catch all exceptions to prevent download items from getting stuck in Downloading state
            catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
            {
                logger.LogError(ex, "FFmpeg download failed for {Episode}", item.Episode.ToString());
                fileStore.DeleteIncomplete(settings, fileName);
                item.MarkFailed(DownloadFailureReason.ForDownload(ex));
                progressNotifier.FailDownload();
                await dbContext.SaveChangesAsync(outcomeWrite);
                return;
            }

            progressNotifier.FinishDownload();

            if (item.Episode.SubtitlesUri is { } subtitlesUri)
            {
                try
                {
                    await ffmpeg.EmbedSubtitlesAsync(incompletePath, subtitlesUri, cancellationToken);
                }
#pragma warning disable CA1031 // The video is worth importing without its subtitles
                catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    logger.LogWarning(ex, "Embedding subtitles failed for {Episode}. Continuing without subtitles", item.Episode.ToString());
                }
            }

            // After embedding, so the cut shortens the subtitles along with the picture and sound.
            await TrimLeftoversAsync(item, incompletePath, cancellationToken);

            // The download can take many minutes, so the match may have been corrected or removed meanwhile.
            EpisodeMatch? currentMatch = await ReadCurrentMatchAsync(itemId, cancellationToken);
            if (currentMatch is null)
            {
                await DiscardDeletedAsync(item, settings, fileName);
                return;
            }

            bool matchRemoved = false;
            if (!currentMatch.IsSameAs(startMatch))
            {
                // Stores the trim figures, which the clear below would drop.
                await dbContext.SaveChangesAsync(cancellationToken);

                // A query on this context would return the tracked entities with the outdated match.
                dbContext.ChangeTracker.Clear();
                DownloadQueueItem? reloaded = await ItemsWithEpisode()
                    .Where(x => EF.Property<int>(x, "id") == itemId)
                    .FirstOrDefaultAsync(cancellationToken);
                if (reloaded is null)
                {
                    await DiscardDeletedAsync(item, settings, fileName);
                    return;
                }

                item = reloaded;
                kind = item.Kind;

                // Importing would replace a library file nobody asked to replace (ADR 0015 dismisses a failed item alike).
                if (item.IsDownloadedInSonarrOrRadarr)
                {
                    logger.LogWarning(
                        "Not importing {Episode}: it was matched again during the download and Sonarr or Radarr already has the new target",
                        item.Episode.ToString());
                    fileStore.DeleteIncomplete(settings, fileName);
                    item.Discard();
                    dbContext.Remove(item);
                    progressNotifier.CompleteDownload();
                    await dbContext.SaveChangesAsync(outcomeWrite);
                    return;
                }

                matchRemoved = startMatch.TvdbEpisodeIds.Count > 0
                    && currentMatch.TvdbEpisodeIds.Count == 0
                    && currentMatch.MovieTmdbId is null;
            }

            if (!item.ImportUntrimmed && item.IsUntrimmed)
            {
                logger.LogWarning(
                    "Not importing {Episode}: its replacement for the library file with leftovers could not be trimmed. The library file stays",
                    item.Episode.ToString());
                fileStore.DeleteIncomplete(settings, fileName);
                fileStore.DeleteCompleted(settings, kind, fileName);
                item.DiscardUntrimmed();
                dbContext.Remove(item);
                progressNotifier.CompleteDownload();
                await dbContext.SaveChangesAsync(outcomeWrite);
                return;
            }

            try
            {
                completedPath = DownloadFileStore.MoveToCompleted(settings, kind, fileName);
            }
#pragma warning disable CA1031 // Move failure must not leave item stuck in Downloading state
            catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
            {
                logger.LogError(ex, "Failed to move {FileName} to completed directory for {Episode}", fileName, item.Episode.ToString());
                item.MarkFailed(DownloadFailureReason.ForMove(ex));
                progressNotifier.FailDownload();
                await dbContext.SaveChangesAsync(outcomeWrite);
                return;
            }

            await ForgetReplacedFileAsync(item, kind, fileName, outcomeWrite);

            // A failed item stays visible, and its retry reuses the file with whatever match exists then.
            if (matchRemoved)
            {
                logger.LogWarning("Not importing {Episode}: its match was removed during the download", item.Episode.ToString());
                item.MarkFailed("The episode's match was removed during the download");
                progressNotifier.FailDownload();
                await dbContext.SaveChangesAsync(outcomeWrite);
                return;
            }
        }
        else
        {
            logger.LogInformation("Reusing existing completed file for {Episode}", item.Episode.ToString());
            progressNotifier.FinishDownload();
        }

        progressNotifier.CompleteDownload();

        if (item.Episode.Program.Movie is { } movie)
        {
            await radarrImporter.ImportAsync(item, movie, settings, fileName, completedPath, cancellationToken);
        }
        else
        {
            await sonarrImporter.ImportAsync(item, settings, fileName, completedPath, cancellationToken);
        }

        // An importer that failed the item has already saved it as Failed or Exhausted.
        if (item.Status is not DownloadQueueStatus.Downloading)
        {
            return;
        }

        item.MarkDownloaded();
        await dbContext.SaveChangesAsync(outcomeWrite);
    }

    // Dismisses a waiting item of an English-subtitled version while a plain version is available, and queues the plain
    // version unless one is already underway.
    private async Task<bool> SwapForPlainVersionAsync(DownloadQueueItem item, CancellationToken cancellationToken)
    {
        if (!item.Episode.Program.IsEnglishSubtitled)
        {
            return false;
        }

        List<RuvEpisode> versions = await dbContext.LoadVersionsAsync(item.Episode, cancellationToken);
        if (VersionPreference.PlainVersionFor(item.Episode, versions) is not { } plainVersion)
        {
            return false;
        }

        logger.LogInformation(
            "Not downloading {Episode}: {PlainVersion} is the same without English subtitles",
            item.Episode.ToString(),
            plainVersion.ToString());

        item.DismissForPlainVersion();
        dbContext.Remove(item);

        if (!VersionPreference.IsPlainVersionUnderway(item.Episode, versions))
        {
            dbContext.Set<DownloadQueueItem>().Add(DownloadQueueItem.Create(plainVersion));
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    // Both versions of a program can get the same file name, so a file under a plain episode's name may hold the
    // English-subtitled version. It is the plain one only when a download of the episode recorded it and none of an
    // English-subtitled version did.
    private async Task<bool> MayReuseAsync(DownloadQueueItem item, string fileName, CancellationToken cancellationToken)
    {
        if (item.Episode.Program.IsEnglishSubtitled)
        {
            return true;
        }

        var records = await dbContext.Set<DownloadQueueItem>()
            .ThatRecorded(item.Kind, fileName)
            .Select(x => new { EpisodeRuvId = x.Episode.RuvId, ProgramName = x.Episode.Program.Name })
            .ToListAsync(cancellationToken);

        return records.Any(x => x.EpisodeRuvId == item.Episode.RuvId)
            && !records.Any(x => RuvProgram.IsEnglishSubtitledName(x.ProgramName));
    }

    // Deletes a completed file the item may not reuse, before the item records the file's name as its own.
    // Returns false when that file is still there.
    private async Task<bool> TryClearForeignFileAsync(
        DownloadQueueItem item,
        string fileName,
        RuvarrSettings settings,
        CancellationToken cancellationToken)
    {
        if (!DownloadFileStore.CompletedFileExists(settings, item.Kind, fileName)
            || await MayReuseAsync(item, fileName, cancellationToken))
        {
            return true;
        }

        logger.LogInformation("Deleting {FileName}: it is not a download of {Episode}", fileName, item.Episode.ToString());
        fileStore.DeleteCompleted(settings, item.Kind, fileName);
        return !DownloadFileStore.CompletedFileExists(settings, item.Kind, fileName);
    }

    // The new file replaced any other episode's file of the same name, so only its own episode keeps the name.
    private async Task ForgetReplacedFileAsync(
        DownloadQueueItem item,
        DownloadKind kind,
        string fileName,
        CancellationToken cancellationToken)
    {
        List<DownloadQueueItem> replaced = await dbContext.Set<DownloadQueueItem>()
            .ThatRecorded(kind, fileName)
            .Where(x => x.Episode.RuvId != item.Episode.RuvId)
            .ToListAsync(cancellationToken);

        foreach (DownloadQueueItem other in replaced)
        {
            other.ClearFileName();
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private IQueryable<DownloadQueueItem> ItemsWithEpisode() => dbContext.Set<DownloadQueueItem>()
        .Include(x => x.Episode)
            .ThenInclude(x => x.Program)
        .Include(x => x.Episode)
            .ThenInclude(x => x.TvdbEpisodes);

    private async Task<EpisodeMatch?> ReadCurrentMatchAsync(int itemId, CancellationToken cancellationToken)
    {
        var current = await dbContext.Set<DownloadQueueItem>()
            .AsNoTracking()
            .Where(x => EF.Property<int>(x, "id") == itemId)
            .Select(x => new
            {
                SeriesTvdbId = x.Episode.Program.Series != null ? (int?)x.Episode.Program.Series.TvdbId : null,
                MovieTmdbId = x.Episode.Program.Movie != null ? (int?)x.Episode.Program.Movie.TmdbId : null,
                TvdbEpisodeIds = x.Episode.TvdbEpisodes.Select(t => t.TvdbId).ToList(),
            })
            .FirstOrDefaultAsync(cancellationToken);

        return current is null
            ? null
            : new EpisodeMatch(current.SeriesTvdbId, current.MovieTmdbId, current.TvdbEpisodeIds.ToHashSet());
    }

    private async Task DiscardDeletedAsync(DownloadQueueItem item, RuvarrSettings settings, string fileName)
    {
        logger.LogWarning("Not importing {Episode}: its download was deleted while it ran", item.Episode.ToString());
        fileStore.DeleteIncomplete(settings, fileName);

        // The row is gone, so nothing may be written for it; SaveChangesAsync still dispatches the event of a tracked entry.
        dbContext.Entry(item).State = EntityState.Unchanged;
        item.Discard();
        progressNotifier.CompleteDownload();
        await dbContext.SaveChangesAsync(CancellationToken.None);
    }

    private sealed record EpisodeMatch(int? SeriesTvdbId, int? MovieTmdbId, IReadOnlySet<int> TvdbEpisodeIds)
    {
        public static EpisodeMatch Of(RuvEpisode episode) => new(
            episode.Program.Series?.TvdbId,
            episode.Program.Movie?.TmdbId,
            episode.TvdbEpisodes.Select(x => x.TvdbId).ToHashSet());

        public bool IsSameAs(EpisodeMatch other) =>
            SeriesTvdbId == other.SeriesTvdbId
            && MovieTmdbId == other.MovieTmdbId
            && TvdbEpisodeIds.SetEquals(other.TvdbEpisodeIds);
    }

    private async Task TrimLeftoversAsync(DownloadQueueItem item, string incompletePath, CancellationToken cancellationToken)
    {
        string episode = item.Episode.ToString();
        double listedSeconds = item.Episode.Duration.TotalSeconds;
        double? streamSeconds = await streamInspector.ReadStreamDurationAsync(item.Episode.Uri, cancellationToken);

        TrimDecision gate = TrimRule.Gate(listedSeconds, streamSeconds);
        if (gate.SkipReason is { } gateReason)
        {
            logger.LogInformation(
                "Not trimming {Episode}: surplus {Surplus}s, {Reason}",
                episode, gate.Surplus, gateReason);
            item.RecordTrim(gate.Surplus, 0, 0);
            return;
        }

        try
        {
            EdgeMeasurements measurements = await ffmpeg.MeasureEdgesAsync(incompletePath, cancellationToken);
            TrimDecision decision = TrimRule.Decide(listedSeconds, streamSeconds, measurements);
            if (!decision.CutsAnything)
            {
                logger.LogInformation(
                    "Not trimming {Episode}: surplus {Surplus}s, {Reason}",
                    episode, decision.Surplus, decision.SkipReason);
                item.RecordTrim(decision.Surplus, 0, 0);
                return;
            }

            TrimOutcome outcome = await ffmpeg.TrimAsync(
                incompletePath, decision.StartCut ?? 0, decision.EndCut ?? 0, cancellationToken);

            if (outcome is TrimOutcome.Trimmed trimmed)
            {
                logger.LogInformation(
                    "Trimmed {Episode}: surplus {Surplus}s, cut {StartCut}s from the start and {EndCut}s from the end",
                    episode, decision.Surplus, trimmed.StartCut, trimmed.EndCut);
                item.RecordTrim(decision.Surplus, trimmed.StartCut, trimmed.EndCut);
                return;
            }

            string reason = outcome is TrimOutcome.Untrimmed untrimmed ? untrimmed.Reason : outcome.ToString();
            logger.LogWarning(
                "Could not trim {Episode} (surplus {Surplus}s, start cut {StartCut}s, end cut {EndCut}s): {Reason}. Continuing untrimmed",
                episode, decision.Surplus, decision.StartCut, decision.EndCut, reason);
            item.RecordTrim(decision.Surplus, 0, 0);
        }
#pragma warning disable CA1031 // An untrimmed file is still worth importing
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            logger.LogWarning(ex, "Trimming failed for {Episode} (surplus {Surplus}s). Continuing untrimmed", episode, gate.Surplus);
            item.RecordTrim(gate.Surplus, 0, 0);
        }
    }
}
