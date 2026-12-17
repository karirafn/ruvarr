using Ruvarr.Jobs.Monitoring;

namespace Ruvarr.Dashboard;

public sealed record JobFailureInfo(
    int ConsecutiveFailures,
    string? LastError,
    DateTimeOffset? LastFailureAt)
{
    internal static JobFailureInfo? From(JobOutcome? outcome)
    {
        if (outcome is null or { ConsecutiveFailures: 0 })
        {
            return null;
        }

        return new JobFailureInfo(outcome.ConsecutiveFailures, outcome.LastError, outcome.LastFailureAt);
    }
}
