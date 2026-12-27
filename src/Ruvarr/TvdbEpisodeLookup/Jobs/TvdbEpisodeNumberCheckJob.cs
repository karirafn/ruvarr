using Microsoft.EntityFrameworkCore;

using Quartz;

using Ruvarr.Infrastructure.Tvdb;
using Ruvarr.Infrastructure.Tvdb.Models;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;

namespace Ruvarr.TvdbEpisodeLookup.Jobs;

[DisallowConcurrentExecution]
internal sealed class TvdbEpisodeNumberCheckJob(
    ILogger<TvdbEpisodeNumberCheckJob> logger,
    RuvarrDbContext dbContext,
    ITvdbClient tvdb,
    ISettingsStore settingsStore) : IJob
{
    private const int DelayBetweenSeriesFetchesMs = 500;

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        if (!settingsStore.Current.IsTvdbConfigured)
        {
            logger.LogDebug("TVDB not configured, skipping TVDB episode number check");
            return;
        }

        List<int> seriesIds = await dbContext.Set<RuvProgram>()
            .Where(p => p.Series != null)
            .Where(p => p.Episodes.Any(e => e.TvdbEpisodes.Count > 0))
            .Select(p => p.Series!.TvdbId)
            .Distinct()
            .ToListAsync(cancellationToken);

        bool isFirst = true;
        foreach (int seriesId in seriesIds)
        {
            if (!isFirst)
            {
                await Task.Delay(DelayBetweenSeriesFetchesMs, cancellationToken);
            }
            isFirst = false;

            try
            {
                await CheckSeriesAsync(seriesId, cancellationToken);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(ex, "HttpClient timeout during TVDB episode number check for series {SeriesId}", seriesId);
                dbContext.ChangeTracker.Clear();
            }
#pragma warning disable CA1031 // One failing series must not stop the others; the next daily run repeats it
            catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
            {
                logger.LogError(ex, "Error during TVDB episode number check for series {SeriesId}", seriesId);
                dbContext.ChangeTracker.Clear();
            }
        }
    }

    private async Task CheckSeriesAsync(int seriesId, CancellationToken cancellationToken)
    {
        SeriesData? seriesData = await tvdb.GetSeriesAsync(seriesId, cancellationToken);
        if (seriesData is null || seriesData.Episodes.Count == 0)
        {
            logger.LogWarning("TVDB series {SeriesId} returned no episodes during the episode number check; skipping", seriesId);
            return;
        }

        List<RuvProgram> programs = await dbContext.Set<RuvProgram>()
            .Where(p => p.Series != null && p.Series.TvdbId == seriesId)
            .Include(p => p.Episodes)
                .ThenInclude(e => e.TvdbEpisodes)
            .Include(p => p.Episodes)
                .ThenInclude(e => e.DownloadQueueItems)
            .ToListAsync(cancellationToken);

        foreach (RuvProgram program in programs)
        {
            bool refreshNeeded = false;
            foreach (AbsentTvdbLink absent in program.UpdateTvdbEpisodeNumbers(seriesData.Episodes))
            {
                logger.LogWarning(
                    "TVDB episode {TvdbId} linked to RÚV episode {Episode} is absent from the TVDB series data; keeping the link",
                    absent.TvdbId,
                    absent.Episode.ToString());

                refreshNeeded |= absent.Episode.MatchOrigin == MatchOrigin.Automatic;
            }

            if (refreshNeeded)
            {
                program.RequestRefresh();
            }

            await UnmatchTooShortSeasonLinksAsync(program, seriesData, cancellationToken);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task UnmatchTooShortSeasonLinksAsync(RuvProgram program, SeriesData seriesData, CancellationToken cancellationToken)
    {
        foreach (RuvEpisode episode in program.Episodes.Where(x => x.TvdbEpisodes.Count == 1).ToList())
        {
            if (!program.RejectsEpisodeNumberLink(episode, seriesData.Episodes, []))
            {
                continue;
            }

            int linkedId = episode.TvdbEpisodes[0].TvdbId;
            Episode linked = seriesData.Episodes.First(x => x.Id == linkedId);

            if (linked.NameTranslations.Contains("isl"))
            {
                EpisodeTranslation? translation = await tvdb.GetEpisodeTranslationAsync(linkedId, cancellationToken: cancellationToken);

                // A failed request returns null, which is no evidence of a wrong match.
                if (translation?.Name is not string islTitle
                    || !program.RejectsEpisodeNumberLink(episode, seriesData.Episodes, [islTitle]))
                {
                    continue;
                }
            }

            string? previousLabel = episode.SeasonEpisodeLabel;
            episode.Unmatch();
            episode.ScheduleLookup();

            // Ruvarr does not touch Sonarr, so a completed download may stay imported under the wrong episode.
            logger.LogWarning(
                "TVDB episode number check unmatched RÚV episode {Episode} from {PreviousSeasonEpisode}; download status: {DownloadStatus}",
                episode.ToString(),
                previousLabel,
                DownloadStatusOf(episode));
        }
    }

    private static string DownloadStatusOf(RuvEpisode episode) =>
        episode.DownloadQueueItems
            .OrderByDescending(x => x.Created)
            .Select(x => x.Status.ToString())
            .FirstOrDefault() ?? "None";
}
