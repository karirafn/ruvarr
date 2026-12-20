using Quartz;

namespace Ruvarr.RadarrWebhook.Jobs;

// Radarr tests the callback URL by calling it, so the startup reconcile must wait until the
// webhook endpoint is mapped and the host is listening.
internal sealed class RadarrWebhookStartupReconcile(
    IHostApplicationLifetime lifetime,
    ISchedulerFactory schedulerFactory,
    ILogger<RadarrWebhookStartupReconcile> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        lifetime.ApplicationStarted.Register(() => _ = TriggerAsync());
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task TriggerAsync()
    {
        try
        {
            await RadarrWebhookReconcileJob.TriggerReprobeAsync(schedulerFactory, lifetime.ApplicationStopping);
        }
        // Shutdown cancels the fire-and-forget trigger; it is not a failure and must not escape as an unobserved task exception.
        catch (OperationCanceledException ex) when (lifetime.ApplicationStopping.IsCancellationRequested)
        {
            logger.LogDebug(ex, "The startup Radarr webhook reconcile was cancelled by shutdown");
        }
#pragma warning disable CA1031 // A failed trigger must not crash the host; the interval reconcile still registers the webhook.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            logger.LogError(ex, "Could not trigger the startup Radarr webhook reconcile");
        }
    }
}