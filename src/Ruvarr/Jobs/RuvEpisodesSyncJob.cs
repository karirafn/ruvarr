using Microsoft.EntityFrameworkCore;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Infrastructure.Ruv.Models;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.ProgramRefreshQueue;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;

namespace Ruvarr.Jobs;

[DisallowConcurrentExecution]
internal sealed class RuvEpisodesSyncJob(
    ILogger<RuvEpisodesSyncJob> logger,
    IRuvClient ruv,
    RuvarrDbContext dbContext,
    ISonarrClient sonarr,
    ProgramRefreshNotifier syncQueue,
    IDomainEventBroadcaster broadcaster,
    ISettingsStore settingsStore,
    IRadarrClient radarr,
    ProgramRefreshFailures refreshFailures) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        if (!settingsStore.Current.IsSonarrConfigured)
        {
            logger.LogDebug("Skipping {JobName}: Sonarr is not configured", nameof(RuvEpisodesSyncJob));
            return;
        }

        logger.LogDebug("Starting RÚV episode sync job");

        SonarrSeriesSnapshot? sonarrSnapshot = null;

        // One lease at a time, so a program PriorityEnqueue moves to the front is the next one leased.
        while (true)
        {
            using IQueueLease? lease = syncQueue.TryLeaseNext();

            if (lease is null)
            {
                break;
            }

            // Marked before anything slow, so a PriorityEnqueue meanwhile records a follow-up
            // instead of making the program leasable a second time.
            syncQueue.MarkProcessing(lease.RuvId);

            // A priority program was queued because Sonarr changed (a webhook or an added series),
            // so a series list read earlier in the run may not know about it yet.
            if (sonarrSnapshot is null || lease.IsPriority)
            {
                sonarrSnapshot = await ReadSonarrSeriesAsync(cancellationToken);
            }

            await SyncProgramAsync(lease.RuvId, sonarrSnapshot, cancellationToken);

            broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());
        }

        if (sonarrSnapshot is null)
        {
            logger.LogDebug("No programs in refresh queue");
            return;
        }

        broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());
    }

    private async Task SyncProgramAsync(int ruvId, SonarrSeriesSnapshot sonarrSnapshot, CancellationToken cancellationToken)
    {
        string? programName = null;

        try
        {
            // Untracked projection only: the program is loaded tracked inside ProcessProgramAsync so
            // ChangeTracker.Clear() after a failure discards that program's state and nothing else.
            var projection = await dbContext.Set<RuvProgram>()
                .AsNoTracking()
                .Where(x => x.RuvId == ruvId)
                .Where(RuvProgram.IsEpisodeSynced)
                .Select(x => new { x.RuvId, x.Name })
                .FirstOrDefaultAsync(cancellationToken);

            if (projection is null)
            {
                logger.LogDebug("RÚV program {RuvId} in refresh queue is not an episode-synced program; skipping", ruvId);
                return;
            }

            programName = projection.Name;

            await ProcessProgramAsync(ruvId, programName, sonarrSnapshot, cancellationToken);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Defence-in-depth: GetProgramAsync no longer throws (ApiClient absorbs timeouts
            // into a Result), but this catch covers any future code path in the item body that
            // could throw a timeout. The lease guarantees completion regardless.
            logger.LogError(
                ex,
                "Transient timeout processing RÚV program '{ProgramName}' (RuvId: {RuvId}); skipping to next",
                programName,
                ruvId);

            dbContext.ChangeTracker.Clear();
            refreshFailures.Record(ruvId, RefreshStep.Ruv);
        }
#pragma warning disable CA1031 // Catch all non-cancellation exceptions to prevent queue items from getting stuck in Processing state
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            logger.LogError(
                ex,
                "Failed to process RÚV program '{ProgramName}' (RuvId: {RuvId}); skipping to next",
                programName,
                ruvId);

            dbContext.ChangeTracker.Clear();
            refreshFailures.Record(ruvId, RefreshStep.Ruv);
        }
    }

    private async Task<SonarrSeriesSnapshot> ReadSonarrSeriesAsync(CancellationToken cancellationToken)
    {
        const string SkippedUpdates = "Sonarr updates (monitored, missing episodes and Sonarr episode statuses) are skipped for this run; RÚV episodes and Radarr movies still sync";

        Result<IReadOnlyList<Series>> seriesResult;

        try
        {
            seriesResult = await sonarr.GetSeriesAsync(cancellationToken);
        }
#pragma warning disable CA1031 // Catch all non-cancellation exceptions so a Sonarr outage cannot stop the RÚV and Radarr sync
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            logger.LogError(ex, "Sonarr GetSeriesAsync threw during RÚV episode sync; {Consequence}", SkippedUpdates);
            return SonarrSeriesSnapshot.Unavailable;
        }

        if (seriesResult.IsFailure)
        {
            logger.LogError(
                "Sonarr GetSeriesAsync failed during RÚV episode sync ({ErrorCode}); {Consequence}",
                seriesResult.Error.Code,
                SkippedUpdates);
            return SonarrSeriesSnapshot.Unavailable;
        }

        return SonarrSeriesSnapshot.From(seriesResult.FromResult());
    }

    private async Task ProcessProgramAsync(
        int ruvId,
        string programName,
        SonarrSeriesSnapshot sonarrSnapshot,
        CancellationToken cancellationToken)
    {
        logger.LogDebug("Getting episodes for RÚV program '{Name}'", programName);

        if (await dbContext.FindRuvProgramAsync(ruvId, cancellationToken) is not RuvProgram program)
        {
            logger.LogDebug("RÚV program {RuvId} not found in database; skipping", ruvId);
            return;
        }

        Result<RuvTvProgram> programResult = await ruv.GetProgramAsync(ruvId, cancellationToken);

        if (programResult.IsFailure && programResult.Error.Code == ApiClientErrors.NotFoundCode)
        {
            if (!await DeleteProgramUnlessADownloadIsUnsettledAsync(program, cancellationToken))
            {
                return;
            }
        }
        else if (programResult.IsFailure)
        {
            logger.LogWarning(
                "Skipping RÚV program '{Name}' (RuvId: {RuvId}): API call failed ({ErrorCode})",
                programName,
                ruvId,
                programResult.Error.Code);
            refreshFailures.Record(ruvId, RefreshStep.Ruv);
            return;
        }
        else
        {
            await SyncRuvEpisodesAsync(program, programResult.FromResult(), cancellationToken);
        }

        await UpdateStatusesAsync(program, sonarrSnapshot, cancellationToken);
    }

    // Returns whether the program is kept, so its Sonarr and Radarr statuses still update: a kept item's
    // Superseded dismissal depends on them.
    private async Task<bool> DeleteProgramUnlessADownloadIsUnsettledAsync(RuvProgram program, CancellationToken cancellationToken)
    {
        int episodeCount = program.Episodes.Count;
        List<RuvEpisode> kept = await RemoveDroppedEpisodesAsync(program, [.. program.Episodes], cancellationToken);

        if (kept is [])
        {
            logger.LogInformation("Deleting RÚV program {Name} and {Count} episodes", program.Name, episodeCount);
            dbContext.Set<RuvProgram>().Remove(program);
            await dbContext.SaveChangesAsync(cancellationToken);
            return false;
        }

        logger.LogInformation(
            "Keeping RÚV program {Name} that RÚV no longer serves: {Count} of its episodes have unsettled downloads",
            program.Name,
            kept.Count);
        return true;
    }

    private async Task SyncRuvEpisodesAsync(RuvProgram program, RuvTvProgram ruvProgram, CancellationToken cancellationToken)
    {
        string programName = program.Name;
        program.UpdateIsFilm(ruvProgram.IsFilm);

        logger.LogDebug("Adding episodes to RÚV program '{Name}'", programName);

        foreach (RuvTvEpisode e in ruvProgram.Episodes)
        {
            bool added = program.TryAddEpisode(
                id: e.Id,
                uri: e.File,
                title: e.Title,
                description: JoinDescription(e.Description),
                firstRun: e.FirstRun,
                duration: TimeSpan.FromSeconds(e.Duration),
                fileExpires: e.FileExpires,
                subtitlesUrl: e.SubtitlesUrl);

            if (added)
            {
                RuvEpisode newEpisode = program.Episodes.First(ep => ep.RuvId == e.Id);
                logger.LogInformation("Added RÚV episode {Episode}", StripNewlines(newEpisode.ToString()));
            }
            else if (string.IsNullOrWhiteSpace(e.Title) && program.Episodes.All(ep => ep.RuvId != e.Id))
            {
                logger.LogInformation(
                    "Skipping titleless RÚV episode {EpisodeId} for program {ProgramName}",
                    StripNewlines(e.Id),
                    StripNewlines(programName));
            }
        }

        logger.LogDebug("Removing episodes from RÚV program '{Name}'", programName);
        HashSet<string> listedIds = [.. ruvProgram.Episodes.Select(x => x.Id)];
        await RemoveDroppedEpisodesAsync(program, [.. program.Episodes.Where(x => !listedIds.Contains(x.RuvId))], cancellationToken);
    }

    // RÚV's entries are lines, and "" is a blank line, so one line break between entries keeps the text's layout.
    private static string JoinDescription(IReadOnlyList<string> lines) => string.Join("\n", lines).Trim();

    // Returns the dropped episodes that are kept because a download of them is not settled.
    private async Task<List<RuvEpisode>> RemoveDroppedEpisodesAsync(
        RuvProgram program,
        List<RuvEpisode> dropped,
        CancellationToken cancellationToken)
    {
        RuvarrSettings settings = settingsStore.Current;
        List<RuvEpisode> kept = [];
        List<RuvEpisode> removed = [];

        foreach (RuvEpisode episode in dropped)
        {
            await dbContext.Entry(episode).Collection(x => x.DownloadQueueItems).LoadAsync(cancellationToken);

            if (episode.DownloadQueueItems.Any(x => KeepsDroppedEpisode(x, settings)))
            {
                logger.LogInformation("Keeping dropped RÚV episode {Episode}: its download is not settled", StripNewlines(episode.ToString()));
                kept.Add(episode);
            }
            else
            {
                removed.Add(episode);
            }
        }

        List<DownloadQueueItem> dismissed = [.. removed.SelectMany(x => x.DownloadQueueItems).Where(x => x.CanDismiss)];

        foreach (DownloadQueueItem item in dismissed)
        {
            item.Dismiss();
            dbContext.Set<DownloadQueueItem>().Remove(item);
        }

        // Saved while the episodes are still in the program: the dismissal's file cleanup reads the item's kind
        // through Episode.Program, which EF Core clears once the episode leaves the program's collection.
        if (dismissed is not [])
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        foreach (RuvEpisode episode in removed)
        {
            logger.LogInformation("Removed RÚV episode {Episode}", StripNewlines(episode.ToString()));
            program.RemoveEpisode(episode);
        }

        return kept;
    }

    // A file in the completed directory is whole (ADR 0002) and can be the only copy left once RÚV drops the
    // episode; a missing directory, such as an unmounted share, says nothing about the file (ADR 0015).
    private static bool KeepsDroppedEpisode(DownloadQueueItem item, RuvarrSettings settings) => item.Status switch
    {
        DownloadQueueStatus.Downloading => true,
        DownloadQueueStatus.Complete => item.AwaitingImportSince is not null,
        _ => item.FileName is { } fileName
            && (!Directory.Exists(DownloadFileStore.CompletedDirectory(settings, item.Kind))
                || DownloadFileStore.CompletedFileExists(settings, item.Kind, fileName)),
    };

    private async Task UpdateStatusesAsync(RuvProgram program, SonarrSeriesSnapshot sonarrSnapshot, CancellationToken cancellationToken)
    {
        if (sonarrSnapshot.Available is { } sonarrSeries)
        {
            if (program.Series is not null)
            {
                await UpdateSonarrStatusAsync(program, program.Series.TvdbId, sonarrSeries.Series, cancellationToken);
                program.Series.UpdateSonarrTitleSlug(sonarrSeries.Series.FirstOrDefault(x => x.TvdbId == program.Series.TvdbId)?.TitleSlug);
            }

            program.SetMonitoredStatus(program.Series is not null && sonarrSeries.MonitoredTvdbIds.Contains(program.Series.TvdbId));
            program.SetHasMissingEpisodes(program.Series is not null && sonarrSeries.MissingEpisodesTvdbIds.Contains(program.Series.TvdbId));
        }

        if (!settingsStore.Current.IsRadarrConfigured)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        await dbContext.Entry(program).Reference(x => x.Movie).LoadAsync(cancellationToken);

        if (program.Movie is TmdbMovie movie)
        {
            await UpdateRadarrStatusAsync(movie, cancellationToken);
        }

        // Saving first dispatches MovieMissingEvent and stores this sync's new episodes, so the catch-up sees both.
        await dbContext.SaveChangesAsync(cancellationToken);

        if (program.Movie is { RadarrStatus: RadarrMovieStatus.Missing } missingMovie)
        {
            await QueueMissingMovieAsync(missingMovie, cancellationToken);
        }
    }

    private async Task UpdateRadarrStatusAsync(TmdbMovie movie, CancellationToken cancellationToken)
    {
        Result<RadarrMovieLookup> statusResult = await radarr.GetMovieStatusAsync(movie.TmdbId, cancellationToken);

        if (statusResult.IsFailure)
        {
            // Treating the failure as "not tracked" would re-raise MovieMissingEvent once Radarr recovers.
            logger.LogWarning(
                "Radarr movie status lookup failed for '{Movie}' ({ErrorCode}); keeping the stored Radarr status",
                movie.Name,
                statusResult.Error.Code);
            return;
        }

        movie.UpdateRadarrStatus(statusResult.FromResult());
    }

    // A movie that turned Missing before any of its episodes was synced raised its event with nothing to queue.
    // Only a movie with no download item at all is caught up, so an Exhausted item (ADR 0004) is never re-queued.
    private async Task QueueMissingMovieAsync(TmdbMovie movie, CancellationToken cancellationToken)
    {
        List<RuvEpisode> episodes = await dbContext.LoadMovieEpisodesAsync(movie.TmdbId, cancellationToken);

        if (episodes.Any(x => x.DownloadQueueItems.Count > 0) || VersionPreference.ForMovie(episodes) is not RuvEpisode preferred)
        {
            return;
        }

        logger.LogInformation("Queueing download of missing movie '{Movie}' from {Episode}", movie.Name, StripNewlines(preferred.ToString()));
        dbContext.Set<DownloadQueueItem>().Add(DownloadQueueItem.Create(preferred));
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task UpdateSonarrStatusAsync(
        RuvProgram program,
        int tvdbSeriesId,
        IReadOnlyList<Series> sonarrSeries,
        CancellationToken cancellationToken)
    {
        List<RuvEpisode> matchedEpisodes = [.. program.Episodes.Where(x => x.TvdbEpisodes.Count > 0)];

        if (matchedEpisodes is [])
        {
            return;
        }

        Result<IReadOnlyDictionary<int, SonarrEpisodeStatus>> statusResult =
            await sonarr.GetEpisodeStatusesAsync(tvdbSeriesId, sonarrSeries, cancellationToken);

        if (statusResult.IsFailure)
        {
            // Treating the failure as "not tracked" would clear every Missing status and
            // re-raise EpisodeMissingEvent for each one once Sonarr recovers.
            logger.LogWarning(
                "Sonarr episode status lookup failed for RÚV program '{Name}' ({ErrorCode}); keeping stored Sonarr statuses",
                program.Name,
                statusResult.Error.Code);
            return;
        }

        IReadOnlyDictionary<int, SonarrEpisodeStatus> statuses = statusResult.FromResult();

        foreach (RuvEpisode episode in matchedEpisodes)
        {
            episode.UpdateSonarrStatus(statuses);
        }
    }

    private static string StripNewlines(string? value) =>
        value?.Replace("\r", string.Empty, StringComparison.Ordinal)
              .Replace("\n", string.Empty, StringComparison.Ordinal) ?? string.Empty;

    private sealed record AvailableSonarrSeries(
        IReadOnlyList<Series> Series,
        HashSet<int> MonitoredTvdbIds,
        HashSet<int> MissingEpisodesTvdbIds);

    private sealed record SonarrSeriesSnapshot(AvailableSonarrSeries? Available)
    {
        public static SonarrSeriesSnapshot Unavailable { get; } = new((AvailableSonarrSeries?)null);

        public static SonarrSeriesSnapshot From(IReadOnlyList<Series> series) => new(new AvailableSonarrSeries(
            series,
            [.. series.Where(x => x.Monitored).Select(x => x.TvdbId)],
            [.. series.Where(x => x.Seasons.Where(s => s.SeasonNumber > 0).Any(s => s.Statistics.EpisodeFileCount < s.Statistics.EpisodeCount)).Select(x => x.TvdbId)]));
    }
}
