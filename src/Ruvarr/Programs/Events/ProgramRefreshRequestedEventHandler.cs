using Ruvarr.Abstractions;
using Ruvarr.Activity;
using Ruvarr.Contracts;
using Ruvarr.ProgramRefreshQueue;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.TvdbEpisodeLookup.Notifiers;
using Ruvarr.TvdbSeriesLookup.Notifiers;

namespace Ruvarr.Programs.Events;

internal sealed class ProgramRefreshRequestedEventHandler(
    ProgramRefreshNotifier programRefreshNotifier,
    TvdbSeriesLookupNotifier tvdbSeriesLookupNotifier,
    TvdbEpisodeLookupNotifier tvdbEpisodeLookupNotifier,
    IDomainEventBroadcaster broadcaster,
    ActivityMonitor activityMonitor,
    ProgramRefreshFailures refreshFailures,
    IServiceScopeFactory scopeFactory,
    ILogger<ProgramRefreshRequestedEventHandler> logger) : IDomainEventHandler<ProgramRefreshRequestedEvent>
{
    public async Task Handle(ProgramRefreshRequestedEvent @event, CancellationToken cancellationToken)
    {
        ProgramRefreshState? before = null;
        if (@event.UserRequested)
        {
            // Read before queueing, so no step of this refresh has run yet; watched before
            // queueing, so no failed step is missed.
            before = await ReadStateAsync(@event.RuvId, cancellationToken);
            refreshFailures.Watch(@event.RuvId);
        }

        programRefreshNotifier.PriorityEnqueue(@event.RuvId, @event.Name);
        broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());

        if (!@event.HasSeries && @event.HasMultipleEpisodes && !@event.IsLeftUnmatched)
        {
            tvdbSeriesLookupNotifier.PriorityEnqueue(@event.RuvId, @event.Name);
            broadcaster.Publish(new QueueChangedEvent<TvdbSeriesLookupQueueItemSummary>());
        }

        if (@event.HasSeries && @event.HasMultipleEpisodes)
        {
            tvdbEpisodeLookupNotifier.PriorityEnqueue(@event.RuvId, @event.Name);
            broadcaster.Publish(new QueueChangedEvent<TvdbEpisodeLookupQueueItemSummary>());
        }

        // Only after every step is queued, so the run cannot see the program in no queue and end.
        if (@event.UserRequested)
        {
            activityMonitor.TrackRefresh(@event.RuvId, @event.Name, before);
        }
    }

    private async Task<ProgramRefreshState?> ReadStateAsync(int ruvId, CancellationToken cancellationToken)
    {
        try
        {
            ProgramRefreshState? state = await ProgramRefreshState.ReadAsync(scopeFactory, ruvId, cancellationToken);
            if (state is null)
            {
                logger.LogWarning("Program {RuvId} was not found before its refresh; the refresh shows no counts", ruvId);
            }

            return state;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // A failed read only loses the refresh's counts; the refresh itself must still run.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            logger.LogWarning(ex, "Reading program {RuvId} before its refresh failed; the refresh shows no counts", ruvId);
            return null;
        }
    }
}
