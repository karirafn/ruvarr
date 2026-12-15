using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Ruvarr.Health;

internal sealed class DatabaseHealthCheck(RuvarrDbContext dbContext) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            return await dbContext.Database.CanConnectAsync(cancellationToken)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy();
        }
#pragma warning disable CA1031 // Any failure to reach the database means unhealthy; the exception is left out so /health never exposes its message.
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            return HealthCheckResult.Unhealthy();
        }
    }
}
