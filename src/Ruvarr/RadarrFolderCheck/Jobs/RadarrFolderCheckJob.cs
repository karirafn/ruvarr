using Quartz;

using Ruvarr.RadarrWebhook.Jobs;

namespace Ruvarr.RadarrFolderCheck.Jobs;

[DisallowConcurrentExecution]
internal sealed class RadarrFolderCheckJob(RadarrFolderChecker checker, RadarrFolderCheckRequeuer requeuer) : IJob
{
    internal static readonly TimeSpan Interval = RadarrWebhookReconcileJob.Interval;

    internal static readonly JobKey Key = new(nameof(RadarrFolderCheckJob));

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        RadarrFolderCheckResult result = await checker.CheckAsync(cancellationToken);
        await requeuer.RequeueAsync(result, cancellationToken);
    }

    internal static async Task TriggerAsync(ISchedulerFactory schedulerFactory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schedulerFactory);

        IScheduler scheduler = await schedulerFactory.GetScheduler(cancellationToken);
        await scheduler.TriggerJob(Key, cancellationToken: cancellationToken);
    }
}
