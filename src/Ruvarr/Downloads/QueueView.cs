using Ruvarr.Contracts;
using Ruvarr.Downloads.Queries.GetDownloadQueue;

namespace Ruvarr.Downloads;

/// <summary>The download queue split into the Downloads page's sections, each kept in pick order.</summary>
internal sealed record QueueView(
    IReadOnlyList<DownloadQueueItemSummary> Failed,
    DownloadQueueItemSummary? Downloading,
    IReadOnlyList<DownloadQueueItemSummary> UpNext,
    IReadOnlyList<(string Service, IReadOnlyList<DownloadQueueItemSummary> Items)> Waiting)
{
    /// <summary>"Up next" with each run of neighbouring episodes of one program folded into a <see cref="DownloadGroup"/>.</summary>
    public IReadOnlyList<UpNextRow> Rows { get; } = Fold(UpNext);

    // Every row's length block is drawn against this, so the whole page shares one scale.
    public TimeSpan Longest { get; } = Fold(UpNext)
        .Select(x => x.Total)
        .Concat(Waiting.SelectMany(x => x.Items).Select(x => x.Duration))
        .DefaultIfEmpty(TimeSpan.Zero)
        .Max();

    /// <param name="items">The queue as <see cref="GetDownloadQueueHandler"/> orders it.</param>
    public static QueueView Of(IReadOnlyList<DownloadQueueItemSummary> items)
    {
        List<DownloadQueueItemSummary> pending = [.. items.Where(x => x.Status == DownloadQueueStatus.Pending)];
        List<(string, IReadOnlyList<DownloadQueueItemSummary>)> waiting = [];
        AddWaiting("Sonarr", pending.Where(x => !x.CanRun && !x.IsMovie));
        AddWaiting("Radarr", pending.Where(x => !x.CanRun && x.IsMovie));

        return new QueueView(
            [.. items.Where(x => x.HasRowActions)],
            items.FirstOrDefault(x => x.Status == DownloadQueueStatus.Downloading),
            [.. pending.Where(x => x.CanRun)],
            waiting);

        void AddWaiting(string service, IEnumerable<DownloadQueueItemSummary> held)
        {
            List<DownloadQueueItemSummary> list = [.. held];
            if (list.Count > 0)
            {
                waiting.Add((service, list));
            }
        }
    }

    private static List<UpNextRow> Fold(IReadOnlyList<DownloadQueueItemSummary> upNext)
    {
        List<UpNextRow> rows = [];
        int start = 0;
        while (start < upNext.Count)
        {
            int end = start + 1;
            while (!upNext[start].IsMovie && end < upNext.Count && !upNext[end].IsMovie
                   && upNext[end].ProgramRuvId == upNext[start].ProgramRuvId)
            {
                end++;
            }

            rows.Add(end - start >= 2
                ? new DownloadGroup([.. upNext.Skip(start).Take(end - start)], start + 1)
                : new PlainRow(upNext[start], start + 1));
            start = end;
        }

        return rows;
    }
}
