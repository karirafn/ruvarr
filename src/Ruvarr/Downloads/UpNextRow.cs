using Ruvarr.Dashboard;
using Ruvarr.Downloads.Queries.GetDownloadQueue;

namespace Ruvarr.Downloads;

/// <summary>One row of the "Up next" list: a single item, or a <see cref="DownloadGroup"/>.</summary>
public abstract record UpNextRow
{
    private protected UpNextRow()
    {
    }

    // What the row's length block is drawn from, so every row shares the list's one scale.
    public abstract TimeSpan Total { get; }
}

public sealed record PlainRow(DownloadQueueItemSummary Item, int Position) : UpNextRow
{
    public override TimeSpan Total => Item.Duration;
}

public sealed record DownloadGroup : UpNextRow
{
    public DownloadGroup(IReadOnlyList<DownloadQueueItemSummary> items, int firstPosition)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentOutOfRangeException.ThrowIfLessThan(items.Count, 2);
        Items = items;
        FirstPosition = firstPosition;
    }

    public IReadOnlyList<DownloadQueueItemSummary> Items { get; }

    public int FirstPosition { get; }

    public int LastPosition => FirstPosition + Items.Count - 1;

    public DownloadQueueItemSummary First => Items[0];

    public override TimeSpan Total => TimeSpan.FromTicks(Items.Sum(x => x.Duration.Ticks));

    /// <summary>Nothing when no episode has a date; the date when all share one; otherwise "First expires …" for the earliest.</summary>
    public string? FormatExpiry(DateOnly today)
    {
        List<DateOnly?> dates = [.. Items.Select(x => x.ExpiryDate)];
        if (dates.All(x => x is null))
        {
            return null;
        }

        if (dates.Distinct().Count() == 1)
        {
            return DownloadsFormat.FormatExpiry(dates[0], today);
        }

        return $"First {DashboardFormat.FormatExpiry(EarliestExpiry, today)}";
    }

    public DateOnly? EarliestExpiry => Items.Where(x => x.ExpiryDate is not null).Min(x => x.ExpiryDate);

    public bool ExpiresSoon(DateOnly today) => DownloadsFormat.ExpiresSoon(EarliestExpiry, today);
}
