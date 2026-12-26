using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.Programs.Domain;

namespace Ruvarr.LibraryCheck;

/// <summary>
/// Queues a download for each confirmed row whose file is unchanged since the check. Sonarr's ManualImport then
/// replaces the library file, sending the old one to its recycle bin (ADR 0018); Ruvarr never writes there itself.
/// </summary>
internal sealed class LibraryReplacer(
    RuvarrDbContext dbContext,
    ISonarrClient sonarr,
    ILogger<LibraryReplacer> logger)
{
    public async Task<LibraryReplaceOutcome> ReplaceAsync(IReadOnlyCollection<LibraryCheckRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);

        // Read again: a replaced file outside a recycle bin is deleted for good.
        Result<SonarrMediaManagementConfig> config = await sonarr.GetMediaManagementConfigAsync(cancellationToken);
        if (config.IsFailure)
        {
            return new LibraryReplaceOutcome.RecycleBinUnreadable();
        }

        if (!config.FromResult().IsRecycleBinSet)
        {
            return new LibraryReplaceOutcome.RecycleBinOff();
        }

        List<string> ruvIds = [.. rows.Select(r => r.EpisodeRuvId)];
        Dictionary<string, RuvEpisode> episodes = await dbContext.Set<RuvEpisode>()
            .Where(e => ruvIds.Contains(e.RuvId))
            .Include(e => e.Program)
            .Include(e => e.DownloadQueueItems)
            .ToDictionaryAsync(e => e.RuvId, cancellationToken);

        List<LibraryCheckRow> queued = [];
        foreach (IGrouping<int, LibraryCheckRow> series in rows.GroupBy(r => r.SonarrSeriesId))
        {
            Result<IReadOnlyList<SonarrEpisode>> sonarrEpisodes = await sonarr.GetEpisodesAsync(series.Key, cancellationToken);
            if (sonarrEpisodes.IsFailure)
            {
                logger.LogWarning("Sonarr episode read for series {SeriesId} failed ({ErrorCode}); skipping its replacements", series.Key, sonarrEpisodes.Error.Code);
                continue;
            }

            foreach (LibraryCheckRow row in series)
            {
                if (!episodes.TryGetValue(row.EpisodeRuvId, out RuvEpisode? episode)
                    || LibraryCheckRule.HasDownloadUnderway(episode.DownloadQueueItems)
                    || !IsUnchanged(row, sonarrEpisodes.FromResult()))
                {
                    continue;
                }

                dbContext.Set<DownloadQueueItem>().Add(
                    DownloadQueueItem.CreateLibraryReplacement(episode, importUntrimmed: row.RepairsMissingPicture));
                logger.LogInformation("Downloading {Episode} again to replace its library file", episode.ToString());
                queued.Add(row);
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return new LibraryReplaceOutcome.Queued(queued, rows.Count - queued.Count);
    }

    private static bool IsUnchanged(LibraryCheckRow row, IReadOnlyList<SonarrEpisode> sonarrEpisodes) =>
        row.SonarrEpisodeIds.All(id => sonarrEpisodes.FirstOrDefault(e => e.Id == id) is
        {
            HasFile: true,
            EpisodeFile: { } file,
        } && file.Id == row.EpisodeFileId && file.MediaInfo?.RunTimeSeconds == row.LibrarySeconds);
}

/// <summary>What confirming did: nothing, because the recycle bin is off or unreadable, or queued the unchanged rows.</summary>
internal abstract record LibraryReplaceOutcome
{
    private LibraryReplaceOutcome()
    {
    }

    public sealed record RecycleBinOff : LibraryReplaceOutcome;

    public sealed record RecycleBinUnreadable : LibraryReplaceOutcome;

    public sealed record Queued(IReadOnlyList<LibraryCheckRow> Rows, int SkippedCount) : LibraryReplaceOutcome;
}
