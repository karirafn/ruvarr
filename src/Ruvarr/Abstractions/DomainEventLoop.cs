namespace Ruvarr.Abstractions;

internal static class DomainEventLoop
{
    // Runs until the token is cancelled. Anything thrown after that is teardown (a cancelled query,
    // a disposed scope or circuit), so the loop ends quietly instead of logging it.
    public static async Task HandleEachAsync<TEvent>(
        this IAsyncEnumerable<TEvent> events,
        Func<TEvent, Task> handle,
        ILogger logger,
        CancellationToken cancellationToken) where TEvent : class
    {
        try
        {
            await foreach (TEvent @event in events.WithCancellation(cancellationToken))
            {
                try
                {
                    await handle(@event);
                }
#pragma warning disable CA1031 // One failed event must not end the subscription and freeze what it keeps current.
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
                {
                    logger.LogWarning(ex, "Failed to handle {Event}", typeof(TEvent).Name);
                }
            }
        }
#pragma warning disable CA1031 // Filtered on cancellation, which is the only way this loop is meant to end.
        catch (Exception) when (cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            // Subscriber disposed
        }
    }
}
