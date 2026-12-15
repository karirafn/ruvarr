using Microsoft.Extensions.Diagnostics.HealthChecks;

using Ruvarr.Settings;

namespace Ruvarr.Health;

// Only tests that the directory exists: the share is used by the torrent client and Sonarr too,
// so the check writes nothing into it.
internal sealed class DownloadsRootHealthCheck(ISettingsStore settingsStore) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(Directory.Exists(settingsStore.Current.DownloadsRoot)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy());
}
