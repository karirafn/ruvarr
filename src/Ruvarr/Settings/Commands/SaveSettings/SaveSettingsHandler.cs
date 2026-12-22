using Microsoft.EntityFrameworkCore;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Jobs;
using Ruvarr.Programs.Domain;
using Ruvarr.RadarrFolderCheck.Jobs;
using Ruvarr.RadarrWebhook.Jobs;
using Ruvarr.SonarrFolderCheck.Jobs;
using Ruvarr.SonarrWebhook.Jobs;

namespace Ruvarr.Settings.Commands.SaveSettings;

internal sealed class SaveSettingsHandler(ISettingsStore store, ISchedulerFactory schedulerFactory, RuvarrDbContext dbContext) : IRequestHandler<SaveSettingsCommand>
{
    private const string ApiKeySentinel = "****";

    public async Task<RuvarrResult> Handle(SaveSettingsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        bool wasSonarrConfigured = store.Current.IsSonarrConfigured;

        if (!command.SonarrBaseAddress.IsAbsoluteUri)
        {
            return SettingsErrors.InvalidSonarrBaseAddress;
        }

        if (command.SonarrBaseAddress.Scheme != Uri.UriSchemeHttp &&
            command.SonarrBaseAddress.Scheme != Uri.UriSchemeHttps)
        {
            return SettingsErrors.InvalidSonarrBaseAddress;
        }

        if (command.RadarrBaseAddress is not null &&
            (!command.RadarrBaseAddress.IsAbsoluteUri ||
             (command.RadarrBaseAddress.Scheme != Uri.UriSchemeHttp &&
              command.RadarrBaseAddress.Scheme != Uri.UriSchemeHttps)))
        {
            return SettingsErrors.InvalidRadarrBaseAddress;
        }

        if (string.IsNullOrWhiteSpace(command.EpisodeDownloadDirectory))
        {
            return SettingsErrors.EpisodeSubdirectoryEmpty;
        }

        if (string.IsNullOrWhiteSpace(command.MovieDownloadDirectory))
        {
            return SettingsErrors.MovieSubdirectoryEmpty;
        }

        if (Path.IsPathRooted(command.EpisodeDownloadDirectory))
        {
            return SettingsErrors.EpisodeSubdirectoryAbsolute;
        }

        if (Path.IsPathRooted(command.MovieDownloadDirectory))
        {
            return SettingsErrors.MovieSubdirectoryAbsolute;
        }

        string downloadsRoot = store.Current.DownloadsRoot;
        string normalizedRoot = Path.GetFullPath(downloadsRoot + Path.DirectorySeparatorChar);
        string normalizedEpisodePath = Path.GetFullPath(Path.Join(downloadsRoot, command.EpisodeDownloadDirectory));
        if (!normalizedEpisodePath.StartsWith(normalizedRoot, StringComparison.Ordinal))
        {
            return SettingsErrors.EpisodeSubdirectoryTraversal;
        }

        string normalizedMoviePath = Path.GetFullPath(Path.Join(downloadsRoot, command.MovieDownloadDirectory));
        if (!normalizedMoviePath.StartsWith(normalizedRoot, StringComparison.Ordinal))
        {
            return SettingsErrors.MovieSubdirectoryTraversal;
        }

        string sonarrApiKey = command.SonarrApiKey == ApiKeySentinel
            ? store.Current.SonarrApiKey
            : command.SonarrApiKey;

        string tvdbApiKey = command.TvdbApiKey == ApiKeySentinel
            ? store.Current.TvdbApiKey
            : command.TvdbApiKey;

        string tmdbApiKey = command.TmdbApiKey == ApiKeySentinel
            ? store.Current.TmdbApiKey
            : command.TmdbApiKey;

        string radarrApiKey = command.RadarrApiKey == ApiKeySentinel
            ? store.Current.RadarrApiKey
            : command.RadarrApiKey;

        RuvarrSettings settings = store.Current with
        {
            SonarrBaseAddress = command.SonarrBaseAddress.ToString(),
            SonarrApiKey = sonarrApiKey,
            TvdbApiKey = tvdbApiKey,
            TmdbApiKey = tmdbApiKey,
            RadarrBaseAddress = command.RadarrBaseAddress?.ToString() ?? string.Empty,
            RadarrApiKey = radarrApiKey,
            EpisodeDownloadDirectory = command.EpisodeDownloadDirectory,
            MovieDownloadDirectory = command.MovieDownloadDirectory,
            IgnoredChannels = command.IgnoredChannels,
            IgnoredPrograms = command.IgnoredPrograms
        };

        HashSet<string> newlyIgnoredChannels = [.. command.IgnoredChannels.Except(store.Current.IgnoredChannels, StringComparer.OrdinalIgnoreCase)];
        HashSet<string> newlyIgnoredPrograms = [.. command.IgnoredPrograms.Except(store.Current.IgnoredPrograms, StringComparer.OrdinalIgnoreCase)];

        List<RuvProgram> programsToDelete = [];

        if (newlyIgnoredChannels.Count > 0)
        {
            List<RuvProgram> channelPrograms = await dbContext.Set<RuvProgram>()
                .IgnoreAutoIncludes()
                .Where(p => newlyIgnoredChannels.Contains(p.Channel))
                .ToListAsync(cancellationToken);
            programsToDelete.AddRange(channelPrograms);
        }

        if (newlyIgnoredPrograms.Count > 0)
        {
            HashSet<string> ignoredTitles = new(newlyIgnoredPrograms, StringComparer.OrdinalIgnoreCase);

            // SQLite UPPER() only folds ASCII, so titles are compared in .NET.
            var storedTitles = await dbContext.Set<RuvProgram>()
                .IgnoreAutoIncludes()
                .Select(p => new { p.RuvId, p.Name })
                .ToListAsync(cancellationToken);
            List<int> matchingIds = [.. storedTitles.Where(p => ignoredTitles.Contains(p.Name)).Select(p => p.RuvId)];

            if (matchingIds.Count > 0)
            {
                List<RuvProgram> titlePrograms = await dbContext.Set<RuvProgram>()
                    .IgnoreAutoIncludes()
                    .Where(p => matchingIds.Contains(p.RuvId))
                    .ToListAsync(cancellationToken);
                programsToDelete.AddRange(titlePrograms);
            }
        }

        if (programsToDelete.Count > 0)
        {
            dbContext.Set<RuvProgram>().RemoveRange(programsToDelete.DistinctBy(p => p.RuvId));
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        await store.SaveAsync(settings, cancellationToken);

        if (!wasSonarrConfigured && settings.IsSonarrConfigured)
        {
            IScheduler scheduler = await schedulerFactory.GetScheduler(cancellationToken);
            await scheduler.TriggerJob(new JobKey(nameof(RuvEpisodesSyncJob)), cancellationToken: cancellationToken);
        }

        await SonarrWebhookReconcileJob.TriggerReprobeAsync(schedulerFactory, cancellationToken);
        await RadarrWebhookReconcileJob.TriggerReprobeAsync(schedulerFactory, cancellationToken);
        await SonarrFolderCheckJob.TriggerAsync(schedulerFactory, cancellationToken);
        await RadarrFolderCheckJob.TriggerAsync(schedulerFactory, cancellationToken);

        return RuvarrResult.Success;
    }
}
