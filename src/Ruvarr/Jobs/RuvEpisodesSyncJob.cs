using System.Globalization;

using Microsoft.EntityFrameworkCore;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Infrastructure.Ruv.Models;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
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
    IRadarrClient radarr) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        if (!settingsStore.Current.IsSonarrConfigured)
        {
            logger.LogDebug("Skipping {JobName}: Sonarr is not configured", nameof(RuvEpisodesSyncJob));
            return;
        }

        logger.LogDebug("Starting RÚV episode sync job");

        List<IQueueLease> leases = [];
#pragma warning disable CA2000 // Loaded-item leases dispose via their using scope in the per-item foreach. Unloaded-id leases dispose via an explicit loop.
        while (syncQueue.TryLeaseNext() is IQueueLease lease)
        {
            leases.Add(lease);
        }
#pragma warning restore CA2000

        if (leases is [])
        {
            logger.LogDebug("No programs in refresh queue");
            return;
        }

        List<int> ruvIds = [.. leases.Select(l => l.RuvId)];

        // Untracked projection only: each program is loaded tracked inside its own iteration so
        // ChangeTracker.Clear() after a failure discards that program's state and nothing else.
        var programs = await dbContext.Set<RuvProgram>()
            .AsNoTracking()
            .Where(x => ruvIds.Contains(x.RuvId))
            .Where(RuvProgram.IsEpisodeSynced)
            .Select(x => new { x.RuvId, x.Name })
            .ToListAsync(cancellationToken);

        SonarrSeriesSnapshot sonarrSnapshot = await ReadSonarrSeriesAsync(cancellationToken);

#pragma warning disable CA1309 // Culture-sensitive comparison is intentional for Icelandic alphabetical ordering
        programs.Sort((a, b) => string.Compare(a.Name, b.Name, new CultureInfo("is-IS"), CompareOptions.None));
#pragma warning restore CA1309
        logger.LogDebug("Found {Count} episode-synced RÚV programs in refresh queue", programs.Count);

        HashSet<int> loadedIds = [.. programs.Select(p => p.RuvId)];

        Dictionary<int, IQueueLease> leaseByRuvId = leases.ToDictionary(l => l.RuvId);

        foreach (var projection in programs)
        {
            int ruvId = projection.RuvId;
            string programName = projection.Name;

            syncQueue.MarkProcessing(ruvId);

            using IQueueLease programLease = leaseByRuvId[ruvId];

            try
            {
                await ProcessProgramAsync(
                    ruvId,
                    programName,
                    sonarrSnapshot,
                    cancellationToken);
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
            }

            broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());
        }

        foreach (IQueueLease unloadedLease in leases.Where(l => !loadedIds.Contains(l.RuvId)))
        {
            unloadedLease.Dispose();
        }

        broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());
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
            logger.LogInformation("Deleting RÚV program {Name} and {Count} episodes", programName, program.Episodes.Count);
            dbContext.Set<RuvProgram>().Remove(program);
            await dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        if (programResult.IsFailure)
        {
            logger.LogWarning(
                "Skipping RÚV program '{Name}' (RuvId: {RuvId}): API call failed ({ErrorCode})",
                programName,
                ruvId,
                programResult.Error.Code);
            return;
        }

        RuvTvProgram ruvProgram = programResult.FromResult();

        logger.LogDebug("Adding episodes to RÚV program '{Name}'", programName);

        foreach (RuvTvEpisode e in ruvProgram.Episodes)
        {
            bool added = program.TryAddEpisode(
                id: e.Id,
                uri: e.File,
                title: e.Title,
                description: e.Description.Count > 0 ? e.Description[0] : string.Empty,
                firstRun: e.FirstRun,
                duration: TimeSpan.FromSeconds(e.Duration));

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
        List<RuvEpisode> removed = program.Episodes
            .Where(entity => !ruvProgram.Episodes.Select(episodeDto => episodeDto.Id).Contains(entity.RuvId))
            .ToList();

        foreach (RuvEpisode episode in removed)
        {
            logger.LogInformation("Removed RÚV episode {Episode}", StripNewlines(episode.ToString()));
            program.RemoveEpisode(episode);
        }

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

        if (episodes.Any(x => x.DownloadQueueItems.Count > 0) || episodes.MaxBy(x => x.FirstRun) is not RuvEpisode newest)
        {
            return;
        }

        logger.LogInformation("Queueing download of missing movie '{Movie}' from {Episode}", movie.Name, StripNewlines(newest.ToString()));
        dbContext.Set<DownloadQueueItem>().Add(DownloadQueueItem.Create(newest));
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
