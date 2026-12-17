using Quartz;

namespace Ruvarr.Dashboard;

internal static class JobSchedule
{
    internal static async Task<DateTimeOffset?> GetNextFireTimeAsync(
        ISchedulerFactory schedulerFactory,
        JobKey jobKey,
        CancellationToken cancellationToken)
    {
        try
        {
            IScheduler scheduler = await schedulerFactory.GetScheduler(cancellationToken);
            PagedResult<TriggerHeader> result = await scheduler.QueryTriggers(
                new TriggerQuery { Job = jobKey },
                cancellationToken);
            return result.Items.Count > 0 ? result.Items[0].NextFireTimeUtc : null;
        }
        catch (SchedulerException)
        {
            // Scheduler not started or job not found
            return null;
        }
    }
}
