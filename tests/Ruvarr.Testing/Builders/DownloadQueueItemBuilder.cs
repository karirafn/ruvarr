using Ruvarr.Downloads.Domain;
using Ruvarr.Programs.Domain;

namespace Ruvarr.Testing.Builders;

internal sealed class DownloadQueueItemBuilder
{
    private RuvEpisode _episode = new RuvEpisodeBuilder().Build();
    private string _failedReason = "test reason";
    private ItemState _state = ItemState.Pending;
    private DownloadFailureKind _failureKind = DownloadFailureKind.Unclassified;
    private bool _repair;

    private enum ItemState
    {
        Pending,
        Failed,
        Exhausted,
        Downloaded,
        Interrupted,
    }

    public DownloadQueueItemBuilder WithEpisode(RuvEpisode episode)
    {
        _episode = episode;
        return this;
    }

    public DownloadQueueItemBuilder AsRepair()
    {
        _repair = true;
        return this;
    }

    public DownloadQueueItemBuilder WithFailureKind(DownloadFailureKind kind)
    {
        _failureKind = kind;
        return this;
    }

    public DownloadQueueItemBuilder WithFailedReason(string reason)
    {
        _failedReason = reason;
        return this;
    }

    /// <summary>
    /// Configures the builder to produce a Failed item with the given reason (RetryCount = 1,
    /// NextRetryAt in the future — not yet due for automatic retry).
    /// </summary>
    public DownloadQueueItemBuilder Failed(string reason)
    {
        _failedReason = reason;
        _state = ItemState.Failed;
        return this;
    }

    /// <summary>
    /// Configures the builder to produce an Exhausted item
    /// (RetryCount = MaxRetries + 1, NextRetryAt = null).
    /// </summary>
    public DownloadQueueItemBuilder Exhausted()
    {
        _state = ItemState.Exhausted;
        return this;
    }

    /// <summary>
    /// Configures the builder to produce a Complete item.
    /// </summary>
    public DownloadQueueItemBuilder Downloaded()
    {
        _state = ItemState.Downloaded;
        return this;
    }

    /// <summary>
    /// Configures the builder to produce a Pending item that has been through
    /// <see cref="DownloadQueueItem.MarkDownloading"/> then <see cref="DownloadQueueItem.MarkInterrupted"/>.
    /// The retry budget (RetryCount, NextRetryAt, FailureReason) is untouched — a shutdown is not a failure.
    /// </summary>
    public DownloadQueueItemBuilder Interrupted()
    {
        _state = ItemState.Interrupted;
        return this;
    }

    public DownloadQueueItem Build()
    {
        DownloadQueueItem item = _repair ? DownloadQueueItem.CreateRepair(_episode) : DownloadQueueItem.Create(_episode);

        switch (_state)
        {
            case ItemState.Failed:
                item.MarkDownloading();
                item.MarkFailed(_failedReason, _failureKind);
                break;

            case ItemState.Exhausted:
                item.MarkDownloading();
                for (int i = 0; i <= RetrySchedule.MaxRetries; i++)
                {
                    item.MarkFailed("exhaustion failure", _failureKind);
                }
                break;

            case ItemState.Downloaded:
                item.MarkDownloading();
                item.MarkDownloaded();
                break;

            case ItemState.Interrupted:
                item.MarkDownloading();
                item.MarkInterrupted();
                break;
        }

        return item;
    }
}
