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
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
