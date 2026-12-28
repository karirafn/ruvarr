using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;

namespace Ruvarr.Downloads.Queries.GetDownloadQueue;

internal sealed class GetDownloadQueueHandler(RuvarrDbContext dbContext, ISettingsStore settingsStore)
    : IRequestHandler<GetDownloadQueueQuery, IReadOnlyList<DownloadQueueItemSummary>>
{
    private sealed record Row(DownloadQueueItemSummary Summary, DownloadKind Kind, List<TvdbEpisode> TvdbEpisodes);

    public async Task<IReadOnlyList<DownloadQueueItemSummary>> Handle(
        GetDownloadQueueQuery request,
        CancellationToken cancellationToken)
    {
        RuvarrSettings settings = settingsStore.Current;
        bool sonarrConfigured = settings.IsSonarrConfigured;
        bool radarrConfigured = settings.IsRadarrConfigured;

        // One query, so an item whose status changes meanwhile cannot appear twice.
        List<Row> rows = await dbContext
            .Set<DownloadQueueItem>()
            .AsNoTracking()
            .Where(x => x.Status != DownloadQueueStatus.Complete)
            .InPickOrder()
            .Select(x => new Row(
                new DownloadQueueItemSummary(
                    x.Episode.RuvId,
                    x.Episode.Program.RuvId,
                    x.Episode.Program.Name,
                    x.Episode.Title,
                    x.Status,
                    x.FailureReason,
                    x.RetryCount,
                    x.NextRetryAt,
                    x.Created,
                    x.Episode.Program.Movie == null ? null : x.Episode.Program.Movie.Name,
                    x.Episode.Program.Movie == null ? null : x.Episode.Program.Movie.Year,
                    null,
                    x.Episode.Program.ImageUrl,
                    x.Episode.Duration,
                    x.Episode.ExpiryDate,
                    true),
                x.Episode.Program.Movie == null ? DownloadKind.Episode : DownloadKind.Movie,
                x.Episode.TvdbEpisodes.ToList()))
            .ToListAsync(cancellationToken);

        // LINQ's sorts are stable, so Downloading and Pending keep the query's pick order.
        IEnumerable<Row> exhausted = rows
            .Where(x => x.Summary.Status == DownloadQueueStatus.Exhausted)
            .OrderByDescending(x => x.Summary.Created);
        IEnumerable<Row> failed = rows
            .Where(x => x.Summary.Status == DownloadQueueStatus.Failed)
            .OrderBy(x => x.Summary.NextRetryAt is null)
            .ThenBy(x => x.Summary.NextRetryAt)
            .ThenBy(x => x.Summary.Created);
        IEnumerable<Row> downloading = rows.Where(x => x.Summary.Status == DownloadQueueStatus.Downloading);
        IEnumerable<Row> pending = rows
            .Where(x => x.Summary.Status == DownloadQueueStatus.Pending)
            .OrderBy(x => !DownloadQueuePickOrder.CanRun(x.Kind, sonarrConfigured, radarrConfigured));

        // The label is computed in memory: RuvEpisode.SeasonEpisodeLabel has no SQL translation.
        return exhausted.Concat(failed).Concat(downloading).Concat(pending)
            .Select(x => x.Summary with
            {
                SeasonEpisodeLabel = RuvEpisode.SeasonEpisodeLabelOf(x.TvdbEpisodes),
                CanRun = DownloadQueuePickOrder.CanRun(x.Kind, sonarrConfigured, radarrConfigured),
            })
            .ToList();
    }
}
